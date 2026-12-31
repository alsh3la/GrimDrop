using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Drop;

/// One text grab: what was read, and the picture it came from.
public sealed class GrabEntry
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public required string Text { get; init; }
    public required string Language { get; init; }
    public required byte[] Png { get; init; }
    public required string Thumbnail { get; init; }      // data: URL
    public DateTime Time { get; } = DateTime.Now;
}

/// Screenshot with OCR: a shortcut freezes the screen, you drag over some text, and Windows' own OCR reads it
/// into the clipboard. Offline; languages are the OCR languages installed in Windows.
public sealed class TextGrab : IDisposable
{
    private const int HotkeyId = 0x4702;
    private const uint WmHotkey = 0x0312, ModNoRepeat = 0x4000;

    private readonly DispatcherQueue _ui;
    private readonly IntPtr _hwnd;
    private readonly string _file;
    private readonly SubclassProc _proc;
    private readonly List<GrabEntry> _history = [];
    private Config _config;
    private bool _registered, _busy;

    public sealed class Config
    {
        public uint Modifiers { get; set; } = 0x1 | 0x2;     // Alt + Ctrl
        public uint Key { get; set; } = 0x54;                // T
        public string? Label { get; set; } = "Ctrl + Alt + T";
    }

    public TextGrab(DispatcherQueue ui, IntPtr hwnd)
    {
        _ui = ui;
        _hwnd = hwnd;
        _file = AppPaths.File("textgrab.json");
        try { _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(_file)) ?? new(); }
        catch { _config = new(); }
        _proc = WndProc;
        SetWindowSubclass(_hwnd, _proc, 4, IntPtr.Zero);
        Register();
    }

    public event Action? Changed;
    /// Raised on the UI thread (title, text).
    public event Action<string, string>? Notice;
    /// Lets the window hide itself while you pick (when the grab starts from Grim's own button).
    public Func<bool, Task>? HideWindow { get; set; }

    public Config Settings => _config;
    public string? HotkeyError { get; private set; }
    public IReadOnlyList<GrabEntry> History => _history;
    public string? Status { get; private set; }

    public static IReadOnlyList<string> Languages =>
        OcrEngine.AvailableRecognizerLanguages.Select(l => l.DisplayName).ToList();

    public static bool HasArabic =>
        OcrEngine.AvailableRecognizerLanguages.Any(l => l.LanguageTag.StartsWith("ar", StringComparison.OrdinalIgnoreCase));

    // MARK: Grab

    /// `fromButton`: started from Grim's page, so Grim hides first and comes back after.
    public async Task GrabAsync(bool fromButton = false)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (fromButton && HideWindow is { } hide) await hide(true);
            var selection = await ScreenSelect.PickAsync();
            if (fromButton && HideWindow is { } show) await show(false);
            if (selection is null) return;

            Status = "Reading text…";
            Changed?.Invoke();
            var (text, language) = await RecognizeAsync(selection.OcrPixels, selection.OcrWidth, selection.OcrHeight);
            var png = await EncodePngAsync(selection.Pixels, selection.Width, selection.Height);
            var thumb = await ThumbnailAsync(selection.Pixels, selection.Width, selection.Height);

            if (text.Length == 0)
            {
                Status = OcrEngine.AvailableRecognizerLanguages.Count == 0
                    ? "Windows has no OCR language installed. Add one below."
                    : "No text found there. Try a larger area.";
                Notice?.Invoke("Text grab", Status);
            }
            else
            {
                SetClipboardText(text);
                var lines = text.Split('\n').Length;
                Status = null;
                Notice?.Invoke("Text copied", lines == 1 ? text : $"{lines} lines · {language}");
            }
            _history.Insert(0, new GrabEntry { Text = text, Language = language, Png = png, Thumbnail = thumb });
            while (_history.Count > 12) _history.RemoveAt(_history.Count - 1);
        }
        catch (Exception ex) { Status = ex.Message; }
        finally
        {
            _busy = false;
            Changed?.Invoke();
        }
    }

    /// Tries every installed OCR language and keeps the reading with the most letters and digits.
    internal static async Task<(string Text, string Language)> RecognizeAsync(byte[] pixels, int width, int height)
    {
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
        var engines = OcrEngine.AvailableRecognizerLanguages
            .Select(l => (Engine: OcrEngine.TryCreateFromLanguage(l), Name: l.DisplayName))
            .Where(e => e.Engine is not null)
            .ToList();
        if (engines.Count == 0 && OcrEngine.TryCreateFromUserProfileLanguages() is { } fallback)
            engines.Add((fallback, fallback.RecognizerLanguage.DisplayName));

        var best = ("", "");
        var bestScore = 0;
        foreach (var (engine, name) in engines)
        {
            var result = await engine!.RecognizeAsync(bitmap);
            var rtl = engine.RecognizerLanguage.LayoutDirection == LanguageLayoutDirection.Rtl;
            var text = string.Join("\n", result.Lines.Select(line =>
                rtl ? string.Join(" ", line.Words.Select(w => w.Text)) : line.Text)).Trim();
            var score = text.Count(char.IsLetterOrDigit);
            if (score > bestScore) { bestScore = score; best = (text, name); }
        }
        return best;
    }

    // MARK: History actions

    public void CopyText(string id)
    {
        if (_history.FirstOrDefault(h => h.Id == id) is { Text.Length: > 0 } entry) SetClipboardText(entry.Text);
    }

    public async Task CopyImageAsync(string id)
    {
        if (_history.FirstOrDefault(h => h.Id == id) is not { } entry) return;
        var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(entry.Png.AsBuffer());
        stream.Seek(0);
        var package = new DataPackage();
        package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
        Clipboard.SetContent(package);
    }

    public string? SaveImage(string id)
    {
        if (_history.FirstOrDefault(h => h.Id == id) is not { } entry) return null;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Grim");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"Text grab {entry.Time:yyyy-MM-dd HH.mm.ss}.png");
        File.WriteAllBytes(path, entry.Png);
        return path;
    }

    public void Delete(string id)
    {
        _history.RemoveAll(h => h.Id == id);
        Changed?.Invoke();
    }

    public void Clear()
    {
        _history.Clear();
        Status = null;
        Changed?.Invoke();
    }

    /// Installs Windows' Arabic OCR (needs administrator; Windows asks).
    public async Task AddArabicAsync()
    {
        Status = "Installing Arabic OCR… (accept the Windows prompt)";
        Changed?.Invoke();
        Status = await AddReaderAsync("ar-SA") ?? (HasArabic ? "Arabic OCR is installed." : "Installed. Restart Grim (or Windows) to use Arabic OCR.");
        Changed?.Invoke();
    }

    /// Adds Windows' reader for a language, such as "ar-SA" (Windows asks). Null when it worked, or what went wrong.
    internal static async Task<string?> AddReaderAsync(string language)
    {
        try
        {
            var code = await Task.Run(() =>
            {
                // Windows' own DISM tool adds the optional feature; no script involved.
                using var p = Process.Start(new ProcessStartInfo("dism.exe",
                    $"/Online /Add-Capability /CapabilityName:Language.OCR~~~{language}~0.0.1.0 /NoRestart /Quiet")
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                });
                if (p is null) return -1;
                p.WaitForExit(TimeSpan.FromMinutes(10));
                return p.HasExited ? p.ExitCode : -1;
            });
            return code is 0 or 3010 ? null : "Windows couldn't add it. Check your internet connection and try again.";      // 3010: installed, restart pending
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return "Cancelled."; }
        catch (Exception ex) { return ex.Message; }
    }

    // MARK: Shortcut

    public bool SetHotkey(uint modifiers, uint key, string label)
    {
        var old = (_config.Modifiers, _config.Key, _config.Label);
        _config.Modifiers = modifiers;
        _config.Key = key;
        _config.Label = label;
        if (!Register())
        {
            (_config.Modifiers, _config.Key, _config.Label) = old;
            Register();
            HotkeyError = $"{label} is already taken (by Grim or another app). Pick another shortcut.";
            Log.Warn("shortcut", HotkeyError);
            Changed?.Invoke();
            return false;
        }
        HotkeyError = null;
        Save();
        Changed?.Invoke();
        return true;
    }

    public void ClearHotkey()
    {
        _config.Key = 0;
        _config.Label = null;
        HotkeyError = null;
        Register();
        Save();
        Changed?.Invoke();
    }

    public void Pause(bool paused)
    {
        if (paused) { UnregisterHotKey(_hwnd, HotkeyId); _registered = false; }
        else Register();
    }

    private bool Register()
    {
        if (_registered) { UnregisterHotKey(_hwnd, HotkeyId); _registered = false; }
        if (_config.Key == 0) return true;
        _registered = RegisterHotKey(_hwnd, HotkeyId, _config.Modifiers | ModNoRepeat, _config.Key);
        return _registered;
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            _ui.TryEnqueue(() => _ = GrabAsync());
            return IntPtr.Zero;
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    // MARK: Helpers

    private static void SetClipboardText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    internal static async Task<byte[]> EncodePngAsync(byte[] pixels, int width, int height)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)stream.Size, InputStreamOptions.None);
        return bytes;
    }

    /// Small JPEG for the history list (at most 360 px wide).
    private static async Task<string> ThumbnailAsync(byte[] pixels, int width, int height)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
        if (width > 360)
        {
            encoder.BitmapTransform.ScaledWidth = 360;
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, height * 360 / width);
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)stream.Size, InputStreamOptions.None);
        return "data:image/jpeg;base64," + Convert.ToBase64String(bytes);
    }

    private void Save()
    {
        try { File.WriteAllText(_file, JsonSerializer.Serialize(_config)); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    public void Dispose()
    {
        if (_registered) UnregisterHotKey(_hwnd, HotkeyId);
        RemoveWindowSubclass(_hwnd, _proc, 4);
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData);

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id, IntPtr refData);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
