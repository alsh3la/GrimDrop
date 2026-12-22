using System.Runtime.InteropServices;

namespace Drop;

/// iPhone as a microphone for Zoom, Teams, Discord… on this PC.
/// Grim on iPhone streams 48 kHz mono 16-bit PCM over the Drop link: mic{start} → audio records (20 ms each) → mic{stop}.
/// Windows doesn't let apps create a microphone, so the audio is played into VB-Audio Virtual Cable's "CABLE Input"
/// (free, vb-audio.com/Cable); apps then pick "CABLE Output" as their microphone.
/// WASAPI shared mode, event driven, with Windows converting our format to the cable's. A jitter buffer waits for
/// 60 ms before playing; if more than 250 ms piles up (Wi-Fi burst), the oldest audio is dropped so the delay never grows.
/// Paired devices only, one phone at a time.
public sealed class PhoneMic : IDisposable
{
    public const int SampleRate = 48_000;
    private const int PrimeSamples = SampleRate * 60 / 1000;      // start playing after 60 ms
    private const int MaxSamples = SampleRate * 250 / 1000;       // more than this → drop the oldest
    private const int KeepSamples = SampleRate * 80 / 1000;       // …down to this

    private static readonly string[] CableNames = ["CABLE Input", "VB-Audio Virtual Cable"];

    private readonly object _lock = new();
    private readonly short[] _ring = new short[SampleRate];       // 1 s
    private int _read, _count;
    private bool _primed;

    private Thread? _thread;
    private volatile bool _running;
    private string? _peer;

    /// Title, text: shown as a Windows notification.
    public event Action<string, string>? Notice;

    /// The phone streaming right now, or null.
    public string? ActivePeer { get { lock (_lock) return _running ? _peer : null; } }

    /// Opens the virtual cable for `peer`. Returns null when it works, or the reason for the phone.
    public Task<string?> StartAsync(string peer, string pcName)
    {
        lock (_lock)
        {
            if (_running && _peer == peer) return Task.FromResult<string?>(null);
        }
        StopInternal();

        var ready = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            _peer = peer;
            _read = _count = 0;
            _primed = false;
            _running = true;
        }
        _thread = new Thread(() => Render(ready)) { IsBackground = true, Name = "Grim phone mic", Priority = ThreadPriority.Highest };
        _thread.Start();
        return ready.Task.ContinueWith(t =>
        {
            var reason = t.Result;
            if (reason is null)
            {
                Log.Info("mic", $"{peer} is the microphone (CABLE Output)");
                Notice?.Invoke($"{peer} is your microphone", "In Zoom, Teams or Discord choose “CABLE Output” as the microphone.");
            }
            else
            {
                Log.Info("mic", $"couldn't start for {peer}: {reason}");
                reason = reason.Replace("this PC", pcName);
            }
            return reason;
        }, TaskScheduler.Default);
    }

    /// Stops if `peer` is the one streaming (any phone when null).
    public void Stop(string? peer = null)
    {
        lock (_lock)
        {
            if (!_running || (peer is not null && peer != _peer)) return;
        }
        var who = _peer;
        StopInternal();
        Log.Info("mic", $"{who} stopped being the microphone");
        Notice?.Invoke("Phone microphone off", $"{who} stopped sending audio.");
    }

    /// One audio record from the phone: little-endian 16-bit mono at 48 kHz.
    public void Feed(string peer, ReadOnlySpan<byte> pcm)
    {
        var samples = MemoryMarshal.Cast<byte, short>(pcm[..(pcm.Length & ~1)]);
        lock (_lock)
        {
            if (!_running || peer != _peer) return;
            foreach (var s in samples)
            {
                var write = (_read + _count) % _ring.Length;
                _ring[write] = BitConverter.IsLittleEndian ? s : System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(s);
                if (_count < _ring.Length) _count++;
                else _read = (_read + 1) % _ring.Length;
            }
            if (_count > MaxSamples)
            {
                var drop = _count - KeepSamples;
                _read = (_read + drop) % _ring.Length;
                _count -= drop;
            }
            if (!_primed && _count >= PrimeSamples) _primed = true;
        }
    }

    private void StopInternal()
    {
        Thread? thread;
        lock (_lock)
        {
            _running = false;
            thread = _thread;
            _thread = null;
        }
        thread?.Join(1000);
    }

    /// Takes up to `want` samples; pads with silence while waiting for the buffer to fill.
    private int Take(short[] into, int want)
    {
        lock (_lock)
        {
            if (!_primed) return 0;
            var n = Math.Min(want, _count);
            for (var i = 0; i < n; i++) into[i] = _ring[(_read + i) % _ring.Length];
            _read = (_read + n) % _ring.Length;
            _count -= n;
            if (_count == 0) _primed = false;                         // ran dry: wait for 60 ms again
            return n;
        }
    }

    // MARK: WASAPI render thread (COM objects live and die on this thread)

    private void Render(TaskCompletionSource<string?> ready)
    {
        IAudioClient? client = null;
        IAudioRenderClient? render = null;
        IntPtr format = IntPtr.Zero;
        IntPtr task = IntPtr.Zero;
        using var wake = new AutoResetEvent(false);
        var started = false;
        try
        {
            var device = FindCable();
            if (device is null)
            {
                ready.TrySetResult("Install VB-Audio Virtual Cable on this PC (free, vb-audio.com/Cable), then try again.");
                return;
            }

            var iidClient = typeof(IAudioClient).GUID;
            try
            {
                Check(device.Activate(ref iidClient, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var obj), "Activate");
                client = (IAudioClient)obj;
            }
            finally { Marshal.ReleaseComObject(device); }

            format = Marshal.AllocHGlobal(18);                         // WAVEFORMATEX: PCM 16-bit mono 48 kHz
            Marshal.WriteInt16(format, 0, 1);
            Marshal.WriteInt16(format, 2, 1);
            Marshal.WriteInt32(format, 4, SampleRate);
            Marshal.WriteInt32(format, 8, SampleRate * 2);
            Marshal.WriteInt16(format, 12, 2);
            Marshal.WriteInt16(format, 14, 16);
            Marshal.WriteInt16(format, 16, 0);

            const uint flags = 0x00040000      // AUDCLNT_STREAMFLAGS_EVENTCALLBACK
                             | 0x80000000      // AUTOCONVERTPCM
                             | 0x08000000;     // SRC_DEFAULT_QUALITY
            Check(client.Initialize(0 /* shared */, flags, 300_000 /* 30 ms */, 0, format, IntPtr.Zero), "Initialize");
            Check(client.SetEventHandle(wake.SafeWaitHandle.DangerousGetHandle()), "SetEventHandle");
            Check(client.GetBufferSize(out var bufferFrames), "GetBufferSize");
            var iidRender = typeof(IAudioRenderClient).GUID;
            Check(client.GetService(ref iidRender, out var renderObj), "GetService");
            render = (IAudioRenderClient)renderObj;

            task = AvSetMmThreadCharacteristics("Pro Audio", out _);
            Check(client.Start(), "Start");
            started = true;
            ready.TrySetResult(null);

            var scratch = new short[bufferFrames];
            while (_running)
            {
                if (!wake.WaitOne(200)) continue;
                if (client.GetCurrentPadding(out var padding) < 0) break;
                var free = (int)(bufferFrames - padding);
                if (free <= 0) continue;
                if (render.GetBuffer((uint)free, out var data) < 0) break;
                var got = Take(scratch, free);
                if (got < free) Array.Clear(scratch, got, free - got);
                Marshal.Copy(scratch, 0, data, free);
                render.ReleaseBuffer((uint)free, 0);
            }
            if (_running)
            {
                Log.Info("mic", "audio output stopped (device removed or changed)");
                Notice?.Invoke("Phone microphone stopped", "The virtual cable went away. Start it again from the iPhone.");
            }
        }
        catch (Exception ex)
        {
            Log.Info("mic", $"audio output failed: {ex.Message}");
            ready.TrySetResult($"Couldn't open the virtual cable on this PC: {ex.Message}");
        }
        finally
        {
            if (started) try { client?.Stop(); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
            if (task != IntPtr.Zero) AvRevertMmThreadCharacteristics(task);
            if (render is not null) Marshal.ReleaseComObject(render);
            if (client is not null) Marshal.ReleaseComObject(client);
            if (format != IntPtr.Zero) Marshal.FreeHGlobal(format);
            lock (_lock) { _running = false; }
        }
    }

    private static IMMDevice? FindCable()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        Check(enumerator.EnumAudioEndpoints(0 /* render */, 1 /* active */, out var collection), "EnumAudioEndpoints");
        collection.GetCount(out var count);
        for (uint i = 0; i < count; i++)
        {
            if (collection.Item(i, out var device) < 0) continue;
            var name = FriendlyName(device);
            if (name is not null && CableNames.Any(c => name.Contains(c, StringComparison.OrdinalIgnoreCase))) return device;
            Marshal.ReleaseComObject(device);
        }
        return null;
    }

    private static string? FriendlyName(IMMDevice device)
    {
        if (device.OpenPropertyStore(0 /* STGM_READ */, out var store) < 0) return null;
        try
        {
            var key = new PropertyKey { Fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };
            if (store.GetValue(ref key, out var value) < 0) return null;
            try { return value.Vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.Pointer) : null; }
            finally { PropVariantClear(ref value); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException($"{what} failed (0x{hr:X8})", hr);
    }

    public void Dispose() => StopInternal();

    // MARK: Interop

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)] private static extern IntPtr AvSetMmThreadCharacteristics(string task, out uint index);
    [DllImport("avrt.dll")] private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Fmtid; public int Pid; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public IntPtr Pointer;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
    }
}
