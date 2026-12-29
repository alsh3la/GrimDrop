using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Drop;

/// Counts what each app sends and receives right now. Windows only tells administrators, so this is the one part that runs as one:
/// a second Grim.exe with no window, started after Windows asked (NetUsage.cs), that does nothing but this.
/// It reads the sizes Windows notes for every packet (the Kernel-Network event provider), never what is in them, opens no process,
/// writes one line per app and second to the pipe Grim made, and ends as soon as Grim stops listening.
internal static class NetMeter
{
    public const string Argument = "--net-meter";
    private const string SessionName = "Grim-NetMeter";

    private static readonly object Gate = new();
    private static readonly Dictionary<int, (long Received, long Sent)> Counted = [];
    private static readonly Dictionary<int, string> Paths = [];
    private static HashSet<int> _running = [];

    /// The whole life of the second Grim.exe.
    public static int Run(string pipe)
    {
        try
        {
            // Anonymous: whoever made the pipe can't act with this process' rights.
            using var to = new NamedPipeClientStream(".", pipe, PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Anonymous);
            to.Connect(5000);
            using var lines = new StreamWriter(to, new UTF8Encoding(false)) { AutoFlush = false };
            LookAtPrograms();
            using var trace = new Trace();
            lines.WriteLine("ready");
            lines.Flush();
            while (true)
            {
                for (var i = 0; i < 5; i++) { Thread.Sleep(200); LookAtPrograms(); }
                foreach (var (pid, received, sent) in Take()) lines.WriteLine($"{received}\t{sent}\t{pid}\t{PathOf(pid)}");
                lines.WriteLine(".");                      // the second is over; also how a gone Grim is noticed
                lines.Flush();
            }
        }
        catch (IOException) { return 0; }                  // Grim stopped listening
        catch (Exception ex) { Log.Error("internet", "The meter stopped", ex); return 1; }
    }

    private static List<(int Pid, long Received, long Sent)> Take()
    {
        lock (Gate)
        {
            var now = Counted.Select(c => (c.Key, c.Value.Received, c.Value.Sent)).ToList();
            Counted.Clear();
            return now;
        }
    }

    /// Which program each process number belongs to. Windows tells about packets up to a second late, and by then a short-lived
    /// program is gone; and it gives the numbers of closed programs to new ones. So new processes are noted as they come.
    private static void LookAtPrograms()
    {
        var all = new int[8192];
        if (!K32EnumProcesses(all, all.Length * sizeof(int), out var bytes)) return;
        var now = all.Take(bytes / sizeof(int)).ToHashSet();
        lock (Gate)
        {
            if (Paths.Count > 4000) foreach (var pid in Paths.Keys.Where(p => !now.Contains(p)).ToList()) Paths.Remove(pid);
            foreach (var pid in now) if (!_running.Contains(pid)) { Paths.Remove(pid); PathOf(pid); }
            _running = now;
        }
    }

    [DllImport("kernel32.dll")] private static extern bool K32EnumProcesses([Out] int[] pids, int size, out int used);

    private static string PathOf(int pid)
    {
        lock (Gate) return Paths.TryGetValue(pid, out var known) ? known : Paths[pid] = pid <= 4 ? "System" : ProcessPaths.ImagePath(pid) ?? "";
    }

    /// One packet. Events 10 and 26 are TCP sent (IPv4, IPv6), 11 and 27 received; 42, 58 and 43, 59 the same for UDP.
    /// They start with the process (4 bytes), the size (4) and the two addresses.
    internal static (int Pid, int Size, bool Sent)? Read(ushort id, ReadOnlySpan<byte> data)
    {
        var six = id is 26 or 27 or 58 or 59;
        if (!six && id is not (10 or 11 or 42 or 43)) return null;
        var length = six ? 16 : 4;
        if (data.Length < 8 + 2 * length) return null;
        // Between two of the PC's or the home's own addresses it isn't the internet.
        if (!Public(data.Slice(8, length)) && !Public(data.Slice(8 + length, length))) return null;
        return (BinaryPrimitives.ReadInt32LittleEndian(data), BinaryPrimitives.ReadInt32LittleEndian(data[4..]), id is 10 or 26 or 42 or 58);
    }

    /// An address on the internet: not this PC, the home network, a link, a group or nowhere.
    internal static bool Public(ReadOnlySpan<byte> a)
    {
        if (a.Length == 16)
        {
            var address = new IPAddress(a);
            if (address.IsIPv4MappedToIPv6) return Public(a[12..]);
            return (a[0] & 0xE0) == 0x20;                  // 2000::/3
        }
        return !(a[0] is 0 or 10 or 127 or >= 224 || a[0] == 192 && a[1] == 168 || a[0] == 172 && a[1] is >= 16 and < 32
                 || a[0] == 169 && a[1] == 254 || a[0] == 100 && a[1] is >= 64 and < 128);
    }

    /// The event session: starts Windows' own provider and listens to it on a thread of its own.
    private sealed class Trace : IDisposable
    {
        private static readonly Guid KernelNetwork = new("7DD42A49-5329-4832-8DFD-43D979153A88");
        private readonly OnEvent _event = Note;            // Windows only has a pointer to it
        private readonly ulong _session, _open;
        private static readonly byte[] _start = new byte[64];  // only the meter's one thread uses it

        public Trace()
        {
            Stop();                                        // one that was left behind when a meter was killed
            var properties = Properties();
            try
            {
                Check(StartTrace(out _session, SessionName, properties), "start");
                // 0x30: IPv4 and IPv6.
                Check(EnableTraceEx2(_session, KernelNetwork, 1, 4, 0x30, 0, 0, 0), "enable");
            }
            finally { Marshal.FreeHGlobal(properties); }
            var log = new LogFile { LoggerName = SessionName, Mode = 0x10000100, Event = Marshal.GetFunctionPointerForDelegate(_event) };   // real time, event records
            _open = OpenTrace(ref log);
            if (_open == ulong.MaxValue) throw new System.ComponentModel.Win32Exception();
            new Thread(() => ProcessTrace([_open], 1, 0, 0)) { IsBackground = true, Name = "Net meter" }.Start();
        }

        private static void Check(uint error, string what) { if (error != 0) throw new System.ComponentModel.Win32Exception((int)error, $"{what}: {error}"); }

        private static void Note(IntPtr record)
        {
            // EVENT_RECORD: the header is 80 bytes with the event's id at 40; UserDataLength is at 86, UserData at 96.
            var length = (ushort)Marshal.ReadInt16(record, 86);
            var data = Marshal.ReadIntPtr(record, 96);
            if (data == 0 || length == 0) return;
            length = Math.Min(length, (ushort)_start.Length);
            Marshal.Copy(data, _start, 0, length);
            var packet = Read((ushort)Marshal.ReadInt16(record, 40), _start.AsSpan(0, length));
            if (packet is not var (pid, size, sent) || size <= 0) return;
            lock (Gate)
            {
                var (r, s) = Counted.GetValueOrDefault(pid);
                Counted[pid] = sent ? (r, s + size) : (r + size, s);
            }
        }

        /// EVENT_TRACE_PROPERTIES (120 bytes) with room for the name behind it.
        private static IntPtr Properties()
        {
            const int size = 120, name = 256;
            var p = Marshal.AllocHGlobal(size + name);
            for (var i = 0; i < size + name; i += 4) Marshal.WriteInt32(p, i, 0);
            Marshal.WriteInt32(p, 0, size + name);
            Marshal.WriteInt32(p, 40, 1);                  // the clock
            Marshal.WriteInt32(p, 44, 0x20000);            // WNODE_FLAG_TRACED_GUID
            Marshal.WriteInt32(p, 48, 64);                 // KB for a buffer
            Marshal.WriteInt32(p, 64, 0x100);              // real time, no file
            Marshal.WriteInt32(p, 68, 1);                  // hand over every second
            Marshal.WriteInt32(p, 116, size);              // where the name goes
            return p;
        }

        private static void Stop()
        {
            var properties = Properties();
            try { ControlTrace(0, SessionName, properties, 1); } finally { Marshal.FreeHGlobal(properties); }
        }

        public void Dispose()
        {
            Stop();
            if (_open is not (0 or ulong.MaxValue)) CloseTrace(_open);
        }

        private delegate void OnEvent(IntPtr record);

        /// EVENT_TRACE_LOGFILEW, 448 bytes on 64-bit Windows; only what a real-time session needs.
        [StructLayout(LayoutKind.Explicit, Size = 448, CharSet = CharSet.Unicode)]
        private struct LogFile
        {
            [FieldOffset(8)][MarshalAs(UnmanagedType.LPWStr)] public string LoggerName;
            [FieldOffset(28)] public uint Mode;
            [FieldOffset(424)] public IntPtr Event;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern uint StartTrace(out ulong session, string name, IntPtr properties);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern uint ControlTrace(ulong session, string name, IntPtr properties, uint what);
        [DllImport("advapi32.dll")] private static extern uint EnableTraceEx2(ulong session, in Guid provider, uint what, byte level, ulong any, ulong all, uint timeout, IntPtr parameters);
        [DllImport("advapi32.dll", EntryPoint = "OpenTraceW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ulong OpenTrace(ref LogFile log);
        [DllImport("advapi32.dll")] private static extern uint ProcessTrace(ulong[] traces, uint count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")] private static extern uint CloseTrace(ulong trace);
    }
}
