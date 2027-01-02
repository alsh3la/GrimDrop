using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using GrimPlugins;
using Microsoft.UI.Dispatching;
using WinRT.Interop;

namespace Drop;

/// The Add-ons page: getting them, on and off, removing them, and what Grim offers them (IGrim in Plugins/GrimPlugin). An add-on that is off or not added isn't loaded at all.
/// Files and fingerprints are in AddOnStore.cs, the things an add-on can ask Grim to do in AddOnActions.cs, its page in Web\js\addons.js.
public sealed partial class AddOns : IDisposable
{
    public sealed class Mine
    {
        public bool On { get; set; } = true;
        /// Null: the one it comes with. Key 0: none.
        public Capture.Hotkey? Hotkey { get; set; }
    }

    private const uint WmHotkey = 0x0312, ModNoRepeat = 0x4000;
    private const int FirstHotkey = 0x4740, SubclassId = 8;

    private readonly MainWindow _main;
    private readonly DispatcherQueue _ui;
    private readonly IntPtr _hwnd;
    private readonly SubclassProc _proc;
    private readonly string _file = AppPaths.File("addons.json");
    private readonly Dictionary<string, Mine> _mine;
    private readonly Dictionary<string, Running> _running = [];
    private readonly Dictionary<string, string> _problems = [], _keyProblems = [];
    private readonly Dictionary<string, double> _fetching = [];
    private readonly List<string> _keys = [];            // its place here is the shortcut's number
    private readonly CancellationTokenSource _end = new();
    private DateTime _looked;

    public AddOns(MainWindow main)
    {
        (_main, _ui, _hwnd) = (main, main.DispatcherQueue, WindowNative.GetWindowHandle(main));
        // A build that isn't published takes the add-ons beside it, so they can be tried before.
        var beside = Path.Combine(AppContext.BaseDirectory, "Plugins");
        Store = new(AppPaths.File("Plugins"), AddOnStore.Client(), !AppInstall.IsRelease && File.Exists(Path.Combine(beside, "catalog.json")) ? beside : null);
        Dictionary<string, Mine>? mine = null;
        try { if (File.Exists(_file)) mine = JsonSerializer.Deserialize<Dictionary<string, Mine>>(File.ReadAllText(_file)); } catch (Exception ex) { Log.Quiet(ex); }
        _mine = (mine ?? []).Where(m => AddOnStore.IdShape().IsMatch(m.Key) && m.Value is not null).ToDictionary();
        _proc = WndProc;
        SetWindowSubclass(_hwnd, _proc, SubclassId, IntPtr.Zero);
    }

    public event Action? Changed;
    /// Something for an add-on's page: its id, and the message.
    public event Action<string, JsonElement>? Said;

    public AddOnStore Store { get; }
    public bool Looking { get; private set; }
    public bool Offline { get; private set; }

    public sealed record View(AddOnInfo Info, bool Added, bool On, bool Runs, string? Page, double? Fetching, bool Newer, string? Problem, string? Shortcut, string? ShortcutProblem);
    public IEnumerable<View> All() => _mine.Keys.Concat(Store.Catalog.Select(c => c.Id)).Distinct().Select(id => (Id: id, Info: Store.Info(id))).Where(x => x.Info is not null).OrderBy(x => x.Info!.Name).Select(x => new View(
        x.Info!, _mine.ContainsKey(x.Id), _mine.GetValueOrDefault(x.Id)?.On ?? false, _running.ContainsKey(x.Id), _running.GetValueOrDefault(x.Id)?.Page,
        _fetching.TryGetValue(x.Id, out var f) ? f : null, _mine.ContainsKey(x.Id) && Store.Newer(x.Id), _problems.GetValueOrDefault(x.Id), Keys(x.Id) is { Key: > 0 } k ? k.Label : null, _keyProblems.GetValueOrDefault(x.Id)));

    /// What an add-on is doing now, when Grim shouldn't restart because of it.
    public string? Busy => _running.Values.Select(r => r.AddOn.Busy).FirstOrDefault(b => b is not null) ?? (_fetching.Count > 0 ? "an add-on is being downloaded" : null);

    private void Save() { try { File.WriteAllText(_file, JsonSerializer.Serialize(_mine)); } catch (Exception ex) { Log.Quiet(ex); } }
    private void Tell() => Changed?.Invoke();

    // MARK: Getting them, on and off

    /// With Grim's start. Nothing is asked of the internet while no add-on is added.
    public async Task StartAsync()
    {
        foreach (var (id, mine) in _mine) if (mine.On && Store.Here(id)) Open(id);
        if (_mine.Count == 0) return;
        try { await Task.Delay(TimeSpan.FromSeconds(_mine.Keys.All(Store.Here) ? 30 : 3), _end.Token); } catch (OperationCanceledException) { return; }
        if (!await LookAsync(force: true)) return;
        foreach (var id in _mine.Keys.ToList())
            if (!Store.Here(id) || (Store.Newer(id) && _main.Updater.Auto && !_main.InFront && !_main.Spotlight.Visible && _running.GetValueOrDefault(id)?.AddOn.Busy is null)) await FetchAsync(id);
    }

    public async Task<bool> LookAsync(bool force = false)
    {
        if (Looking || (!force && DateTime.UtcNow - _looked < TimeSpan.FromMinutes(10))) return !Offline;
        Looking = true;
        Tell();
        // Whatever happens, the button can be pressed again.
        try { Offline = !await Store.LookAsync(_end.Token); }
        catch (Exception ex) { Offline = true; Log.Error("add-ons", "Looking for add-ons failed", ex); }
        finally { Looking = false; }
        if (!Offline) _looked = DateTime.UtcNow;
        Tell();
        return !Offline;
    }

    public async Task AddAsync(string id)
    {
        if (Store.Published(id) is null || _mine.ContainsKey(id)) return;
        if (await FetchAsync(id, first: true)) Log.Info("add-ons", $"{id} added");
    }

    /// The published one, in place of the one that's here.
    public async Task<bool> FetchAsync(string id, bool first = false)
    {
        if (Store.Published(id) is null || !_fetching.TryAdd(id, 0)) return false;
        _problems.Remove(id);
        Tell();
        try
        {
            var shown = 0.0;
            await Task.Run(() => Store.FetchAsync(id, x => { if (x - shown > .03) { shown = x; _ui.TryEnqueue(() => { if (_fetching.ContainsKey(id)) _fetching[id] = x; Tell(); }); } }, _end.Token));
            if (first) { _mine[id] = new(); Save(); }
            if (_mine.TryGetValue(id, out var mine) && mine.On) { Close(id); Open(id); }
            return true;
        }
        catch (OperationCanceledException) when (_end.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            Log.Error("add-ons", $"{id} couldn't be downloaded", ex);
            _problems[id] = ex is HttpRequestException or TaskCanceledException ? "It couldn't be downloaded. Check the internet and try again." : ex.Message;
            return false;
        }
        finally { _fetching.Remove(id); Tell(); }
    }

    public void Turn(string id, bool on)
    {
        if (!_mine.TryGetValue(id, out var mine)) return;
        mine.On = on;
        Save();
        if (!on) Close(id); else if (Store.Here(id)) Open(id); else _ = FetchAsync(id);
        Tell();
    }

    public void Remove(string id)
    {
        if (!_mine.Remove(id)) return;
        Close(id);
        _problems.Remove(id);
        try { Store.Remove(id, _mine.Keys); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Quiet(ex); }
        Save();
        Log.Info("add-ons", $"{id} removed");
        Tell();
    }

    private void Open(string id)
    {
        if (_running.ContainsKey(id)) return;
        _problems.Remove(id);
        Running? it = null;
        try
        {
            var (addOn, home, page) = Store.Open(id);
            it = new(this, id, addOn, home, page);
            Directory.CreateDirectory(it.Folder);
            addOn.Start(it);
            _running[id] = it;
            TakeKeys(id);
        }
        catch (Exception ex)
        {
            Log.Error("add-ons", $"{id} didn't start", ex);
            it?.Close();
            _problems[id] = $"It didn't start: {ex.Message}";
        }
        Tell();
    }

    private void Close(string id)
    {
        LetGo(id);
        _keyProblems.Remove(id);
        if (!_running.Remove(id, out var it)) return;
        _main.Spotlight.ClosePanel(id);
        it.Close();
    }

    /// From an add-on's page or its part of Spotlight's window.
    public async Task OnMessageAsync(string id, string what, JsonObject data)
    {
        if (_running.GetValueOrDefault(id) is not { } it) return;
        try { await it.AddOn.OnMessageAsync(what, data); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error("add-ons", $"{id}: “{what}” failed", ex); }
    }

    /// The add-ons with a part in Spotlight's window.
    public IEnumerable<(string Id, AddOnInfo Info)> Panels => _running.Keys.Select(id => (id, Store.Info(id)!)).Where(x => x.Item2?.Panel is not null);
    public string? PageOf(string id) => _running.GetValueOrDefault(id)?.Page;

    // MARK: Shortcuts

    private Capture.Hotkey? Keys(string id) => _mine.GetValueOrDefault(id)?.Hotkey ?? (Store.Info(id)?.Shortcut is { } k ? new() { Modifiers = k.Mods, Key = k.Key, Label = k.Label } : null);

    private bool TakeKeys(string id)
    {
        LetGo(id);
        _keyProblems.Remove(id);
        if (Keys(id) is not { Key: > 0 } k) return true;
        var at = _keys.IndexOf("");
        if (at < 0) { at = _keys.Count; _keys.Add(""); }
        if (RegisterHotKey(_hwnd, FirstHotkey + at, k.Modifiers | ModNoRepeat, k.Key)) { _keys[at] = id; return true; }
        _keyProblems[id] = $"{k.Label} is already taken (by Grim or another app). Pick another shortcut.";
        return false;
    }

    private void LetGo(string id) { if (_keys.IndexOf(id) is >= 0 and var at) { UnregisterHotKey(_hwnd, FirstHotkey + at); _keys[at] = ""; } }

    public void SetHotkey(string id, uint modifiers, uint key, string? label)
    {
        if (!_mine.TryGetValue(id, out var mine) || !_running.ContainsKey(id)) return;
        var old = mine.Hotkey;
        mine.Hotkey = new() { Modifiers = modifiers, Key = key, Label = key == 0 ? null : label };
        if (TakeKeys(id)) Save();
        else
        {
            var problem = _keyProblems[id];
            mine.Hotkey = old;
            TakeKeys(id);
            _keyProblems[id] = problem;
        }
        Tell();
    }

    /// While a shortcut is being chosen.
    public void Pause(bool paused) { foreach (var id in _running.Keys) if (paused) LetGo(id); else TakeKeys(id); }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData)
    {
        if (msg != WmHotkey || wParam.ToInt32() - FirstHotkey is not (>= 0 and var at) || at >= _keys.Count) return DefSubclassProc(hwnd, msg, wParam, lParam);
        var addOn = _keys[at];
        _ui.TryEnqueue(() =>
        {
            if (_running.GetValueOrDefault(addOn) is { } it) try { it.AddOn.OnShortcut(); } catch (Exception ex) { Log.Error("add-ons", $"{addOn}'s shortcut failed", ex); }
        });
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        _end.Cancel();
        foreach (var id in _running.Keys.ToList()) Close(id);
        RemoveWindowSubclass(_hwnd, _proc, SubclassId);
    }

    // MARK: What an add-on sees of Grim

    private sealed class Running : IGrim
    {
        private readonly AddOns _all;
        private readonly string _id;
        private readonly AssemblyLoadContext _home;
        private bool _closed;
        // Of its own: what is known about its types goes away with it.
        private readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

        public Running(AddOns all, string id, GrimPlugin addOn, AssemblyLoadContext home, string page)
        {
            (_all, _id, AddOn, _home, Page) = (all, id, addOn, home, page);
            GameGuard.Changed += OnGame;
        }

        public GrimPlugin AddOn { get; }
        public string Page { get; }
        public string Folder => _all.Store.DataFolder(_id);
        public string Shared(string name) => _all.Store.Info(_id)?.Shares.Contains(name) == true ? _all.Store.SharedFolder(name) : throw new ArgumentException($"“{name}” isn't under shares in plugin.json.");
        public event Action? GameChanged;
        private void OnGame() => Run(() => GameChanged?.Invoke());

        public void Close()
        {
            _closed = true;
            GameGuard.Changed -= OnGame;
            try { AddOn.Dispose(); } catch (Exception ex) { Drop.Log.Error("add-ons", $"{_id} didn't close well", ex); }
            _home.Unload();
        }

        public void Show(object message)
        {
            if (_closed) return;
            var said = JsonSerializer.SerializeToElement(message, _json);
            Run(() => { _all.Said?.Invoke(_id, said); _all._main.Spotlight.OnAddOn(_id, said); });
        }
        public void Run(Action what)
        {
            void Safe() { if (_closed) return; try { what(); } catch (Exception ex) { Drop.Log.Error("add-ons", $"{_id} failed", ex); } }
            if (_all._ui.HasThreadAccess) Safe(); else _all._ui.TryEnqueue(Safe);
        }
        public void Notice(string title, string text) => Run(() => _all._main.Notify(title, text, () => { _all._main.ShowWindow(); _all._main.Bridge.Navigate("addon-" + _id); }));
        public void Log(string text, Exception? problem = null) { if (problem is null) Drop.Log.Info(_id, text); else Drop.Log.Error(_id, text, problem); }
        public bool Watched => _all._main.InFront || _all._main.Spotlight.Visible;
        public bool GameRunning => GameGuard.GameRunning;
        public void TogglePanel() => Run(() => _all._main.Spotlight.TogglePanel(_id));
        public void OpenLink(string url) { if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") ScreenTranslate.Open(u!.AbsoluteUri); }
        public void Copy(string text) => Run(() => ScreenTranslate.SetClipboard(text));
        public void ShowInFolder(string path) => MainWindow.ShowInFolder(path);
        public Task<string?> PickFileAsync(params string[] types) => OnUi(() => _all._main.PickFileAsync(types));
        public Task<string?> SaveFileAsync(string name) => OnUi(() => _all._main.PickTargetAsync(name));
        public Task<GrimAnswer> DoAsync(string what, JsonObject with, CancellationToken ct = default) => OnUi(() => _all.DoAsync(_id, what, with, ct));

        private Task<T> OnUi<T>(Func<Task<T>> what)
        {
            if (_all._ui.HasThreadAccess) return what();
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_all._ui.TryEnqueue(async () =>
            {
                try { done.SetResult(await what()); }
                catch (OperationCanceledException) { done.TrySetCanceled(CancellationToken.None); }
                catch (Exception ex) { done.TrySetException(ex); }
            })) done.SetCanceled(CancellationToken.None);
            return done.Task;
        }
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id, IntPtr refData);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
