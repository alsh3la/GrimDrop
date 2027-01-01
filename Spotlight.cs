using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using WinRT.Interop;

namespace Drop;

/// Spotlight for Windows: a shortcut (Alt + Space by default) opens a search box over everything; type to find apps,
/// files, Grim's own actions, PC actions (lock, sleep, settings pages), maths, web addresses and folders, and press Enter.
public sealed class Spotlight : IDisposable
{
    private const int HotkeyId = 0x4703;
    private const uint WmHotkey = 0x0312, ModNoRepeat = 0x4000;
    private const double WidthDip = 720;

    private readonly MainWindow _main;
    private readonly DispatcherQueue _ui;
    private readonly IntPtr _mainHwnd;
    private readonly SubclassProc _proc;
    private readonly SpotlightSearch _search = new();
    private readonly string _file = AppPaths.File("spotlight.json");
    private readonly Config _config;
    private readonly Dictionary<string, SpotItem> _shown = new();
    private readonly List<Command> _commands;
    private Window? _window;
    private WebView2? _web;
    private bool _ready, _visible, _registered;
    private string? _panel;                              // the add-on that has the window instead of the search
    private int _seq;
    private CancellationTokenSource? _filesCancel;
    private DateTime _hiddenAt;

    public sealed class Config
    {
        public uint Modifiers { get; set; } = 0x1;          // Alt
        public uint Key { get; set; } = 0x20;               // Space
        public string? Label { get; set; } = "Alt + Space";
        public bool Files { get; set; } = true;             // search files with the Windows index
        public Dictionary<string, Usage> Usage { get; set; } = new();
        public List<Pin> Pins { get; set; } = new();           // in the order they were pinned
    }

    /// A pinned result: shown first when the box is empty, and ranked first when it matches.
    public sealed class Pin
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string? Path { get; set; }
    }

    public sealed class Usage
    {
        public int Count { get; set; }
        public DateTime Last { get; set; }
    }

    private sealed record Command(string Key, string Title, string Sub, string Keywords, string Glyph, Action Run, string? Confirm = null);

    public Spotlight(MainWindow main, DispatcherQueue ui)
    {
        _main = main;
        _ui = ui;
        _mainHwnd = WindowNative.GetWindowHandle(main);
        try { _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(_file)) ?? new(); }
        catch { _config = new(); }
        _commands = BuildCommands();
        _proc = WndProc;
        SetWindowSubclass(_mainHwnd, _proc, 5, IntPtr.Zero);
        if (!Register())
        {
            HotkeyError = $"{_config.Label} is taken by another app (PowerToys Run or Copilot use it). Pick another shortcut.";
            Log.Warn("spotlight", HotkeyError);
        }
        _ = _search.RefreshAppsAsync(force: true);
    }

    public event Action? Changed;
    public string? Hotkey => _config.Key == 0 ? null : _config.Label;
    public string? HotkeyError { get; private set; }
    public bool SearchFiles
    {
        get => _config.Files;
        set { _config.Files = value; Save(); Changed?.Invoke(); }
    }
    public SpotlightSearch Search => _search;
    public bool FileSearchAvailable => _search.FileSearchAvailable;

    // MARK: Shortcut

    public bool SetHotkey(uint modifiers, uint key, string label)
    {
        var old = (_config.Modifiers, _config.Key, _config.Label);
        (_config.Modifiers, _config.Key, _config.Label) = (modifiers, key, label);
        if (!Register())
        {
            (_config.Modifiers, _config.Key, _config.Label) = old;
            Register();
            HotkeyError = $"{label} is already taken (by Grim or another app). Pick another shortcut.";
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
        if (paused) { UnregisterHotKey(_mainHwnd, HotkeyId); _registered = false; }
        else Register();
    }

    private bool Register()
    {
        if (_registered) { UnregisterHotKey(_mainHwnd, HotkeyId); _registered = false; }
        if (_config.Key == 0) return true;
        _registered = RegisterHotKey(_mainHwnd, HotkeyId, _config.Modifiers | ModNoRepeat, _config.Key);
        return _registered;
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            _ui.TryEnqueue(Toggle);
            return IntPtr.Zero;
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    // MARK: Window

    public void Toggle()
    {
        if (_visible) Hide();
        else if ((DateTime.Now - _hiddenAt).TotalMilliseconds > 200) _ = ShowAsync();   // the shortcut also deactivated it
    }

    public bool Visible => _visible;

    /// An add-on's own shortcut: the same window, for that instead of a search.
    public void TogglePanel(string id)
    {
        if (_visible && _panel == id) Hide();
        else if (_visible || (DateTime.Now - _hiddenAt).TotalMilliseconds > 200) _ = ShowAsync(id);
    }

    public void OnAddOn(string id, JsonElement message) { if (_visible && _panel == id) Post(new { type = "panelSays", message }); }
    /// It was turned off or removed.
    public void ClosePanel(string id) { if (_panel == id) Hide(); _panel = _panel == id ? null : _panel; }

    private object? PanelInfo(string? id) => id is null || _main.AddOns.Panels.FirstOrDefault(p => p.Id == id) is not { Info: { } info } ? null
        : new { id, info.Icon, page = WebBridge.AddOnBase(_main.AddOns.PageOf(id)), placeholder = info.Panel!.Placeholder };

    public async Task ShowAsync(string? panel = null)
    {
        _panel = panel;
        if (_window is null) await CreateAsync();
        var app = _window!.AppWindow;
        var hwnd = WindowNative.GetWindowHandle(_window);
        var scale = GetDpiForWindow(hwnd) / 96.0;
        GetCursorPos(out var cursor);
        var area = DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Nearest).WorkArea;
        var width = (int)(WidthDip * scale);
        app.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + area.Height / 5, width, (int)(_heightDip * scale)));
        app.Show();
        _window.Activate();
        SetForegroundWindow(hwnd);
        _visible = true;
        _web!.Focus(FocusState.Programmatic);
        Post(new { type = "show", theme = _main.Session.Theme, accent = _main.Session.Accent, hotkey = Hotkey, panel = PanelInfo(panel) });
        _ = _search.RefreshAppsAsync();
    }

    public void Hide()
    {
        if (!_visible || _window is null) return;
        _visible = false;
        _hiddenAt = DateTime.Now;
        _window.AppWindow.Hide();
        Post(new { type = "hidden" });
    }

    private double _heightDip = 76;

    private async Task CreateAsync()
    {
        _web = new WebView2 { DefaultBackgroundColor = Colors.Transparent };
        _window = new Window { Content = _web, Title = "Grim Spotlight", SystemBackdrop = new DesktopAcrylicBackdrop() };
        var app = _window.AppWindow;
        app.IsShownInSwitchers = false;
        app.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Grim.ico"));
        if (app.Presenter is OverlappedPresenter p)
        {
            p.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
            p.IsAlwaysOnTop = true;
        }
        app.Closing += (_, e) => { e.Cancel = true; Hide(); };
        _window.Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated) Hide(); };

        var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, AppPaths.File("WebView2"), new CoreWebView2EnvironmentOptions());
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsStatusBarEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.AreDevToolsEnabled = false;
        core.SetVirtualHostNameToFolderMapping(WebBridge.Host, Path.Combine(AppContext.BaseDirectory, "Web"), CoreWebView2HostResourceAccessKind.DenyCors);
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith($"https://{WebBridge.Host}/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        WebBridge.MapAddOns(core, _main);
        core.WebMessageReceived += OnMessage;
        var loaded = new TaskCompletionSource();
        core.NavigationCompleted += (_, _) => loaded.TrySetResult();
        core.Navigate($"https://{WebBridge.Host}/spotlight.html");
        await Task.WhenAny(loaded.Task, Task.Delay(3000));
        _ready = true;
    }

    private void Post(object message)
    {
        if (!_ready || _web?.CoreWebView2 is null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json)); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private async void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var msg = JsonNode.Parse(e.WebMessageAsJson);
            switch (msg?["cmd"]?.GetValue<string>())
            {
                case "query": await QueryAsync(msg["q"]?.GetValue<string>() ?? "", msg["seq"]?.GetValue<int>() ?? 0); break;
                case "run": Run(msg["id"]?.GetValue<string>() ?? "", msg["mode"]?.GetValue<string>() ?? "open"); break;
                case "size":
                    _heightDip = Math.Clamp(msg["h"]?.GetValue<double>() ?? 76, 60, 640);
                    if (_window is not null && _visible)
                    {
                        var scale = GetDpiForWindow(WindowNative.GetWindowHandle(_window)) / 96.0;
                        var size = _window.AppWindow.Size;
                        _window.AppWindow.Resize(new SizeInt32(size.Width, (int)(_heightDip * scale)));
                    }
                    break;
                case "hide": Hide(); break;
                case "panel":
                    _panel = msg["id"]?.GetValue<string>() is { Length: > 0 } wanted ? wanted : null;
                    if (_panel is not null) Post(new { type = "panel", panel = PanelInfo(_panel), text = msg["text"]?.GetValue<string>() });
                    break;
                case "panelPage" when _panel is { } addOn: Hide(); _main.ShowWindow(); _main.Bridge.Navigate("addon-" + addOn); break;
                case "addon": await _main.AddOns.OnMessageAsync(msg["id"]?.GetValue<string>() ?? "", msg["name"]?.GetValue<string>() ?? "", msg["data"] as JsonObject ?? []); break;
                case "pin": TogglePin(msg["id"]?.GetValue<string>() ?? ""); break;
            }
        }
        catch (Exception ex) { Log.Error("spotlight", "Message failed", ex); }
    }

    // MARK: Search

    private async Task QueryAsync(string query, int seq)
    {
        _seq = seq;
        _filesCancel?.Cancel();
        var q = query.Trim();
        if (q.Length == 0)
        {
            var pinned = PinnedItems();
            var recent = pinned.Concat(Recent().Where(r => !IsPinned(r.Id))).Take(Math.Max(8, pinned.Count + 4)).ToList();
            Publish(seq, query, recent, done: true);
            if (await _search.FillIconsAsync(recent) && _seq == seq) Publish(seq, query, recent, done: true);
            return;
        }

        // "tag:bills invoice": files with a tag from the Files page, by the start of its name; "tag:" alone, the favorites.
        if (q.StartsWith("tag:", StringComparison.OrdinalIgnoreCase))
        {
            var words = q[4..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var marks = _main.Files.Marks;
            var tagged = (words.Length == 0 ? marks.With("") : _main.Files.Tags().Where(t => t.Name.StartsWith(words[0], StringComparison.CurrentCultureIgnoreCase)).SelectMany(t => marks.With(t.Name)))
                .Distinct(StringComparer.OrdinalIgnoreCase).Where(p => words.Skip(1).All(w => Path.GetFileName(p).Contains(w, StringComparison.CurrentCultureIgnoreCase)))
                .Take(20).Select(p => Rebuild("file:" + p)).OfType<SpotItem>().ToList();
            Publish(seq, query, tagged, done: true);
            if (await _search.FillIconsAsync(tagged) && _seq == seq) Publish(seq, query, tagged, done: true);
            return;
        }

        var quick = new List<SpotItem>();
        if (SpotlightSearch.RunCommand(query) is { } run) quick.Add(run);
        if (SpotlightSearch.Calculate(q) is { } calc) quick.Add(calc);
        if (SpotlightSearch.FolderPath(q) is { } path) quick.Add(path);
        if (SpotlightSearch.WebAddress(q) is { } url) quick.Add(url);

        var apps = _search.Apps(q, Boost).OrderByDescending(i => i.Score).Take(6).ToList();
        var commands = Commands(q).OrderByDescending(i => i.Score).Take(5).ToList();
        var clips = Clips(q).Take(3).ToList();
        var phonesAround = _main.Session.SearchablePeers.ToList();
        var slow = (_config.Files || phonesAround.Count > 0) && !q.StartsWith('>') && q.Length >= 2;
        var first = Compose(quick, apps, commands, [], clips, q);
        Publish(seq, query, first, done: !slow);
        _ = FillAndRepublish(seq, query, first);

        if (!slow) return;
        var cancel = new CancellationTokenSource();
        _filesCancel = cancel;
        try
        {
            await Task.Delay(140, cancel.Token);                          // wait for typing to settle
            var filesTask = _config.Files ? _search.FilesAsync(q, Boost, cancel.Token) : Task.FromResult(new List<SpotItem>());
            var phoneTask = PhoneSearchAsync(phonesAround, q);
            await Task.WhenAll(filesTask, phoneTask);
            var files = filesTask.Result.OrderByDescending(i => i.Score).Take(8).ToList();
            files.AddRange(phoneTask.Result);
            if (cancel.IsCancellationRequested || _seq != seq) return;
            var all = Compose(quick, apps, commands, files, clips, q);
            Publish(seq, query, all, done: true);
            await FillAndRepublish(seq, query, all);
        }
        catch (OperationCanceledException) { }
    }

    /// Grim on iPhone answers "search" with matches from its Library (at most 6 per phone shown).
    private async Task<List<SpotItem>> PhoneSearchAsync(List<string> peers, string q)
    {
        var results = await Task.WhenAll(peers.Select(async peer =>
        {
            try { return (peer, entries: await _main.Session.SearchRemoteAsync(peer, q, TimeSpan.FromSeconds(2.5))); }
            catch { return (peer, entries: new List<FsEntry>()); }
        }));
        var items = new List<SpotItem>();
        foreach (var (peer, entries) in results)
            foreach (var e in entries.Where(e => e.Path is not null).Take(6))
            {
                var folder = e.Path!.Contains('/') ? e.Path[..Math.Max(1, e.Path.LastIndexOf('/'))] : "/";
                var bits = new List<string> { $"{peer} · {folder}" };
                if (!e.IsFolder && e.Size is > 0) bits.Add(SpotlightSearch.SizeText(e.Size.Value));
                bits.Add(e.IsFolder ? "Enter downloads it as .zip" : "Enter downloads it");
                items.Add(new SpotItem
                {
                    Id = $"phone:{peer}|{e.Path}", Kind = "phone", Title = e.Name, Sub = string.Join(" · ", bits),
                    Tag = e.IsFolder ? "Folder" : System.IO.Path.GetExtension(e.Name).TrimStart('.').ToUpperInvariant() is { Length: > 0 and <= 5 } x ? x : "File",
                    Glyph = "phone", Path = e.Path, Peer = peer, Score = 120,
                });
            }
        return items;
    }

    private async Task FillAndRepublish(int seq, string query, List<SpotItem> items)
    {
        if (await _search.FillIconsAsync(items.Take(14)) && _seq == seq) Publish(seq, query, items, done: null);
    }

    /// Top hit first (the best of everything), then groups in a fixed order.
    private List<SpotItem> Compose(List<SpotItem> quick, List<SpotItem> apps, List<SpotItem> commands,
                                          List<SpotItem> files, List<SpotItem> clips, string q)
    {
        var list = new List<SpotItem>(quick);
        var best = apps.Concat(commands).Concat(files).OrderByDescending(i => i.Score).FirstOrDefault();
        if (best is not null && list.Count == 0) list.Add(best);
        list.AddRange(apps.Where(i => i != best));
        list.AddRange(commands.Where(i => i != best));
        list.AddRange(files.Where(i => i != best));
        list.AddRange(clips);
        if (!q.StartsWith('>'))
            foreach (var (id, info) in _main.AddOns.Panels)
                if (info.Panel!.Result is { } result)
                    list.Add(new SpotItem { Id = $"panel:{id}", Kind = "panel", Title = result.Replace("{0}", q), Sub = info.Panel.ResultAbout, Tag = "Add-on", Svg = info.Icon, Path = q, Peer = info.Name });
        list.Add(SpotlightSearch.WebSearch(q));
        return list;
    }

    private void Publish(int seq, string query, List<SpotItem> items, bool? done)
    {
        if (_seq != seq) return;
        _shown.Clear();
        foreach (var i in items) _shown[i.Id] = i;
        Post(new
        {
            type = "results", seq, query, done,
            noFiles = _config.Files && !_search.FileSearchAvailable,
            items = items.Select(i => new
            {
                i.Id, i.Kind, i.Title, i.Sub, i.Tag, i.Icon, i.Glyph, i.Svg, i.Confirm, i.CanFolder, i.CanAdmin,
                pinned = IsPinned(i.Id), canPin = CanPin(i),
                canCopy = i.Copy is not null,
                group = i.Kind switch
                {
                    "app" => "Apps", "cmd" => "Actions", "file" or "folder" => i.Id.StartsWith("path:") ? null : "Files",
                    "phone" => $"On {i.Peer}",
                    "clip" => "Clipboard", "panel" => i.Peer, "web" => "Web", _ => null,
                },
            }),
        });
    }

    private int Boost(string id)
    {
        var pin = IsPinned(id) ? 500 : 0;
        if (!_config.Usage.TryGetValue(id, out var u)) return pin;
        var days = (DateTime.Now - u.Last).TotalDays;
        return pin + Math.Min(u.Count * 25, 300) + (days < 1 ? 120 : days < 7 ? 60 : 0);
    }

    // MARK: Pins

    public IReadOnlyList<Pin> Pins => _config.Pins;
    private bool IsPinned(string id) => _config.Pins.Any(p => p.Id == id);
    private static bool CanPin(SpotItem i) => i.Kind is "app" or "file" or "folder" or "cmd" or "url" or "run";

    private void TogglePin(string id)
    {
        var existing = _config.Pins.FirstOrDefault(p => p.Id == id);
        if (existing is not null) _config.Pins.Remove(existing);
        else if (_shown.TryGetValue(id, out var item) && CanPin(item))
            _config.Pins.Add(new Pin { Id = id, Title = item.Title, Path = item.Path });
        else return;
        Save();
        Changed?.Invoke();
        Post(new { type = "pinned", id, on = existing is null });
    }

    public void Unpin(string id)
    {
        if (_config.Pins.RemoveAll(p => p.Id == id) == 0) return;
        Save();
        Changed?.Invoke();
    }

    public void MovePin(string id, int by)
    {
        var i = _config.Pins.FindIndex(p => p.Id == id);
        var j = i + by;
        if (i < 0 || j < 0 || j >= _config.Pins.Count) return;
        (_config.Pins[i], _config.Pins[j]) = (_config.Pins[j], _config.Pins[i]);
        Save();
        Changed?.Invoke();
    }

    /// Forgets what you opened (the "Recent" list and the ranking that comes from it). Pins stay.
    public void ClearRecent()
    {
        _config.Usage.Clear();
        Save();
        Changed?.Invoke();
    }

    /// Pins that still exist (an uninstalled app or a deleted file is skipped, but stays pinned in case it comes back).
    private List<SpotItem> PinnedItems() => _config.Pins.Select(p => Rebuild(p.Id, p)).OfType<SpotItem>().ToList();

    /// Is the pinned thing still there? (Settings shows the missing ones greyed out.)
    public bool PinExists(Pin pin) => Rebuild(pin.Id, pin) is not null;

    /// With an empty box: what you opened recently (apps, files and actions that still exist).
    private List<SpotItem> Recent()
    {
        var items = new List<SpotItem>();
        foreach (var (id, _) in _config.Usage.OrderByDescending(u => u.Value.Last).Take(20))
        {
            if (Rebuild(id) is { } item) items.Add(item);
            if (items.Count >= 8) break;
        }
        return items;
    }

    /// A result from its id (for Recent and Pins), or null when it no longer exists.
    private SpotItem? Rebuild(string id, Pin? pin = null)
    {
        if (id.StartsWith("app:")) return _search.App(id);
        if (id.StartsWith("cmd:")) return _commands.Where(c => "cmd:" + c.Key == id).Select(ToItem).FirstOrDefault();
        if (id.StartsWith("file:") || id.StartsWith("path:"))
        {
            var path = id[(id.IndexOf(':') + 1)..];
            if (!File.Exists(path) && !Directory.Exists(path)) return null;
            var folder = Directory.Exists(path);
            return new SpotItem
            {
                Id = id, Kind = folder ? "folder" : "file", Title = Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path, Path = path,
                Sub = Path.GetDirectoryName(path), Tag = folder ? "Folder" : Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
                CanFolder = true, Copy = path,
            };
        }
        if (id.StartsWith("url:") && pin?.Path is { } url)
            return new SpotItem { Id = id, Kind = "url", Title = pin.Title, Sub = url, Tag = "Link", Glyph = "link", Path = url, Copy = url };
        if (id.StartsWith("run:")) return SpotlightSearch.RunCommand(">" + id[4..]);
        return null;
    }

    private IEnumerable<SpotItem> Commands(string q)
    {
        foreach (var c in _commands)
        {
            var score = Math.Max(SpotlightSearch.Match(c.Title, q), SpotlightSearch.Match(c.Keywords, q) - 60);
            if (score <= 0) continue;
            var item = ToItem(c);
            item.Score = score + Boost(item.Id);
            yield return item;
        }
    }

    /// One of the actions by its key, for an add-on. What needs asking was asked there.
    public bool RunCommand(string key)
    {
        if (_commands.FirstOrDefault(c => c.Key == key) is not { } command) return false;
        command.Run();
        return true;
    }

    private static SpotItem ToItem(Command c) => new()
    {
        Id = "cmd:" + c.Key, Kind = "cmd", Title = c.Title, Sub = c.Sub, Glyph = c.Glyph, Confirm = c.Confirm,
        Tag = c.Key.StartsWith("grim.") ? "Grim" : "Windows",
    };

    private IEnumerable<SpotItem> Clips(string q)
    {
        if (q.Length < 3) yield break;
        foreach (var clip in _main.Session.ClipHistory)
        {
            if (!clip.Text.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            var one = clip.Text.ReplaceLineEndings(" ").Trim();
            yield return new SpotItem
            {
                Id = "clip:" + clip.Id, Kind = "clip", Title = one.Length > 90 ? one[..90] + "…" : one,
                Sub = $"From {clip.From} · {clip.Time:t} · Enter copies it", Tag = "Clip", Glyph = "clip", Copy = clip.Text, Score = 100,
            };
        }
    }

    // MARK: Running

    private void Run(string id, string mode)
    {
        if (!_shown.TryGetValue(id, out var item)) return;
        try
        {
            if (mode == "copy")
            {
                if (item.Copy is not null) CopyText(item.Copy);
                Hide();
                return;
            }
            if (mode == "folder" && item.CanFolder && item.Path is not null)
            {
                Hide();
                MainWindow.ShowInFolder(item.Path);
                Remember(id);
                return;
            }
            if (mode == "admin" && item.Kind == "folder" && item.Path is not null)
            {
                Hide();
                _main.ShowWindow();
                _main.Bridge.OpenFolder(item.Path);
                Remember(id);
                return;
            }
            var admin = mode == "admin" && item.CanAdmin;
            Hide();
            switch (item.Kind)
            {
                case "app":
                    if (admin && item.Path!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        Start(new ProcessStartInfo(item.Path) { UseShellExecute = true, Verb = "runas" });
                    else if (admin)
                        Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{item.Path}") { UseShellExecute = true, Verb = "runas" });
                    else
                        Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{item.Path}") { UseShellExecute = true });
                    break;
                case "file":
                case "folder":
                    Start(new ProcessStartInfo(item.Path!) { UseShellExecute = true });
                    break;
                case "url":
                case "web":
                    Start(new ProcessStartInfo(item.Path!) { UseShellExecute = true });
                    break;
                case "run":
                    Start(new ProcessStartInfo("cmd.exe", $"/k {item.Path}")
                    {
                        UseShellExecute = true, Verb = admin ? "runas" : "",
                        WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    });
                    break;
                case "phone":
                    _ = FetchFromPhoneAsync(item);
                    break;
                case "calc":
                case "clip":
                    if (item.Copy is not null) CopyText(item.Copy);
                    break;
                case "cmd":
                    _commands.FirstOrDefault(c => "cmd:" + c.Key == id)?.Run();
                    break;
            }
            if (item.Kind is not ("calc" or "web" or "clip")) Remember(id);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { }        // cancelled the admin prompt
        catch (Exception ex)
        {
            Log.Warn("spotlight", $"Couldn't open {item.Title}: {ex.Message}");
            _main.Notify("Couldn't open " + item.Title, ex.Message);
        }
    }

    private async Task FetchFromPhoneAsync(SpotItem item)
    {
        try
        {
            await _main.Session.FetchRemoteAsync(item.Peer!, item.Path!);
            _main.Notify($"Downloading from {item.Peer}", $"{item.Title} lands in your Received folder.");
        }
        catch (Exception ex) { _main.Notify($"Couldn't download {item.Title}", ex.Message); }
    }

        private static void Start(ProcessStartInfo info) => Process.Start(info)?.Dispose();

    private void Remember(string id)
    {
        var u = _config.Usage.TryGetValue(id, out var existing) ? existing : _config.Usage[id] = new Usage();
        u.Count++;
        u.Last = DateTime.Now;
        if (_config.Usage.Count > 400)
            foreach (var old in _config.Usage.OrderBy(x => x.Value.Last).Take(100).Select(x => x.Key).ToList()) _config.Usage.Remove(old);
        Save();
    }

    private static void CopyText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    private void Save()
    {
        try { File.WriteAllText(_file, JsonSerializer.Serialize(_config)); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    // MARK: Commands

    private List<Command> BuildCommands()
    {
        void Page(string page) { _main.ShowWindow(); _main.Bridge.Navigate(page); }
        static void Settings(string uri) => Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
        static void Shell(string exe, string args = "") => Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true })?.Dispose();

        return
        [
            new("grim.open", "Open Grim", "Show Grim's window", "grim home window", "grim", () => Page("home")),
            new("grim.send", "Send files to a device", "Pick files for your iPhone or Mac", "drop share send files iphone mac", "send", () => { _main.ShowWindow(); _ = _main.PickFilesAsync(); }),
            new("grim.shelf", "Open the Shelf", "Collect files, then drag them out or send them", "shelf drop collect stash files basket", "shelf", () => _main.Shelf.Show()),
            new("grim.shelfClip", "Put the clipboard on the Shelf", "Copied text or picture becomes a file", "shelf clipboard paste save", "shelf", () => _ = _main.Shelf.AddClipboardAsync()),
            new("grim.speaker", "Play iPhone audio on this PC", "Experimental · the PC becomes a Bluetooth speaker", "speaker bluetooth iphone audio music headset a50", "sound",
                () => { if (_main.Speaker.LastDevice is { } id) _ = _main.Speaker.ConnectAsync(id); else Page("music"); }),
            new("grim.speakerOff", "Stop iPhone audio on this PC", "Experimental", "speaker bluetooth stop audio", "sound", () => _main.Speaker.Disconnect()),
            new("grim.grab", "Grab text from the screen", "Drag over text to copy it (OCR)", "ocr text screenshot copy read", "grab", () => _ = _main.Grab.GrabAsync()),
            new("grim.translate", "Translate text on the screen", "Drag over it to read it in Arabic or English", "translate translation arabic english language screen ترجمة", "grab", () => _ = _main.Translate.TranslateScreenAsync()),
            new("grim.code", "Read a QR code on the screen", "Grim › Translate", "qr code barcode scan read link wifi", "grab", () => _ = _main.Translate.ReadCodeAsync()),
            new("grim.shot", "Take a screenshot", "An area or a window", "screenshot capture picture snip print screen area window", "grab", () => _ = _main.Capture.ShootAsync()),
            new("grim.shotAll", "Take a screenshot of the whole screen", "Grim › Capture", "screenshot capture picture print screen full", "grab", () => _ = _main.Capture.ShootAsync(whole: true)),
            new("grim.record", "Record the screen, or stop recording", "Grim › Capture", "record recording screen video capture stop clip", "display", () => _ = _main.Capture.RecordAsync()),
            new("grim.remote", "Turn remote control on or off", "Grim › Remote", "remote control desktop tailremote iphone browser screen access", "display",
                () => { if (_main.Remote.Installed) _ = _main.Remote.ToggleAsync(); else Page("remote"); }),
            new("grim.vault", "Open the vault", "Grim › Vault", "vault private locked secret files pin safe", "settings", () => Page("vault")),
            new("grim.vaultLock", "Lock the vault now", "Grim › Vault", "vault private lock close files", "settings", () => _ = _main.Vault.LockAsync()),
            new("grim.mic", "Mute or unmute the microphone", "Toggles every microphone", "mic microphone mute unmute", "mic", () => _main.Mic.Toggle()),
            new("grim.awake1", "Keep the PC awake for 1 hour", "Grim › Keep awake", "awake caffeine sleep stay on", "awake", () => _main.Awake.ForMinutes(60)),
            new("grim.awakeOff", "Stop keeping the PC awake", "Grim › Keep awake", "awake caffeine sleep off", "awake", () => _main.Awake.Stop()),
            new("grim.timer", "Shut down after a while", "Grim › Shutdown timer", "shutdown timer shut down turn off power sleep restart later schedule hours minutes", "power", () => { _main.ShowWindow(); _main.Bridge.OpenPowerTimer(); }),
            new("grim.timerOff", "Cancel the shutdown timer", "Grim › Shutdown timer", "shutdown timer cancel stop abort", "power", () => _main.PowerTimer.Stop()),
            new("grim.night", "Display preset: Night", "Dim screens for the evening", "brightness dim night monitor display", "display", () => _ = _main.Displays.ApplyPresetAsync("night")),
            new("grim.day", "Display preset: Day", "Bright screens", "brightness day monitor display", "display", () => _ = _main.Displays.ApplyPresetAsync("day")),
            new("grim.game", "Display preset: Game", "Screens for gaming", "brightness game monitor display", "display", () => _ = _main.Displays.ApplyPresetAsync("game")),
            new("grim.boost", "Game Boost", "Close background apps for a game", "game boost fps performance", "boost", () => Page("boost")),
            new("grim.games", "Games", "Grim › Games", "games library steam epic gog xbox ea ubisoft battle.net riot installed artwork covers", "boost", () => Page("games")),
            new("grim.clean", "Clean up the PC", "Grim › Maintenance", "maintenance clean temp cache junk leftovers", "clean", () => Page("maint")),
            new("grim.git", "Git projects", "Grim › Git", "git repos repositories pull push code", "git", () => Page("git")),
            new("grim.clipboard", "Clipboard history", "Grim › Clipboard", "clipboard history copied text", "clip", () => Page("clipboard")),
            new("grim.updates", "Check for Grim updates", "Grim › Settings › Updates", "update version upgrade grim", "update", () => { _ = _main.Updater.CheckAsync(); Page("settings"); }),
            new("grim.settings", "Grim settings", "Grim › Settings", "settings preferences options grim", "settings", () => Page("settings")),

            new("win.lock", "Lock the PC", "Windows", "lock screen away", "lock", () => LockWorkStation()),
            new("win.sleep", "Sleep", "Windows", "sleep suspend standby", "sleep", () => SetSuspendState(false, false, false), "Press Enter again to put the PC to sleep"),
            new("win.restart", "Restart", "Windows", "restart reboot", "power", () => Shell("shutdown.exe", "/r /t 0"), "Press Enter again to restart"),
            new("win.shutdown", "Shut down", "Windows", "shut down power off turn off", "power", () => Shell("shutdown.exe", "/s /t 0"), "Press Enter again to shut down"),
            new("win.signout", "Sign out", "Windows", "sign out log off logout", "power", () => Shell("shutdown.exe", "/l"), "Press Enter again to sign out"),
            new("win.recycle", "Empty the Recycle Bin", "Windows asks first", "recycle bin trash empty delete", "trash", () => SHEmptyRecycleBin(IntPtr.Zero, null, 0)),
            new("win.taskmgr", "Task Manager", "Windows", "task manager processes kill cpu", "app", () => Shell("taskmgr.exe")),
            new("win.terminal", "Terminal", "Windows Terminal or Command Prompt", "terminal cmd powershell console shell", "terminal", () => { try { Shell("wt.exe"); } catch { Shell("cmd.exe"); } }),
            new("win.explorer", "File Explorer", "Windows", "explorer files folders", "folder", () => Shell("explorer.exe")),
            new("win.downloads", "Downloads", "Open the Downloads folder", "downloads folder", "folder", () => Shell(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"))),
            new("win.settings", "Windows Settings", "Windows", "settings control panel", "settings", () => Settings("ms-settings:")),
            new("win.display", "Display settings", "Settings › Display", "display resolution scale hdr monitor", "display", () => Settings("ms-settings:display")),
            new("win.sound", "Sound settings", "Settings › Sound", "sound audio volume speakers output", "sound", () => Settings("ms-settings:sound")),
            new("win.bluetooth", "Bluetooth & devices", "Settings › Bluetooth", "bluetooth devices pair headphones controller", "bluetooth", () => Settings("ms-settings:bluetooth")),
            new("win.network", "Network & internet", "Settings › Network", "network wifi wi-fi ethernet internet vpn", "network", () => Settings("ms-settings:network")),
            new("win.update", "Windows Update", "Settings › Windows Update", "windows update updates patch", "update", () => Settings("ms-settings:windowsupdate")),
            new("win.apps", "Installed apps", "Settings › Apps (uninstall)", "apps uninstall programs remove", "app", () => Settings("ms-settings:appsfeatures")),
            new("win.power", "Power & battery", "Settings › Power", "power plan battery sleep settings", "power", () => Settings("ms-settings:powersleep")),
            new("win.storage", "Storage", "Settings › Storage", "storage disk space drive", "storage", () => Settings("ms-settings:storagesense")),
        ];
    }

    public void Dispose()
    {
        UnregisterHotKey(_mainHwnd, HotkeyId);
        RemoveWindowSubclass(_mainHwnd, _proc, 5);
    }

    // MARK: Win32

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id, IntPtr refData);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);
}
