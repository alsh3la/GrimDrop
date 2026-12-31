using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Drop;

/// The sound for a recording: what the PC plays, the microphone, or both mixed. 48 kHz stereo.
/// Every piece has the time it was played or heard, and goes to that place on the recording's own timeline, so sound and picture stay together
/// and silence, when Windows sends nothing at all, stays silence.
internal sealed class CaptureAudio : IDisposable
{
    public const int Rate = 48_000, FrameBytes = 4;                 // 16-bit stereo in the file
    private const int Piece = Rate / 50;                            // 20 ms
    private const int Tolerance = Rate * 40 / 1000;                 // closer than this, a piece just follows the one before

    private readonly object _gate = new();
    private readonly float[] _line = new float[Rate * 4 * 2];       // 4 seconds of the timeline, going round
    private readonly List<Thread> _threads = [];
    private volatile bool _stopped;
    private long _start;                                            // when the recording began (Stopwatch), 0 before
    private long _read;                                             // frames already given out

    public string? Problem { get; private set; }

    public CaptureAudio(bool sound, bool microphone)
    {
        if (sound) Listen(0, "the PC's sound");
        if (microphone) Listen(1, "the microphone");
    }

    public void Begin(long start) { lock (_gate) _start = start; }

    /// The next 20 ms of sound if all of it is before `until`.
    public (byte[] Pcm, TimeSpan At)? Take(TimeSpan until)
    {
        lock (_gate)
        {
            if ((_read + Piece) * TimeSpan.TicksPerSecond / Rate > until.Ticks) return null;
            var pcm = new byte[Piece * FrameBytes];
            var samples = MemoryMarshal.Cast<byte, short>(pcm.AsSpan());
            for (var i = 0; i < samples.Length; i++)
            {
                ref var value = ref _line[(int)((_read * 2 + i) % _line.Length)];
                samples[i] = (short)(Math.Clamp(value, -1f, 1f) * short.MaxValue);
                value = 0;
            }
            var at = TimeSpan.FromTicks(_read * TimeSpan.TicksPerSecond / Rate);
            _read += Piece;
            return (pcm, at);
        }
    }

    /// Adds sound at its place. `next` is where this source's sound ended so far.
    internal void Put(ReadOnlySpan<float> samples, long heard, ref long next)
    {
        lock (_gate)
        {
            if (_start == 0) return;
            var at = (heard - _start) * Rate / Stopwatch.Frequency;
            if (next < 0 || Math.Abs(at - next) > Tolerance) next = at;
            var room = _read + _line.Length / 2;
            for (var i = 0; i < samples.Length; i += 2, next++)
            {
                if (next < _read || next >= room) continue;         // before the beginning, or too late
                var place = (int)(next * 2 % _line.Length);
                _line[place] += samples[i];
                _line[place + 1] += samples[i + 1];
            }
        }
    }

    // MARK: WASAPI. COM objects live and die on the source's own thread.

    private void Listen(int flow, string name)
    {
        var thread = new Thread(() =>
        {
            var worked = false;
            while (!_stopped)
            {
                // Comes back when the headset is unplugged or another one is chosen, and then takes the new one.
                try { Capture(flow, ref worked); }
                catch (Exception ex)
                {
                    if (!worked && Problem is null)
                    {
                        Problem = $"Windows didn't give Grim {name}.";
                        Log.Warn("capture", $"{name}: {ex.Message}");
                    }
                }
                for (var i = 0; i < 10 && !_stopped; i++) Thread.Sleep(50);
            }
        }) { IsBackground = true, Name = "Grim recording sound", Priority = ThreadPriority.Highest };
        thread.Start();
        _threads.Add(thread);
    }

    private void Capture(int flow, ref bool worked)
    {
        IMMDeviceEnumerator? all = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        var format = IntPtr.Zero;
        try
        {
            all = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            Check(all.GetDefaultAudioEndpoint(flow, 0, out device), "No device");
            Check(device.GetId(out var id), "GetId");
            var wanted = typeof(IAudioClient).GUID;
            Check(device.Activate(ref wanted, 23, IntPtr.Zero, out var made), "Activate");
            client = (IAudioClient)made;

            format = Marshal.AllocHGlobal(18);                      // WAVEFORMATEX: 32-bit float, stereo
            Marshal.WriteInt16(format, 0, 3);
            Marshal.WriteInt16(format, 2, 2);
            Marshal.WriteInt32(format, 4, Rate);
            Marshal.WriteInt32(format, 8, Rate * 8);
            Marshal.WriteInt16(format, 12, 8);
            Marshal.WriteInt16(format, 14, 32);
            Marshal.WriteInt16(format, 16, 0);
            // Windows turns the device's own format into this one. Loopback: what is played on it.
            var flags = 0x80000000u | 0x08000000u | (flow == 0 ? 0x00020000u : 0);
            Check(client.Initialize(0, flags, 2_000_000 /* 200 ms */, 0, format, IntPtr.Zero), "Initialize");
            wanted = typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref wanted, out var service), "GetService");
            capture = (IAudioCaptureClient)service;
            Check(client.Start(), "Start");
            worked = true;

            var next = -1L;
            var samples = Array.Empty<float>();
            for (var turn = 1; !_stopped; turn++)
            {
                Thread.Sleep(10);
                Check(capture.GetNextPacketSize(out var waiting), "The device went away");
                while (waiting > 0 && !_stopped)
                {
                    Check(capture.GetBuffer(out var data, out var frames, out var about, out _, out var at), "GetBuffer");
                    var count = (int)frames * 2;
                    if (samples.Length < count) samples = new float[count];
                    if ((about & 2) != 0 || data == IntPtr.Zero) Array.Clear(samples, 0, count);
                    else Marshal.Copy(data, samples, 0, count);
                    capture.ReleaseBuffer(frames);
                    // `at` counts in 100 ns; Stopwatch is the same clock. Without a time, it was heard just now.
                    var heard = (about & 4) != 0 || at == 0 ? Stopwatch.GetTimestamp() - (long)frames * Stopwatch.Frequency / Rate
                        : (long)(at / (double)TimeSpan.TicksPerSecond * Stopwatch.Frequency);
                    Put(samples.AsSpan(0, count), heard, ref next);
                    Check(capture.GetNextPacketSize(out waiting), "The device went away");
                }
                // Every 2 seconds: is this still the one Windows uses?
                if (turn % 200 == 0 && all.GetDefaultAudioEndpoint(flow, 0, out var now) >= 0)
                {
                    now.GetId(out var newId);
                    Marshal.ReleaseComObject(now);
                    if (newId != id) return;
                }
            }
        }
        finally
        {
            try { client?.Stop(); } catch (Exception ex) { Log.Quiet(ex); }
            foreach (var o in new object?[] { capture, client, device, all }) if (o is not null) Marshal.ReleaseComObject(o);
            if (format != IntPtr.Zero) Marshal.FreeHGlobal(format);
        }
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException($"{what} (0x{hr:X8})", hr);
    }

    public void Dispose()
    {
        _stopped = true;
        foreach (var t in _threads) t.Join(1000);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object made);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int share, uint flags, long duration, long period, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int share, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long usual, out long least);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong place, out ulong at);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
