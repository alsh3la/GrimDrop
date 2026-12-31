using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;

namespace Drop;

/// The Translate page: text on the screen in Arabic or English, and the QR codes on the screen. Everything happens on this PC: Windows reads the text (ScreenText.cs),
/// Firefox's translator translates it (TranslatePacks.cs, Web\translate), ZXing.Net reads the codes (CodeReader.cs). The answer shows in TranslateWindow.cs.
public sealed class ScreenTranslate : IDisposable
{
    public sealed class Config
    {
        public Capture.Hotkey Text { get; set; } = new() { Modifiers = 0x3, Key = 0x4C, Label = "Ctrl + Alt + L" };
        public Capture.Hotkey Code { get; set; } = new() { Modifiers = 0x3, Key = 0x51, Label = "Ctrl + Alt + Q" };
        public string Into { get; set; } = "other";       // "ar", "en", or whichever it isn't yet
        public bool Original { get; set; } = true;        // the text it was, under the translation
        public bool Copy { get; set; }                    // the translation goes to the clipboard at once
        public string Size { get; set; } = "";            // "", "big", "huge"
        public bool Stay { get; set; }                    // the window stays when another one is clicked
        public bool Whole { get; set; } = true;           // look for a code on the whole screen before asking for an area
        public bool CopyCode { get; set; }
        public bool OpenLinks { get; set; }               // a web link opens without a click
    }

    /// One on the page's list; in memory only.
    public sealed record Entry(string Kind, string Text, string Result, string From, string Into)
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public DateTime Time { get; } = DateTime.Now;
    }

    private const uint WmHotkey = 0x0312, ModNoRepeat = 0x4000;
    private const int FirstHotkey = 0x4720, SubclassId = 7;
    public static readonly string[] Names = ["Text", "Code"];

    private readonly DispatcherQueue _ui;
    private readonly IntPtr _hwnd;
    private readonly string _file;
    private readonly SubclassProc _proc;
    private readonly HashSet<string> _registered = [];
    private readonly Dictionary<string, string> _errors = [];
    private readonly List<Entry> _history = [];
    private readonly Config _config;
    private readonly TranslateWindow _window;
    private CancellationTokenSource? _fetch;
    private bool _busy;

    // What the window shows.
    private List<string> _texts = [], _done = [];
    private List<CodeReader.Code> _codes = [];
    private string _from = "en", _into = "ar";
    private ScreenSelect.Selection? _chosen;
    private bool _again;                                   // "Choose again" is for a code
    private int _turn;

    public ScreenTranslate(DispatcherQueue ui, IntPtr hwnd, string file, string folder)
    {
        (_ui, _hwnd, _file) = (ui, hwnd, file);
        try { _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(_file)) ?? new(); }
        catch { _config = new(); }
        Packs = new(folder);
        _window = new(folder) { Stay = _config.Stay };
        _window.Pressed += (cmd, msg) => _ = OnPressedAsync(cmd, msg);
        _proc = WndProc;
        SetWindowSubclass(_hwnd, _proc, SubclassId, IntPtr.Zero);
        foreach (var name in Names) if (!Register(name)) _errors[name] = Taken(Key(name).Label);
    }

    public event Action? Changed;
    public event Action<string, string>? Notice;
    /// Hides Grim's window while something is chosen from its own page, and shows it again.
    public Func<bool, Task>? HideWindow { get; set; }
    /// The look of Grim's page: its theme and accent.
    public Func<(string Theme, string Accent)>? Look { get; set; }

    public TranslatePacks Packs { get; }
    public Config Settings => _config;
    public IReadOnlyList<Entry> History => _history;
    /// The language being added, and how far the download is.
    public string? Adding { get; private set; }
    public double Progress { get; private set; }
    public string? Status { get; private set; }

    private static string NameOf(string code) => TranslateRules.Find(code)?.Name ?? code;

    /// A game has the whole screen: choosing would push it aside and nothing of Grim's lies over it, so the whole screen is read and the answer waits on the page.
    private static bool InGame => GameGuard.GameRunning && GameGuard.ForegroundFullScreen();

    // MARK: Text

    public async Task TranslateScreenAsync(bool fromPage = false)
    {
        if (_busy || ScreenCapture.IsLocked()) return;
        _busy = true;
        try
        {
            await ClearAsync();
            var game = InGame;
            if (await ChooseAsync(ScreenSelect.For.Translation, game, fromPage) is not { } chosen) return;
            _chosen = chosen;
            if (!game) await ShowAsync(Busy("Reading the text…"));
            var read = await ScreenText.ReadAsync(chosen.OcrPixels, chosen.OcrWidth, chosen.OcrHeight);
            if (read is null)
            {
                // Not words, so perhaps a code.
                var codes = await Task.Run(() => CodeReader.Read(chosen.Pixels, chosen.Width, chosen.Height, whole: game));
                if (codes.Count > 0) await FoundAsync(codes, game);
                else if (game) Notice?.Invoke("Translate", "No text found on the screen.");
                else { _again = false; _window.Update(View("none", "Translate", "No text found there. Try a larger area.", again: true)); }
                return;
            }
            (_texts, _from, _into) = (read.Paragraphs, read.Language, TranslateRules.Into(read.Language, _config.Into));
            await TranslateShownAsync(game);
        }
        catch (Exception ex) { Problem(ex); }
        finally { _busy = false; }
    }

    /// Translates what the window is about and shows it; when a download is missing, the window offers it.
    private async Task TranslateShownAsync(bool game = false)
    {
        var turn = ++_turn;
        var (texts, from, into) = (_texts, _from, _into);
        var missing = Missing(from, into);
        if (missing.Length > 0)
        {
            if (game) Notice?.Invoke("Translate", $"{NameOf(missing[0])} isn't downloaded yet. Get it on Grim's Translate page.");
            else ShowNeed();
            return;
        }
        if (!game) _window.Update(Busy("Translating…"));
        var done = await RunAsync(texts, from, into);
        if (turn != _turn) return;                         // another one was asked for meanwhile
        _done = done;
        var result = string.Join("\n\n", done);
        var copied = _config.Copy && SetClipboard(result);
        Remember(new("text", string.Join("\n\n", texts), result, from, into));
        if (game) Notice?.Invoke("Translated", $"{result.ReplaceLineEndings(" ")}");
        else _window.Update(TextView(copied));
    }

    private string[] Missing(string from, string into) => [.. TranslateRules.Packs(from, into).Where(l => !Packs.Ready(l))];

    private async Task<List<string>> RunAsync(IReadOnlyList<string> texts, string from, string into)
    {
        if (from == into) return [.. texts];
        var steps = TranslateRules.Steps(from, into).Select(s => (s, Packs.Address(s) ?? throw new IOException("A language isn't downloaded."))).ToList();
        return [.. await _window.TranslateAsync(steps, texts)];
    }

    /// Typed or pasted on the page. Gives back the languages, and what is missing instead of a text.
    public async Task<(string From, string Into, string? Result, string? Missing)> TranslateTextAsync(string text, string into)
    {
        text = text.ReplaceLineEndings("\n").Trim();
        if (text.Length > 10_000) text = text[..10_000];
        var from = TranslateRules.Detect(text);
        into = TranslateRules.Into(from, into);
        if (Missing(from, into) is [var first, ..]) return (from, into, null, first);
        // Line by line, so a list stays a list.
        var lines = text.Split('\n');
        var full = lines.Select((l, i) => (l, i)).Where(l => l.l.Trim() != "").ToList();
        var done = await RunAsync([.. full.Select(l => l.l)], from, into);
        for (var i = 0; i < full.Count; i++) lines[full[i].i] = done[i];
        return (from, into, string.Join('\n', lines), null);
    }

    // MARK: Codes

    public async Task ReadCodeAsync(bool fromPage = false)
    {
        if (_busy || ScreenCapture.IsLocked()) return;
        _busy = true;
        var hidden = false;
        try
        {
            await ClearAsync();
            var game = InGame;
            if (fromPage && HideWindow is { } hide) { hidden = true; await hide(true); }
            List<CodeReader.Code> codes = [];
            if (_config.Whole || game)
            {
                var chosen = await WholeAsync(game);
                codes = await Task.Run(() => CodeReader.Read(chosen.Pixels, chosen.Width, chosen.Height, whole: true));
                _chosen = chosen;
                if (codes.Count == 0 && game) { Notice?.Invoke("QR code", "No code found on the screen."); return; }
            }
            if (codes.Count == 0)
            {
                if (await ScreenSelect.PickAsync(ScreenSelect.For.Code) is not { } chosen) return;
                _chosen = chosen;
                codes = await Task.Run(() => CodeReader.Read(chosen.Pixels, chosen.Width, chosen.Height, whole: false));
            }
            if (hidden) { hidden = false; await HideWindow!(false); }
            if (codes.Count > 0) { await FoundAsync(codes, game); return; }
            _again = true;
            await ShowAsync(View("none", "QR code", "No code found there. Drag over the whole code, with a little space around it.", again: true));
        }
        catch (Exception ex) { Problem(ex); }
        finally
        {
            if (hidden && HideWindow is { } show) await show(false);
            _busy = false;
        }
    }

    private async Task FoundAsync(List<CodeReader.Code> codes, bool game)
    {
        ++_turn;
        _codes = codes;
        foreach (var c in codes.Take(6).Reverse()) Remember(new("code", c.Text, c.Title, "", ""));
        var copied = _config.CopyCode && SetClipboard(codes[0].Copy);
        if (game) { Notice?.Invoke(codes[0].Title, "It's on Grim's Translate page."); return; }
        var opened = _config.OpenLinks && codes is [{ Kind: "link", Link: { } link }] && codes[0].Fields.All(f => f.Name != "Careful") && Open(link);
        var view = View("codes", opened ? "Opened in your browser" : copied ? "Copied" : codes.Count == 1 ? "Code" : $"{codes.Count} codes", "", codes: codes);
        await ShowAsync(view);
    }

    // MARK: Choosing on the screen

    /// The last answer goes first, so it isn't in the picture of the screen.
    private async Task ClearAsync()
    {
        if (!_window.Visible) return;
        _window.Hide();
        await Task.Delay(150);
    }

    private async Task<ScreenSelect.Selection?> ChooseAsync(ScreenSelect.For what, bool game, bool fromPage)
    {
        if (game) return await WholeAsync(true);
        if (!fromPage || HideWindow is not { } hide) return await ScreenSelect.PickAsync(what);
        await hide(true);
        try { return await ScreenSelect.PickAsync(what); }
        finally { await hide(false); }
    }

    private static async Task<ScreenSelect.Selection> WholeAsync(bool game)
    {
        var (monitor, area) = Monitors.UnderMouse();
        var (pixels, w, h) = (Array.Empty<byte>(), area.Width, area.Height);
        if (game && ScreenRecorder.Supported) try { (pixels, w, h) = await ScreenRecorder.SnapAsync(monitor); } catch (Exception ex) { Log.Quiet(ex); pixels = []; }
        if (pixels.Length == 0) (pixels, w, h) = (ScreenCapture.Grab(area.X, area.Y, area.Width, area.Height), area.Width, area.Height);
        return new(pixels, w, h, pixels, w, h) { Area = area };
    }

    // MARK: The window

    private Task ShowAsync(object view) => _window.ShowAsync(_chosen!.Area, view);

    private object View(string kind, string title, string note, bool again = false, double? progress = null, int megabytes = 0, List<CodeReader.Code>? codes = null)
    {
        var (theme, accent) = Look?.Invoke() ?? ("", "violet");
        return new
        {
            type = "view", kind, title, note, again, progress, megabytes, theme, accent, size = _config.Size, stay = _config.Stay, from = _from, into = _into, original = _config.Original && _from != _into, texts = _texts, done = _done,
            languages = TranslateRules.Languages.Select(l => new { code = l.Code, name = l.Name }),
            codes = codes?.Select(c => new { kind = c.Kind, title = c.Title, text = c.Text, link = c.Link, fields = c.Fields.Select(f => new { name = f.Name, value = f.Value }) }),
        };
    }

    private object Busy(string note) => View("busy", "Translate", note);
    private object TextView(bool copied) => View("text", _from == _into ? $"Already in {NameOf(_from)}" : copied ? "Translated and copied" : $"{NameOf(_from)} to {NameOf(_into)}", "");

    private void ShowNeed()
    {
        var missing = Missing(_from, _into);
        var names = string.Join(" and ", missing.Select(NameOf));
        var loading = Adding is not null && missing.Any(m => Adding.Contains(NameOf(m)));
        _window.Update(View("need", loading ? $"Getting {names}" : $"Get {names}", loading ? "It's translated as soon as the download is done." : $"To translate {(missing.Length > 1 ? "these languages" : $"{names}")}, Grim downloads them once. After that it works without internet, and your text never leaves this PC.",
            progress: loading ? Progress : null, megabytes: missing.Sum(TranslatePacks.Megabytes)));
    }

    private async Task OnPressedAsync(string cmd, JsonNode? msg)
    {
        try
        {
            var code = _codes.ElementAtOrDefault(msg?["i"]?.GetValue<int>() ?? 0);
            var chosenLanguage = msg?[cmd] is JsonValue named ? named.GetValue<string>() : null;
            switch (cmd)
            {
                case "into" when chosenLanguage is "ar" or "en": _into = chosenLanguage; await TranslateShownAsync(); break;
                case "from" when TranslateRules.Find(chosenLanguage) is { } language:
                    _from = language.Code;
                    if (_from == _into) _into = TranslateRules.Into(_from, "other");
                    // Read again with this language's own reader.
                    if (_chosen is { } chosen && await ScreenText.ReadAsync(chosen.OcrPixels, chosen.OcrWidth, chosen.OcrHeight, language.Code) is { } read) _texts = read.Paragraphs;
                    await TranslateShownAsync();
                    break;
                case "fetch": await AddAsync(Missing(_from, _into)); if (Missing(_from, _into).Length == 0) await TranslateShownAsync(); break;
                case "again": _window.Hide(); if (_again) { if (await ScreenSelect.PickAsync(ScreenSelect.For.Code) is { } spot) await ReadAgainAsync(spot); } else await TranslateScreenAsync(); break;
                case "copy": SetClipboard(string.Join("\n\n", _done)); break;
                case "copyWas": SetClipboard(string.Join("\n\n", _texts)); break;
                case "copyCode": if (code is not null) SetClipboard(code.Copy); break;
                case "open": if (code?.Link is { } link && Open(link)) _window.Hide(); break;
                case "google": OpenGoogle(string.Join("\n\n", _texts), _from, _into); break;
                case "stay": Set("stay", !_config.Stay, ""); _window.Update(new { type = "stay", on = _config.Stay }); break;
            }
        }
        catch (Exception ex) { Problem(ex); }
    }

    private async Task ReadAgainAsync(ScreenSelect.Selection spot)
    {
        _chosen = spot;
        var codes = await Task.Run(() => CodeReader.Read(spot.Pixels, spot.Width, spot.Height, whole: false));
        if (codes.Count > 0) await FoundAsync(codes, false);
        else await ShowAsync(View("none", "QR code", "No code found there. Drag over the whole code, with a little space around it.", again: true));
    }

    private void Problem(Exception ex)
    {
        Log.Error("translate", "It didn't work", ex);
        if (_window.Visible) _window.Update(View("none", "It didn't work", ex.Message, again: false));
        else Notice?.Invoke("Translate didn't work", ex.Message);
    }

    /// Only when someone presses the button: the text goes to Google in the browser.
    public static void OpenGoogle(string text, string from, string into)
    {
        if (text.Length > 1500) text = text[..1500];             // an address can't be longer
        Open($"https://translate.google.com/?sl={(from == "" ? "auto" : from == "zh" ? "zh-CN" : from)}&tl={into}&op=translate&text={Uri.EscapeDataString(text)}");
    }

    /// Web and mail addresses only.
    public static bool Open(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http" or "mailto")) return false;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); return true; }
        catch (Exception ex) { Log.Quiet(ex); return false; }
    }

    public static bool SetClipboard(string text)
    {
        if (text == "") return false;
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush();
            return true;
        }
        catch (Exception ex) { Log.Quiet(ex); return false; }       // another program holds the clipboard
    }

    // MARK: Languages

    /// Fetches the translations, and adds Windows' reader for the ones it can't read yet (Windows asks for permission).
    public async Task AddAsync(string[] languages)
    {
        while (Adding is not null) await Task.Delay(300);          // one download after the other
        languages = [.. languages.Where(l => TranslateRules.Find(l) is not null && !Packs.Ready(l))];
        if (languages.Length == 0) return;
        Adding = string.Join(" and ", languages.Select(NameOf));
        (Progress, Status) = (0, null);
        using var stop = _fetch = new CancellationTokenSource();
        Changed?.Invoke();
        if (_window.Visible) ShowNeed();
        try
        {
            var last = 0L;
            await Task.Run(() => Packs.FetchAsync(languages, v =>
            {
                if (v < 1 && Environment.TickCount64 - last < 200) return;
                last = Environment.TickCount64;
                _ui.TryEnqueue(() => { Progress = v; Changed?.Invoke(); _window.Update(new { type = "progress", value = v }); });
            }, stop.Token));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Error("translate", "A language didn't come", ex);
            Status = ex is HttpRequestException ? "The download didn't work. Check your internet connection and try again; it goes on where it stopped." : ex.Message;
            if (_window.Visible) _window.Update(View("none", "The download didn't work", Status));
        }
        finally
        {
            _fetch = null;
            Adding = null;
            Changed?.Invoke();
        }
    }

    public void CancelAdding() => _fetch?.Cancel();

    public async Task AddReaderAsync(string code)
    {
        if (TranslateRules.Find(code) is not { } language) return;
        Status = $"Adding {language.Name} to Windows… (accept the Windows prompt)";
        Changed?.Invoke();
        var problem = await TextGrab.AddReaderAsync(language.Ocr);
        Status = problem ?? (ScreenText.Known.Contains(code) ? $"Grim can read {language.Name} on the screen now." : $"{language.Name} is added. Restart Grim to use it.");
        Changed?.Invoke();
    }

    public void RemoveLanguage(string code)
    {
        if (TranslateRules.Find(code) is null || Adding is not null) return;
        try { Packs.Remove(code); } catch (Exception ex) { Log.Quiet(ex); Status = "It's in use. Try again in a few minutes."; }
        Changed?.Invoke();
    }

    // MARK: The list

    private void Remember(Entry entry)
    {
        _history.RemoveAll(e => e.Kind == entry.Kind && e.Text == entry.Text && e.Into == entry.Into);
        _history.Insert(0, entry);
        if (_history.Count > 20) _history.RemoveAt(20);
        Changed?.Invoke();
    }

    public void Forget(string? id) { _history.RemoveAll(e => id is null || e.Id == id); Changed?.Invoke(); }

    // MARK: Settings and shortcuts

    public Capture.Hotkey Key(string name) => name == "Text" ? _config.Text : _config.Code;
    public string? HotkeyError(string name) => _errors.GetValueOrDefault(name);
    private static string Taken(string? label) => $"{label} is already taken (by Grim or another app). Pick another shortcut.";

    public void Set(string key, bool on, string text)
    {
        switch (key)
        {
            case "into" when text is "other" or "ar" or "en": _config.Into = text; break;
            case "size" when text is "" or "big" or "huge": _config.Size = text; break;
            case "original": _config.Original = on; break;
            case "copy": _config.Copy = on; break;
            case "stay": _config.Stay = _window.Stay = on; break;
            case "whole": _config.Whole = on; break;
            case "copyCode": _config.CopyCode = on; break;
            case "openLinks": _config.OpenLinks = on; break;
            default: return;
        }
        Save();
        Changed?.Invoke();
    }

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
        _ui.TryEnqueue(() => _ = which == 0 ? TranslateScreenAsync() : ReadCodeAsync());
        return IntPtr.Zero;
    }

    private void Save()
    {
        try { File.WriteAllText(_file, JsonSerializer.Serialize(_config)); } catch (Exception ex) { Log.Quiet(ex); }
    }

    public void Dispose()
    {
        _fetch?.Cancel();
        foreach (var name in Names) Release(name);
        RemoveWindowSubclass(_hwnd, _proc, SubclassId);
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData);

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id, IntPtr refData);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
