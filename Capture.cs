using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace Drop;

/// Screenshots and screen recordings (the Capture page). Pictures go to Windows' own Screenshots folder and videos to Videos\Screen Recordings,
/// so the Files page lists them. The recording itself is ScreenRecorder.cs, choosing an area ScreenSelect.cs, the bar on the screen RecordBar.cs.
public sealed class Capture : IDisposable
{
    public sealed class Hotkey
    {
        public uint Modifiers { get; set; }
        public uint Key { get; set; }
        public string? Label { get; set; }
    }

    public sealed class Config
    {
        public Hotkey Shot { get; set; } = new() { Modifiers = 0x3, Key = 0x53, Label = "Ctrl + Alt + S" };
        public Hotkey Full { get; set; } = new();
        public Hotkey Rec { get; set; } = new() { Modifiers = 0x3, Key = 0x52, Label = "Ctrl + Alt + R" };
        public bool Copy { get; set; } = true;            // a screenshot also goes to the clipboard
        public bool Sound { get; set; } = true;
        public bool Microphone { get; set; }
        public bool Cursor { get; set; } = true;
        public bool Countdown { get; set; } = true;
        public bool Bar { get; set; } = true;
        public bool Small { get; set; }
        public int Fps { get; set; } = 60;
    }

    /// What a recording is doing.
    public enum Phase { Off, Choosing, Countdown, Starting, On, Saving }

    /// A picture or video on the page. The id changes with the file, so the page never shows an old thumbnail.
    public sealed record Item(string Id, string Path, bool Video, DateTime Date, long Size);

    private const uint WmHotkey = 0x0312, ModNoRepeat = 0x4000;
    private const int FirstHotkey = 0x4710, SubclassId = 6;
    private const long LeastSpace = 1L << 30;

    private readonly IntPtr _hwnd;
    private readonly string _file;
    private readonly SubclassProc _proc;
    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _tick;
    private readonly RecordBar _bar = new();
    private readonly HashSet<string> _registered = [];
    private readonly Dictionary<string, string> _errors = [];
    private Config _config;
    private ScreenRecorder? _recorder;
    private CancellationTokenSource? _countdown;
    private bool _shooting;

    public Capture(DispatcherQueue ui, IntPtr hwnd)
    {
        _ui = ui;
        _hwnd = hwnd;
        _file = AppPaths.File("capture.json");
        try { _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(_file)) ?? new(); }
        catch { _config = new(); }
        _proc = WndProc;
        SetWindowSubclass(_hwnd, _proc, SubclassId, IntPtr.Zero);
        foreach (var name in Names) if (!Register(name)) _errors[name] = Taken(Key(name).Label);
        _bar.Pressed += () => _ = StopAsync();
        _tick = ui.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(250);
        _tick.Tick += (_, _) => Tick();
    }

    public event Action? Changed;
    /// Title, text and the file it is about.
    public event Action<string, string, string?>? Notice;
    /// Hides Grim's window while something is captured from its own page, and shows it again.
    public Func<bool, Task>? HideWindow { get; set; }
    /// The game being played, for the file's name.
    public Func<string?>? Game { get; set; }

    public Config Settings => _config;
    public Phase Now { get; private set; }
    public bool Recording => Now is Phase.On or Phase.Starting or Phase.Saving;
    public TimeSpan Elapsed => _recorder?.Elapsed ?? TimeSpan.Zero;
    public string? Status { get; private set; }

    private void Set(Phase now, string? status = null) { Now = now; Status = status; Changed?.Invoke(); }

    /// A game has the whole screen: choosing an area would push it aside, so the whole screen is taken without asking.
    private static bool InGame => GameGuard.GameRunning && GameGuard.ForegroundFullScreen();

    // MARK: Screenshots

    public async Task ShootAsync(bool whole = false, bool fromPage = false)
    {
        if (_shooting || Now is Phase.Choosing) return;
        if (ScreenCapture.IsLocked()) return;
        _shooting = true;
        try
        {
            byte[] pixels;
            int width, height;
            var game = InGame;
            var name = Game?.Invoke();
            if (fromPage && HideWindow is { } hide) await hide(true);
            try
            {
                if (whole || game)
                {
                    var (monitor, area) = Monitors.UnderMouse();
                    (pixels, width, height) = game ? await SnapAsync(monitor, area) : (ScreenCapture.Grab(area.X, area.Y, area.Width, area.Height), area.Width, area.Height);
                }
                else
                {
                    if (await ScreenSelect.PickAsync(ScreenSelect.For.Picture) is not { } chosen) return;
                    (pixels, width, height) = (chosen.Pixels, chosen.Width, chosen.Height);
                }
            }
            finally { if (fromPage && HideWindow is { } show) await show(false); }

            var png = await Task.Run(() => TextGrab.EncodePngAsync(pixels, width, height));
            var path = await Task.Run(() =>
            {
                var file = NewFile(AppPaths.Screenshots, "Screenshot", ".png", name);
                File.WriteAllBytes(file, png);
                return file;
            });
            var copied = _config.Copy && await CopyAsync(png);
            Log.Info("capture", $"Screenshot, {width} x {height}");
            Set(Now, null);
            if (game) _ = Task.Run(() => Beep(880, 60));
            Notice?.Invoke(copied ? "Screenshot saved and copied" : "Screenshot saved", Path.GetFileName(path), path);
        }
        catch (Exception ex)
        {
            Log.Error("capture", "Screenshot failed", ex);
            Set(Now, $"The screenshot didn't work: {ex.Message}");
            Notice?.Invoke("The screenshot didn't work", ex.Message, null);
        }
        finally { _shooting = false; }
    }

    private static async Task<(byte[], int, int)> SnapAsync(IntPtr monitor, Area area)
    {
        if (ScreenRecorder.Supported)
            try { return await ScreenRecorder.SnapAsync(monitor); }
            catch (Exception ex) { Log.Quiet(ex); }
        return (ScreenCapture.Grab(area.X, area.Y, area.Width, area.Height), area.Width, area.Height);
    }

    private static async Task<bool> CopyAsync(byte[] png)
    {
        try
        {
            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer());
            stream.Seek(0);
            var package = new DataPackage();
            package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            Clipboard.SetContent(package);
            Clipboard.Flush();
            return true;
        }
        catch (Exception ex) { Log.Quiet(ex); return false; }       // another program holds the clipboard
    }

    /// "Screenshot 2026-12-31 09.05.40.png", or "Hollow Knight Screenshot 2026-12-31 09.05.40.png", which the Files page sorts by game.
    internal static string NewFile(string folder, string what, string extension, string? game)
    {
        Directory.CreateDirectory(folder);
        var clean = string.Concat((game ?? "").Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim(' ', '.');
        if (clean.Length > 60) clean = clean[..60].TrimEnd();
        var name = $"{(clean == "" ? "" : clean + " ")}{what} {DateTime.Now:yyyy-MM-dd HH.mm.ss}";
        for (var n = 1; ; n++)
        {
            var path = Path.Combine(folder, name + (n > 1 ? $" ({n})" : "") + extension);
            if (!File.Exists(path) && !File.Exists(path + ".part")) return path;
        }
    }

    // MARK: Recording

    /// Starts a recording, or stops the one that runs: the same shortcut does both.
    public async Task RecordAsync(bool whole = false, bool fromPage = false)
    {
        if (Now is Phase.On or Phase.Countdown) { await StopAsync(); return; }
        if (Now != Phase.Off || _shooting || ScreenCapture.IsLocked()) return;
        if (!ScreenRecorder.Supported) { Set(Phase.Off, "This Windows can't record the screen. It needs Windows 10 version 1903 or newer."); return; }

        var game = InGame;
        var name = Game?.Invoke();
        var hidden = false;
        string? problem = null, path = null;
        Set(Phase.Choosing);
        try
        {
            if (fromPage && HideWindow is { } hide) { hidden = true; await hide(true); }
            Area area;
            if (whole || game) area = Monitors.UnderMouse().Area;
            else if (await ScreenSelect.PickAsync(ScreenSelect.For.Recording) is { } chosen) area = chosen.Area;
            else return;
            var (monitor, screen) = Monitors.Of(area);
            area = area.Inside(screen) == screen ? screen : area.Inside(screen).ForVideo(screen);

            // Nothing of Grim's lies over a game. There, and without the bar, a sound says that it starts and ends.
            var bar = _config.Bar && !game && !GameGuard.Active;
            if (bar) _bar.Show(monitor, screen, area);
            if (_config.Countdown && !game && !await CountDownAsync()) return;

            Set(Phase.Starting);
            _bar.Say("Starting…", "Stop");
            if (!bar) await Task.Run(() => Beep(880, 90));
            path = NewFile(AppPaths.Recordings, "Recording", ".mp4", name);
            _recorder = await ScreenRecorder.StartAsync(path, new(monitor, screen, area)
            {
                Fps = _config.Fps == 30 ? 30 : 60, Small = _config.Small, Sound = _config.Sound, Microphone = _config.Microphone, Cursor = _config.Cursor,
            });
            Log.Info("capture", $"Recording {area.Width} x {area.Height}, {_config.Fps} a second{(_config.Sound ? ", sound" : "")}{(_config.Microphone ? ", microphone" : "")}");
            Set(Phase.On);
            Tick();
            _tick.Start();
            await _recorder.Finished;
            if (!bar) _ = Task.Run(() => Beep(440, 120));
        }
        catch (Exception ex)
        {
            Log.Error("capture", "Recording failed", ex);
            problem = ex.Message;
            path = null;
        }
        finally
        {
            var (sound, dropped) = (_recorder?.SoundProblem, _recorder?.Dropped ?? 0);
            _tick.Stop();
            _bar.Hide();
            _recorder = null;
            if (hidden && HideWindow is { } show) await show(false);
            Set(Phase.Off, problem is null ? sound : $"The recording didn't work: {problem}");
            if (problem is not null) Notice?.Invoke("The recording didn't work", problem, null);
            else if (path is not null && File.Exists(path))
            {
                Log.Info("capture", $"Recording saved, {new FileInfo(path).Length >> 20} MB{(dropped > 0 ? $", {dropped} pictures left out" : "")}");
                Notice?.Invoke("Recording saved", Path.GetFileName(path) + (_full ? ". It stopped because the drive is almost full." : sound is null ? "" : $". {sound}"), path);
            }
            _full = false;
        }
    }

    private bool _full;

    /// 3, 2, 1. False when it was cancelled.
    private async Task<bool> CountDownAsync()
    {
        using var stop = _countdown = new CancellationTokenSource();
        Set(Phase.Countdown);
        try
        {
            for (var left = 3; left > 0; left--)
            {
                _bar.Say($"Starts in {left}", "Cancel");
                await Task.Delay(1000, stop.Token);
            }
            return true;
        }
        catch (OperationCanceledException) { return false; }
        finally { _countdown = null; }
    }

    /// Ends the countdown or the recording, and waits until the file is complete.
    public async Task StopAsync()
    {
        _countdown?.Cancel();
        if (Now != Phase.On || _recorder is not { } recorder) return;
        _tick.Stop();
        _bar.Say("Saving…", "");
        Set(Phase.Saving);
        try { await recorder.StopAsync(); } catch (Exception ex) { Log.Quiet(ex); }      // RecordAsync tells what went wrong
    }

    private void Tick()
    {
        if (Now != Phase.On || _recorder is not { } recorder) return;
        var t = recorder.Elapsed;
        _bar.Say(t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : $"{(int)t.TotalMinutes}:{t:ss}", "Stop");
        try
        {
            if (new DriveInfo(Path.GetPathRoot(recorder.FilePath)!).AvailableFreeSpace >= LeastSpace) return;
            _full = true;
            _ = StopAsync();
        }
        catch (Exception ex) { Log.Quiet(ex); }                       // a network folder has no drive to ask
    }

    // MARK: The newest ones

    private volatile Item[] _items = [];

    /// The newest screenshots and recordings in the two folders, also those Windows itself saved there.
    public Task<Item[]> LatestAsync() => Task.Run(() =>
    {
        IEnumerable<Item> In(string folder, bool video)
        {
            try
            {
                if (!Directory.Exists(folder)) return [];
                return new DirectoryInfo(folder).EnumerateFiles().Where(f => FileKinds.Of(f.Name) == (video ? FileKind.Video : FileKind.Picture))
                    .Select(f => new Item(IdOf(f), f.FullName, video, f.LastWriteTime, f.Length)).ToList();
            }
            catch (Exception ex) { Log.Quiet(ex); return []; }
        }
        return _items = [.. In(AppPaths.Screenshots, false).Concat(In(AppPaths.Recordings, true)).OrderByDescending(i => i.Date).Take(12)];
    });

    private static string IdOf(FileInfo f) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{f.FullName}|{f.LastWriteTimeUtc.Ticks}|{f.Length}")))[..20];

    public string? PathOf(string id) => _items.FirstOrDefault(i => i.Id == id) is { } item && File.Exists(item.Path) ? item.Path : null;

    // MARK: Settings and shortcuts

    public static readonly string[] Names = ["Shot", "Full", "Rec"];

    public Hotkey Key(string name) => name switch { "Shot" => _config.Shot, "Full" => _config.Full, _ => _config.Rec };
    public string? HotkeyError(string name) => _errors.GetValueOrDefault(name);
    private static string Taken(string? label) => $"{label} is already taken (by Grim or another app). Pick another shortcut.";

    public void SetHotkey(string name, uint modifiers, uint key, string? label)
    {
        if (!Names.Contains(name)) return;
        var k = Key(name);
        var old = (k.Modifiers, k.Key, k.Label);
        (k.Modifiers, k.Key, k.Label) = (modifiers, key, key == 0 ? null : label);
        _errors.Remove(name);
        if (Register(name)) Save();
        else
        {
            _errors[name] = Taken(label);
            (k.Modifiers, k.Key, k.Label) = old;
            Register(name);
        }
        Changed?.Invoke();
    }

    /// While the page records a new shortcut, the current ones are released so their keys reach the page.
    public void Pause(string name, bool paused)
    {
        if (!Names.Contains(name)) return;
        if (paused) Release(name); else Register(name);
    }

    public void Set(string key, bool on, int number)
    {
        switch (key)
        {
            case "copy": _config.Copy = on; break;
            case "sound": _config.Sound = on; break;
            case "microphone": _config.Microphone = on; break;
            case "cursor": _config.Cursor = on; break;
            case "countdown": _config.Countdown = on; break;
            case "bar": _config.Bar = on; break;
            case "small": _config.Small = on; break;
            case "fps": _config.Fps = number == 30 ? 30 : 60; break;
            default: return;
        }
        Save();
        Changed?.Invoke();
    }

    private static int HotkeyId(string name) => FirstHotkey + Array.IndexOf(Names, name);

    private void Release(string name) { if (_registered.Remove(name)) UnregisterHotKey(_hwnd, HotkeyId(name)); }

    private bool Register(string name)
    {
        Release(name);
        var k = Key(name);
        if (k.Key == 0) return true;
        if (!RegisterHotKey(_hwnd, HotkeyId(name), k.Modifiers | ModNoRepeat, k.Key)) return false;
        _registered.Add(name);
        return true;
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData)
    {
        var which = msg == WmHotkey ? wParam.ToInt32() - FirstHotkey : -1;
        if (which < 0 || which >= Names.Length) return DefSubclassProc(hwnd, msg, wParam, lParam);
        _ui.TryEnqueue(() => _ = which == 2 ? RecordAsync() : ShootAsync(whole: which == 1));
        return IntPtr.Zero;
    }

    private void Save()
    {
        try { File.WriteAllText(_file, JsonSerializer.Serialize(_config)); } catch (Exception ex) { Log.Quiet(ex); }
    }

    public void Dispose()
    {
        _tick.Stop();
        _bar.Dispose();
        foreach (var name in Names) Release(name);
        RemoveWindowSubclass(_hwnd, _proc, SubclassId);
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData);

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("kernel32.dll")] private static extern bool Beep(uint frequency, uint duration);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id, IntPtr refData);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
