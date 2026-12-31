using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using Windows.Foundation.Metadata;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.Streams;
using WinRT;

namespace Drop;

/// A place on the screen in physical pixels, counted from the main monitor's corner.
public readonly record struct Area(int X, int Y, int Width, int Height)
{
    /// The part of this area that is inside the other one.
    public Area Inside(Area other)
    {
        int x = Math.Max(X, other.X), y = Math.Max(Y, other.Y);
        return new(x, y, Math.Max(0, Math.Min(X + Width, other.X + other.Width) - x), Math.Max(0, Math.Min(Y + Height, other.Y + other.Height) - y));
    }

    /// At least this large and with even sides, as video needs, moved and cut so it stays on the monitor.
    public Area ForVideo(Area monitor)
    {
        int w = Math.Min(Math.Max(Width, 256), monitor.Width) & ~1, h = Math.Min(Math.Max(Height, 144), monitor.Height) & ~1;
        return new(Math.Clamp(X - (w - Width) / 2, monitor.X, monitor.X + monitor.Width - w), Math.Clamp(Y - (h - Height) / 2, monitor.Y, monitor.Y + monitor.Height - h), w, h);
    }
}

/// Records a part of one monitor into an .mp4 (H.264 and AAC): Windows' own screen capture gives the pictures, CaptureAudio the sound, and Windows' own
/// encoder, on the graphics card where there is one, writes the file. Nothing is injected anywhere, so games and their anti-cheats don't see it.
/// The file is called .part until it is complete.
public sealed class ScreenRecorder
{
    public sealed record Options(IntPtr Monitor, Area MonitorArea, Area Area)
    {
        public int Fps { get; init; } = 60;
        public bool Small { get; init; }              // smaller files instead of the best picture
        public bool Sound { get; init; } = true;      // what the PC plays
        public bool Microphone { get; init; }
        public bool Cursor { get; init; } = true;
    }

    private const long Second = TimeSpan.TicksPerSecond;
    private static readonly TimeSpan AudioDelay = TimeSpan.FromMilliseconds(300);         // sound is mixed this much later, when all of it is there
    private const int MostTextures = 14, MostWaiting = 8;

    private readonly Options _o;
    private readonly Area _area;
    private readonly string _path, _part;
    private readonly GraphicsDevice _gpu;
    private readonly GraphicsCaptureItem _item;
    private readonly Direct3D11CaptureFramePool _frames;
    private readonly GraphicsCaptureSession _session;
    private readonly CaptureAudio? _audio;
    private readonly Channel<MediaStreamSample> _video = Channel.CreateUnbounded<MediaStreamSample>(), _sound = Channel.CreateUnbounded<MediaStreamSample>();
    private readonly TaskCompletionSource _began = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim _firstFrame = new(), _firstRequest = new(), _stop = new();
    private readonly object _gate = new();
    private readonly Queue<GraphicsDevice.Texture> _free = new();
    private readonly List<GraphicsDevice.Texture> _textures = [];
    private readonly GraphicsDevice.Texture _latest;
    private Windows.Graphics.SizeInt32 _size;
    private long _start;
    private bool _closed;

    public static bool Supported
    {
        get { try { return GraphicsCaptureSession.IsSupported(); } catch { return false; } }
    }

    /// Starts recording. Returns once the first picture is on its way into the file.
    public static async Task<ScreenRecorder> StartAsync(string path, Options options)
    {
        await AllowNoBorderAsync();
        var recorder = await Task.Run(() => new ScreenRecorder(path, options));
        recorder.Finished = Task.Run(recorder.RunAsync);
        await Task.WhenAny(recorder._began.Task, recorder.Finished);
        await (recorder._began.Task.IsCompletedSuccessfully ? Task.CompletedTask : recorder.Finished);
        return recorder;
    }

    /// Ends when the file is complete, or fails with what went wrong.
    public Task Finished { get; private set; } = Task.CompletedTask;
    public string FilePath => _path;
    public Area Recorded => _area;
    public TimeSpan Elapsed => _start == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(_start);
    /// Why a sound that was asked for isn't in the recording.
    public string? SoundProblem => _audio?.Problem;
    /// Pictures that came too late for the file: the PC couldn't keep up.
    public int Dropped { get; private set; }
    public int Written { get; private set; }

    public Task StopAsync() { _stop.Set(); return Finished; }

    private ScreenRecorder(string path, Options o)
    {
        _o = o;
        _path = path;
        _part = path + ".part";
        _area = o.Area.Inside(o.MonitorArea).ForVideo(o.MonitorArea);
        _gpu = new GraphicsDevice();
        try
        {
            _item = GraphicsDevice.ItemFor(o.Monitor);
            _latest = _gpu.NewTexture(_area.Width, _area.Height);
            _size = _item.Size;
            _frames = Direct3D11CaptureFramePool.CreateFreeThreaded(_gpu.Device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _size);
            _session = _frames.CreateCaptureSession(_item);
            SetUp(_session, o.Cursor);
            _frames.FrameArrived += OnFrame;
            _item.Closed += (_, _) => _stop.Set();                 // the monitor went away: keep what there is
            if (o.Sound || o.Microphone) _audio = new CaptureAudio(o.Sound, o.Microphone);
            _session.StartCapture();
        }
        catch { Close(); throw; }
    }

    private static async Task AllowNoBorderAsync()
    {
        try
        {
            if (ApiInformation.IsTypePresent("Windows.Graphics.Capture.GraphicsCaptureAccess"))
                await GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless);
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    private static void SetUp(GraphicsCaptureSession session, bool cursor)
    {
        const string type = "Windows.Graphics.Capture.GraphicsCaptureSession";
        if (ApiInformation.IsPropertyPresent(type, "IsCursorCaptureEnabled")) session.IsCursorCaptureEnabled = cursor;
        // Windows' yellow line around what is captured; before Windows 11 it can't be turned off.
        try { if (ApiInformation.IsPropertyPresent(type, "IsBorderRequired")) session.IsBorderRequired = false; } catch (Exception ex) { Log.Quiet(ex); }
    }

    // MARK: Pictures

    private void OnFrame(Direct3D11CaptureFramePool pool, object _)
    {
        try
        {
            lock (_gate)
            {
                if (_closed) return;
                using var frame = pool.TryGetNextFrame();
                if (frame is null) return;
                if (frame.ContentSize is var now && (now.Width != _size.Width || now.Height != _size.Height))
                {
                    _size = now;                                  // another resolution; the next picture has it
                    pool.Recreate(_gpu.Device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, now);
                    return;
                }
                var part = new Area(_area.X - _o.MonitorArea.X, _area.Y - _o.MonitorArea.Y, _area.Width, _area.Height).Inside(new(0, 0, _size.Width, _size.Height));
                if (part.Width == 0 || part.Height == 0) return;
                _gpu.CopyPart(frame.Surface, part, _latest);
            }
            _firstFrame.Set();
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    /// The newest picture as a sample for the file, or null when the encoder still holds every texture.
    private MediaStreamSample? Picture(TimeSpan at)
    {
        GraphicsDevice.Texture texture;
        lock (_gate)
        {
            // A few stay untouched a little longer, in case the graphics card hasn't quite finished reading one that was given back.
            if (_free.Count > 3 || (_textures.Count >= MostTextures && _free.Count > 0)) texture = _free.Dequeue();
            else if (_textures.Count < MostTextures) _textures.Add(texture = _gpu.NewTexture(_area.Width, _area.Height));
            else return null;
            _gpu.Copy(_latest, texture);
        }
        var sample = MediaStreamSample.CreateFromDirect3D11Surface(texture.Surface, at);
        sample.Duration = TimeSpan.FromTicks(Second / _o.Fps);
        sample.Processed += (_, _) => { lock (_gate) if (!_closed) _free.Enqueue(texture); };
        return sample;
    }

    /// Runs beside the encoder: one picture for each step of the clock, also when nothing moved, and the sound up to a moment ago.
    private void Pace()
    {
        using var clock = new PreciseWait();
        try
        {
            if (WaitHandle.WaitAny([_firstRequest.WaitHandle, _stop.WaitHandle]) == 1) return;
            if (!_firstFrame.Wait(5000)) { Log.Warn("capture", "Windows gave no picture of the screen"); return; }
            _start = Stopwatch.GetTimestamp();
            _audio?.Begin(_start);
            _began.TrySetResult();
            for (long n = 0; !_stop.IsSet;)
            {
                clock.Wait(n * Second / _o.Fps - Elapsed.Ticks);
                if (_video.Reader.Count < MostWaiting && Picture(TimeSpan.FromTicks(n * Second / _o.Fps)) is { } sample) { _video.Writer.TryWrite(sample); Written++; }
                else Dropped++;
                WriteSound(Elapsed - AudioDelay);
                n = Math.Max(n + 1, Elapsed.Ticks * _o.Fps / Second);
            }
            var end = Elapsed;
            if (_audio is not null) Thread.Sleep(AudioDelay);
            WriteSound(end);
        }
        catch (Exception ex) { Log.Error("capture", "Recording stopped", ex); }
        finally { _stop.Set(); _video.Writer.TryComplete(); _sound.Writer.TryComplete(); }
    }

    private void WriteSound(TimeSpan until)
    {
        while (_audio?.Take(until) is var (pcm, at))
        {
            var sample = MediaStreamSample.CreateFromBuffer(pcm.AsBuffer(), at);
            sample.Duration = TimeSpan.FromTicks(pcm.Length / CaptureAudio.FrameBytes * Second / CaptureAudio.Rate);
            _sound.Writer.TryWrite(sample);
        }
    }

    // MARK: The file

    private async Task RunAsync()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var pace = new Thread(Pace) { IsBackground = true, Name = "Grim recording", Priority = ThreadPriority.AboveNormal };
            pace.Start();
            // The graphics card's encoder first. One that refuses this size leaves it to Windows' own.
            foreach (var hardware in new[] { true, false })
                try { await EncodeAsync(hardware); break; }
                catch (Exception ex) when (hardware && !_began.Task.IsCompleted && !_stop.IsSet) { Log.Warn("capture", $"The graphics card's encoder didn't start (0x{ex.HResult:X8})"); }
            _stop.Set();
            pace.Join();
            if (!_began.Task.IsCompleted) throw new InvalidOperationException("Windows gave no picture of the screen.");
            File.Move(_part, _path, overwrite: true);
        }
        catch
        {
            _stop.Set();
            try { File.Delete(_part); } catch (Exception ex) { Log.Quiet(ex); }
            throw;
        }
        finally { Close(); }
    }

    private async Task EncodeAsync(bool hardware)
    {
        var picture = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)_area.Width, (uint)_area.Height);
        picture.FrameRate.Numerator = (uint)_o.Fps;
        picture.FrameRate.Denominator = 1;
        var video = new VideoStreamDescriptor(picture);
        var pcm = AudioEncodingProperties.CreatePcm(CaptureAudio.Rate, 2, 16);
        var source = _audio is null ? new MediaStreamSource(video) : new MediaStreamSource(video, new AudioStreamDescriptor(pcm));
        source.BufferTime = TimeSpan.Zero;
        source.Starting += (_, e) => e.Request.SetActualStartPosition(TimeSpan.Zero);
        source.SampleRequested += async (_, e) =>
        {
            var request = e.Request;
            var wait = request.GetDeferral();
            try
            {
                var isVideo = request.StreamDescriptor is VideoStreamDescriptor;
                if (isVideo) _firstRequest.Set();
                var samples = (isVideo ? _video : _sound).Reader;
                // No sample means the end of this stream.
                if (await samples.WaitToReadAsync().ConfigureAwait(false) && samples.TryRead(out var sample)) request.Sample = sample;
            }
            catch (Exception ex) { Log.Quiet(ex); }
            finally { wait.Complete(); }
        };

        var (width, height) = FileSize(_area.Width, _area.Height);
        var profile = new MediaEncodingProfile { Container = new ContainerEncodingProperties { Subtype = MediaEncodingSubtypes.Mpeg4 }, Video = VideoEncodingProperties.CreateH264() };
        profile.Video.Width = (uint)width;
        profile.Video.Height = (uint)height;
        profile.Video.Bitrate = Bitrate(width, height, _o.Fps, _o.Small);
        profile.Video.FrameRate.Numerator = (uint)_o.Fps;
        profile.Video.FrameRate.Denominator = 1;
        profile.Video.PixelAspectRatio.Numerator = profile.Video.PixelAspectRatio.Denominator = 1;
        profile.Video.ProfileId = H264ProfileIds.High;
        if (_audio is not null) profile.Audio = AudioEncodingProperties.CreateAac(CaptureAudio.Rate, 2, 192_000);

        using var file = await FileRandomAccessStream.OpenAsync(_part, FileAccessMode.ReadWrite, StorageOpenOptions.None, FileOpenDisposition.CreateAlways);
        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = hardware };
        var ready = await transcoder.PrepareMediaStreamSourceTranscodeAsync(source, file, profile);
        if (!ready.CanTranscode) throw new InvalidOperationException($"This PC can't make the video ({ready.FailureReason}).");
        await ready.TranscodeAsync();
    }

    /// H.264 encoders stop at 4096 pixels: a wider screen is made smaller, in the same shape.
    internal static (int Width, int Height) FileSize(int width, int height)
    {
        var scale = Math.Min(1, Math.Min(4096.0 / width, 2304.0 / height));
        return ((int)(width * scale) & ~1, (int)(height * scale) & ~1);
    }

    /// 1080p at 60 pictures a second: 16 Mbit/s, or 6 for smaller files. Text stays sharp in the first.
    internal static uint Bitrate(int width, int height, int fps, bool small) =>
        (uint)Math.Clamp(width * (double)height * fps * (small ? 0.05 : 0.13), small ? 1_000_000 : 3_000_000, small ? 25_000_000 : 60_000_000);

    private void Close()
    {
        _audio?.Dispose();
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            foreach (var t in _textures) t.Dispose();
            _latest?.Dispose();
        }
        try { _session?.Dispose(); _frames?.Dispose(); } catch (Exception ex) { Log.Quiet(ex); }
        while (_video.Reader.TryRead(out _)) { }
        _gpu.Dispose();
    }

    // MARK: One picture

    /// A monitor as it is now, also when a game has it for itself. BGRA, from the top.
    public static async Task<(byte[] Pixels, int Width, int Height)> SnapAsync(IntPtr monitor)
    {
        await AllowNoBorderAsync();
        return await Task.Run(() =>
        {
            using var gpu = new GraphicsDevice();
            var item = GraphicsDevice.ItemFor(monitor);
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(gpu.Device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, item.Size);
            using var session = pool.CreateCaptureSession(item);
            SetUp(session, cursor: false);
            using var came = new ManualResetEventSlim();
            pool.FrameArrived += (_, _) => { try { came.Set(); } catch (ObjectDisposedException) { } };
            session.StartCapture();
            if (!came.Wait(2000)) throw new TimeoutException("Windows gave no picture of the screen.");
            using var frame = pool.TryGetNextFrame() ?? throw new InvalidOperationException("Windows gave no picture of the screen.");
            return (gpu.Read(frame.Surface, item.Size.Width, item.Size.Height), item.Size.Width, item.Size.Height);
        });
    }

    /// Waits to a fraction of a millisecond; Thread.Sleep is up to 16 ms late, a whole picture.
    private sealed class PreciseWait : IDisposable
    {
        private readonly IntPtr _timer = CreateWaitableTimerEx(IntPtr.Zero, null, 2 /* high resolution */, 0x1F0003);

        public void Wait(long ticks)
        {
            if (ticks <= 0) return;
            var due = -ticks;
            if (_timer != IntPtr.Zero && SetWaitableTimer(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) WaitForSingleObject(_timer, 1000);
            else Thread.Sleep(TimeSpan.FromTicks(ticks));
        }

        public void Dispose() { if (_timer != IntPtr.Zero) CloseHandle(_timer); }

        [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWaitableTimerEx(IntPtr security, string? name, uint flags, uint access);
        [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr done, IntPtr state, bool resume);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    }
}

/// The little of Direct3D 11 that recording needs, called through its tables of functions (the numbers are places in d3d11.h's interfaces).
internal sealed unsafe class GraphicsDevice : IDisposable
{
    private IntPtr _device, _context;

    /// For Windows' own capture.
    public IDirect3DDevice Device { get; }

    /// A picture on the graphics card, also as what Windows' video functions take.
    public sealed class Texture(IntPtr pointer, IDirect3DSurface? surface) : IDisposable
    {
        public IntPtr Pointer { get; private set; } = pointer;
        public IDirect3DSurface Surface => surface!;
        public void Dispose()
        {
            if (Pointer == IntPtr.Zero) return;
            surface?.Dispose();
            Marshal.Release(Pointer);
            Pointer = IntPtr.Zero;
        }
    }

    public GraphicsDevice()
    {
        // The graphics card, with video if it has that; without one, Windows draws itself.
        var hr = -1;
        foreach (var (driver, flags) in new[] { (1, 0x820u), (1, 0x20u), (5, 0x20u) })
            if ((hr = D3D11CreateDevice(IntPtr.Zero, driver, IntPtr.Zero, flags, IntPtr.Zero, 0, 7, out _device, out _, out _context)) >= 0) break;
        Marshal.ThrowExceptionForHR(hr);
        // The capture, the encoder and Grim all use it, each on a thread of its own.
        var threads = Ask(_device, new("9B7E4E00-342C-4106-A19F-4F2704F689F0"));
        ((delegate* unmanaged<IntPtr, int, int>)Function(threads, 5))(threads, 1);
        Marshal.Release(threads);
        var dxgi = Ask(_device, new("54ec77fa-1377-44e6-8c32-88fd5f44c84c"));
        hr = CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var device);
        Marshal.Release(dxgi);
        Marshal.ThrowExceptionForHR(hr);
        Device = MarshalInterface<IDirect3DDevice>.FromAbi(device);
        Marshal.Release(device);
    }

    public static GraphicsCaptureItem ItemFor(IntPtr monitor)
    {
        const string name = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(name, name.Length, out var text));
        try
        {
            Guid interop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), wanted = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(text, ref interop, out var factory));
            IntPtr item;
            var hr = ((delegate* unmanaged<IntPtr, IntPtr, Guid*, IntPtr*, int>)Function(factory, 4))(factory, monitor, &wanted, &item);
            Marshal.Release(factory);
            Marshal.ThrowExceptionForHR(hr);
            try { return GraphicsCaptureItem.FromAbi(item); }
            finally { Marshal.Release(item); }
        }
        finally { WindowsDeleteString(text); }
    }

    public Texture NewTexture(int width, int height)
    {
        var texture = Create(width, height, usage: 0, bind: 0x28 /* shader resource, render target */, cpu: 0);
        var dxgi = Ask(texture, new("cafcb56c-6ac3-4889-bf47-9e23bbd260ec"));
        var hr = CreateDirect3D11SurfaceFromDXGISurface(dxgi, out var surface);
        Marshal.Release(dxgi);
        Marshal.ThrowExceptionForHR(hr);
        try { return new(texture, MarshalInterface<IDirect3DSurface>.FromAbi(surface)); }
        finally { Marshal.Release(surface); }
    }

    private IntPtr Create(int width, int height, uint usage, uint bind, uint cpu)
    {
        var about = new TextureAbout { Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = 87 /* B8G8R8A8 */, Samples = 1, Usage = usage, Bind = bind, Cpu = cpu };
        IntPtr texture;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged<IntPtr, TextureAbout*, IntPtr, IntPtr*, int>)Function(_device, 5))(_device, &about, IntPtr.Zero, &texture));
        return texture;
    }

    public void Copy(Texture from, Texture to) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)Function(_context, 47))(_context, to.Pointer, from.Pointer);

    /// A part of a captured picture, to the corner of the texture.
    public void CopyPart(IDirect3DSurface from, Area part, Texture to)
    {
        var picture = TextureOf(from);
        CopyPart(picture, part, to.Pointer);
        Marshal.Release(picture);
    }

    private void CopyPart(IntPtr from, Area part, IntPtr to)
    {
        var box = stackalloc uint[6] { (uint)part.X, (uint)part.Y, 0, (uint)(part.X + part.Width), (uint)(part.Y + part.Height), 1 };
        ((delegate* unmanaged<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, uint*, void>)Function(_context, 46))(_context, to, 0, 0, 0, 0, from, 0, box);
    }

    /// The pixels of a captured picture, back from the graphics card.
    public byte[] Read(IDirect3DSurface surface, int width, int height)
    {
        IntPtr picture = TextureOf(surface), copy = Create(width, height, usage: 3 /* staging */, bind: 0, cpu: 0x20000 /* read */);
        try
        {
            CopyPart(picture, new(0, 0, width, height), copy);
            Mapped at;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<IntPtr, IntPtr, uint, uint, uint, Mapped*, int>)Function(_context, 14))(_context, copy, 0, 1, 0, &at));
            var pixels = new byte[width * height * 4];
            for (var y = 0; y < height; y++) Marshal.Copy(at.Data + (nint)(y * (long)at.RowPitch), pixels, y * width * 4, width * 4);
            ((delegate* unmanaged<IntPtr, IntPtr, uint, void>)Function(_context, 15))(_context, copy, 0);
            return pixels;
        }
        finally { Marshal.Release(copy); Marshal.Release(picture); }
    }

    private static IntPtr TextureOf(IDirect3DSurface surface)
    {
        var pointer = MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        var access = Ask(pointer, new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"));
        Guid wanted = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        IntPtr texture;
        var hr = ((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)Function(access, 3))(access, &wanted, &texture);
        Marshal.Release(access);
        Marshal.Release(pointer);
        Marshal.ThrowExceptionForHR(hr);
        return texture;
    }

    private static void* Function(IntPtr of, int place) => (*(void***)of)[place];

    private static IntPtr Ask(IntPtr pointer, Guid wanted)
    {
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(pointer, in wanted, out var found));
        return found;
    }

    public void Dispose()
    {
        if (_context != IntPtr.Zero) Marshal.Release(_context);
        if (_device != IntPtr.Zero) Marshal.Release(_device);
        _context = _device = IntPtr.Zero;
        Device?.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] private struct TextureAbout { public uint Width, Height, MipLevels, ArraySize, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }
    [StructLayout(LayoutKind.Sequential)] private struct Mapped { public IntPtr Data; public uint RowPitch, DepthPitch; }

    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, IntPtr levels, uint levelCount, uint sdk, out IntPtr device, out uint level, out IntPtr context);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11SurfaceFromDXGISurface(IntPtr dxgi, out IntPtr surface);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string text, int length, out IntPtr made);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr text);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr name, ref Guid wanted, out IntPtr factory);
}
