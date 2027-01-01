using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;
using WinRT.Interop;

namespace Drop;

/// Ask Grim: a question in plain words, and Grim does it. The AI runs on this PC (AskEngine.cs) and only chooses among the tools in AskTools.cs;
/// this class does what they stand for, with the same code as Grim's own buttons. It's loaded by the first question and leaves the memory when a game starts.
/// The talk is in AskChat.cs, the rules the user can edit in AskRules.cs, the internet in AskWeb.cs. Shown on the Ask Grim page and in Spotlight's window.
public sealed class AskGrim : IDisposable
{
    public sealed class Config
    {
        public string Model { get; set; } = AskEngine.Models[0].Id;
        public Capture.Hotkey Hotkey { get; set; } = new() { Modifiers = 0x3, Key = 0x47, Label = "Ctrl + Alt + G" };
        public int KeepMinutes { get; set; } = 10;        // stays in the memory this long after the last answer; 0: until Grim quits
        public bool InGames { get; set; }
        public bool Web { get; set; } = true;
        public bool Learn { get; set; } = true;
        public string Think { get; set; } = "hard";       // never, hard (only questions that need it) or always
    }

    public static readonly int[] Keeps = [2, 10, 30, 0];
    private const uint WmHotkey = 0x0312, ModNoRepeat = 0x4000;
    private const int HotkeyId = 0x4730, SubclassId = 8;

    private readonly MainWindow _main;
    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _tell, _idle;
    private readonly IntPtr _hwnd;
    private readonly SubclassProc _proc;
    private readonly string _file = AppPaths.File("ask.json");
    private readonly Config _config;
    private readonly AskWeb _web = new();
    private readonly HashSet<string> _pages = new(StringComparer.OrdinalIgnoreCase), _told = [];
    private readonly Dictionary<string, TaskCompletionSource<JsonNode?>> _waiting = [];
    private List<IndexedFile> _found = [];
    private CancellationTokenSource? _fetch;
    private DateTime _used;
    private bool _registered;
    // Ollama, when it's there: what is downloaded in it, and the model of it that was used last.
    private readonly AskOllama _ollama = new();
    private List<AskOllama.Model> _others = [];
    private string? _otherLoaded;
    private double _room;

    public AskGrim(MainWindow main)
    {
        (_main, _ui, _hwnd) = (main, main.DispatcherQueue, WindowNative.GetWindowHandle(main));
        try { _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(_file)) ?? new(); }
        catch { _config = new(); }
        var folder = AppPaths.File("Ask");
        Engine = new(folder);
        Rules = new(folder);
        try { Rules.Prepare(); } catch (Exception ex) { Log.Quiet(ex); }
        Chat = new(EngineAsync, Rules, DoAsync, run => { if (_ui.HasThreadAccess) run(); else _ui.TryEnqueue(() => run()); })
        { Choices = () => new(_config.Web, _config.Learn, _config.Think) };

        // Words arrive many times a second; the page gets them together.
        _tell = _ui.CreateTimer();
        (_tell.Interval, _tell.IsRepeating) = (TimeSpan.FromMilliseconds(70), false);
        _tell.Tick += (_, _) => { TellHidden(); Changed?.Invoke(); };
        _idle = _ui.CreateTimer();
        _idle.Interval = TimeSpan.FromSeconds(20);
        _idle.Tick += (_, _) => Rest();
        Chat.Changed += Tell;
        Engine.Changed += Tell;
        GameGuard.Changed += OnGame;

        _proc = WndProc;
        SetWindowSubclass(_hwnd, _proc, SubclassId, IntPtr.Zero);
        if (!Register()) HotkeyError = Taken(_config.Hotkey.Label);
    }

    public event Action? Changed;
    public event Action<string, string>? Notice;
    /// Asks Grim's page to do something with the music: what, and an id for OnPageDid.
    public Action<string, JsonObject>? PageDo { get; set; }

    public AskEngine Engine { get; }
    public AskRules Rules { get; }
    public AskChat Chat { get; }
    public Config Settings => _config;
    private AskModel Model => AskEngine.Model(_config.Model);
    private string? Other => _config.Model.StartsWith(AskOllama.Prefix) ? _config.Model[AskOllama.Prefix.Length..] : null;
    public bool Ready => Other is { } name ? _others.Any(m => m.Name == name) : Engine.Here(Model);
    public string ModelName => Other ?? Model.Name;
    public IReadOnlyList<AskOllama.Model> Others => _others;
    /// The graphics card's whole memory in GB; 0 when it can't be read.
    public double Room => _room;
    public string? Loaded => Engine.Running?.Id ?? (_otherLoaded is { } name ? AskOllama.Prefix + name : null);

    /// Looks what Ollama has. When Grim has no model of its own yet, one of those is used.
    public async Task LookAsync()
    {
        if (_room == 0) _room = await Task.Run(() => (SystemMonitor.Read().VramTotal ?? 0) / 1e9);
        _others = await Task.Run(_ollama.ListAsync) ?? [];
        if (!Ready && Fetching is null && Engine.Begun(Model) == 0 && AskOllama.Best(_others, _room > 0 ? _room : 8) is { } best) Set("model", false, AskOllama.Prefix + best.Name);
        Tell();
    }
    public string? Fetching { get; private set; }
    public double Progress { get; private set; }
    public string? Problem { get; private set; }

    private void Tell() { if (_ui.HasThreadAccess) { if (!_tell.IsRunning) _tell.Start(); } else _ui.TryEnqueue(Tell); }

    // MARK: The model

    private static bool InGame => GameGuard.GameRunning;

    private async Task<AskRoute> EngineAsync(CancellationToken ct)
    {
        if (Other is null && !Ready) throw new InvalidOperationException("Download a model on the Ask Grim page first.");
        if (InGame && !_config.InGames) throw new InvalidOperationException("A game is running, so the graphics memory is left to it. Ask again after it, or turn on “Answer while a game runs”.");
        if (Other is { } other)
        {
            if (await _ollama.ListAsync() is not { } all) throw new InvalidOperationException("Ollama isn't running. Open it, then ask again.");
            if (all.FirstOrDefault(m => m.Name == other) is not { } model) throw new InvalidOperationException($"{other} isn't in Ollama any more. Choose another model on the Ask Grim page.");
            _otherLoaded = other;
            return _ollama.Route(model, _config.KeepMinutes);
        }
        return new(await Engine.StartAsync(Model, ct));
    }

    /// Loads it while the question is still being typed. Not for just opening the box: a plain command needs no AI.
    public async void Warm()
    {
        _used = DateTime.UtcNow;
        if (Other is { } other)
        {
            if (!Ready || _otherLoaded is not null || (InGame && !_config.InGames)) return;
            _otherLoaded = other;
            _idle.Start();
            try { await _ollama.LoadAsync(other, _config.KeepMinutes, CancellationToken.None); } catch (Exception ex) { _otherLoaded = null; Log.Warn("ask", $"Ollama couldn't load ahead: {ex.Message}"); }
            return;
        }
        if (!Ready || Engine.Running is not null || Engine.Starting || (InGame && !_config.InGames)) return;
        _idle.Start();
        try { await Task.Run(() => Engine.StartAsync(Model, CancellationToken.None)); } catch (Exception ex) { Log.Warn("ask", $"Couldn't load ahead: {ex.Message}"); }
    }

    /// Leaves the memory when nothing was asked for a while.
    private void Rest()
    {
        if (Chat.Busy || Engine.Starting) { _used = DateTime.UtcNow; return; }
        if (Loaded is null) { _idle.Stop(); return; }
        if (_config.KeepMinutes > 0 && DateTime.UtcNow - _used > TimeSpan.FromMinutes(_config.KeepMinutes)) Free();
    }

    public void Free()
    {
        Chat.Stop();
        Engine.Stop();
        if (_otherLoaded is { } name) { _otherLoaded = null; _ = _ollama.FreeAsync(name); Tell(); }
    }

    private void OnGame() => _ui.TryEnqueue(() => { if (InGame && !_config.InGames && (Loaded is not null || Engine.Starting)) Free(); });

    public async Task FetchAsync(string id)
    {
        if (Fetching is not null) return;
        var model = AskEngine.Model(id);
        (Fetching, Progress, Problem) = (model.Id, Engine.Begun(model), null);
        var stop = _fetch = new CancellationTokenSource();
        Tell();
        try
        {
            await Task.Run(() => Engine.FetchAsync(model, x => { Progress = x; Tell(); }, stop.Token));
            Set("model", false, model.Id);
            if (!_main.AppWindow.IsVisible) Notice?.Invoke("Ask Grim is ready", $"{model.Name} is on this PC now.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { Log.Error("ask", $"{model.Name} couldn't be downloaded", ex); Problem = ex.Message; }
        finally { (Fetching, _fetch) = (null, null); Tell(); }
    }

    public void StopFetching() => _fetch?.Cancel();

    public void Remove(string id)
    {
        var model = AskEngine.Model(id);
        if (Fetching == model.Id) return;
        try { if (Engine.Running == model) Free(); Engine.Remove(model); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = $"{model.Name} couldn't be removed: {ex.Message}"; }
        Tell();
    }

    public void Set(string key, bool on, string text)
    {
        switch (key)
        {
            case "model" when AskEngine.Models.Any(m => m.Id == text) || (text.StartsWith(AskOllama.Prefix) && _others.Any(m => AskOllama.Prefix + m.Name == text)):
                if (_config.Model != text && Loaded is not null) Free();
                _config.Model = text;
                break;
            case "keep" when int.TryParse(text, out var n) && Keeps.Contains(n): _config.KeepMinutes = n; break;
            case "inGames": _config.InGames = on; if (!on) OnGame(); break;
            case "web": _config.Web = on; break;
            case "learn": _config.Learn = on; break;
            case "think" when text is "never" or "hard" or "always": _config.Think = text; break;
            default: return;
        }
        Save();
        Tell();
    }

    private void Save() { try { File.WriteAllText(_file, JsonSerializer.Serialize(_config)); } catch (Exception ex) { Log.Quiet(ex); } }

    // MARK: Asking

    public async Task AskAsync(string question)
    {
        if (Chat.Busy || question.Trim().Length == 0) return;
        (_used, Problem) = (DateTime.UtcNow, null);
        _idle.Start();
        // Only pages it was led to may be opened: an address can carry words out of this PC.
        foreach (var word in question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) if (Address(word) is { } u) _pages.Add(u);
        await Chat.AskAsync(question);
        _used = DateTime.UtcNow;
        if (!Watched && Chat.Turns.LastOrDefault() is { State: "done" or "failed" } t) Notice?.Invoke(t.State == "done" ? "Ask Grim" : "Ask Grim couldn't answer", t.Problem ?? t.Text);
    }

    public void Clear() { Chat.Clear(); if (Chat.Turns.Count == 0) { _pages.Clear(); _found = []; } }

    private bool Watched => _main.Spotlight.Visible || _main.InFront;

    /// Something has to be allowed and nobody looks.
    private void TellHidden()
    {
        if (Watched || Chat.Turns.LastOrDefault()?.Steps.LastOrDefault(s => s.State == "asks") is not { } step || !_told.Add(step.Id)) return;
        Notice?.Invoke("Ask Grim wants to do something", $"{step.Says}? Click to allow it or not.");
    }

    /// The talk, for the page and for Spotlight.
    public object View() => new
    {
        type = "askChat", ready = Ready, busy = Chat.Busy, starting = Engine.Starting, model = ModelName, web = _config.Web,
        turns = Chat.Turns.Select(t => new
        {
            t.Id, t.Question, t.Text, t.State, t.Problem, t.Good, t.Quick, speed = Math.Round(t.Speed),
            steps = t.Steps.Select(s => new { s.Id, s.Says, s.State, s.Note, links = s.Links.Select(l => new { l.Title, l.Url }) }),
        }),
    };

    // MARK: Doing

    /// Runs on any thread; what Grim does belongs to the window's.
    private Task<AskResult> DoAsync(AskTool tool, JsonObject a, string question, CancellationToken ct)
    {
        var done = new TaskCompletionSource<AskResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_ui.TryEnqueue(async () =>
        {
            try { done.SetResult(await RunAsync(tool.Name, a, question, ct)); }
            catch (OperationCanceledException) { done.TrySetCanceled(CancellationToken.None); }
            catch (Exception ex) { done.TrySetException(ex); }
        })) done.SetCanceled(CancellationToken.None);
        return done.Task;
    }

    private async Task<AskResult> RunAsync(string tool, JsonObject a, string question, CancellationToken ct)
    {
        string T(string key) => AskTools.T(a, key);
        switch (tool)
        {
            case "music": return await MusicAsync(a, ct);
            case "music_bot": return Bot(T("which"), AskTools.B(a, "on"));
            case "shutdown_timer": return Timer(a);
            case "countdown": return Countdown(a);
            case "keep_awake":
                var minutes = AskTools.N(a, "minutes");
                if (minutes > 0) _main.Awake.ForMinutes(minutes); else _main.Awake.Stop();
                return new(minutes > 0 ? $"The PC stays awake until {_main.Awake.Until:HH:mm}." : "The PC may sleep again.");
            case "open_app": return await OpenAsync(T("name"));
            case "find_files": return await FindAsync(T("words"), T("kind"), AskTools.N(a, "days"));
            case "open_file": return Open(AskTools.N(a, "number"), AskTools.B(a, "folder"));
            case "open_grim_page": _main.ShowWindow(); _main.Bridge.Navigate(T("page")); return new("The page is open.");
            case "pc_action":
                var (command, says, _) = AskTools.Actions[T("action")];
                return _main.Spotlight.RunCommand(command) ? new($"Done: {says}.") : AskResult.Wrong("Grim can't do that here.");
            case "pc_status": return new(await Task.Run(Status, ct));
            case "web_search": return await SearchAsync(T("query"), question, ct);
            case "read_page":
                if (Address(T("url")) is not { } url || !_pages.Contains(url)) return AskResult.Wrong("Only pages from the search results, or addresses the user wrote, can be read. Search first.");
                var (title, text) = await _web.ReadAsync(url, question, 6000, ct);
                return new($"{title}\n{text}", Links: [new(title, url)]);
            case "remember": Rules.Remember(T("fact")); return new("It's in learned.md now, where the user can change it.");
            default: return AskResult.Wrong("Grim can't do that.");
        }
    }

    private async Task<AskResult> MusicAsync(JsonObject a, CancellationToken ct)
    {
        if (PageDo is null) return AskResult.Wrong("Grim isn't ready yet.");
        var id = Guid.NewGuid().ToString("N");
        var wait = _waiting[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonNode? said;
        try { PageDo(id, a); said = await wait.Task.WaitAsync(TimeSpan.FromSeconds(12), ct); }
        catch (TimeoutException) { return AskResult.Wrong("The music page didn't answer."); }
        finally { _waiting.Remove(id); }
        // The party's bot has its own words for it, and says what came of them.
        if (said?["command"]?.ToString() is { Length: > 0 } command)
        {
            var reply = await _main.MusicBot.CommandAsync(command).WaitAsync(ct);
            return new(reply.Length > 0 ? reply : "The music bot has it.", reply.StartsWith('⚠'));
        }
        return new(said?["text"]?.ToString() ?? "Done.", said?["failed"]?.GetValue<bool>() ?? false);
    }

    public void OnPageDid(string id, JsonNode? said) { if (_waiting.GetValueOrDefault(id) is { } wait) wait.TrySetResult(said); }

    private AskResult Bot(string which, bool on)
    {
        if (which == "discord")
        {
            if (!_main.DiscordMusic.HasToken) return AskResult.Wrong("The Discord bot isn't set up yet. The Music page does that.");
            if (on) _main.DiscordMusic.Start(); else _ = _main.DiscordMusic.StopAsync();
        }
        else
        {
            if (!_main.MusicBot.Configured) return AskResult.Wrong("The party's music bot isn't set up yet. The Music page does that.");
            if (on) _main.MusicBot.Start(); else _main.MusicBot.Stop();
        }
        return new(on ? "The music bot is starting. That takes a moment." : "The music bot is turning off.");
    }

    private AskResult Timer(JsonObject a)
    {
        var timer = _main.PowerTimer;
        string Left() => $"{PowerTimer.Does(timer.Settings.Action)} at {timer.Due!.Value.LocalDateTime:HH:mm}, in {AskTools.Length(Math.Max(1, (int)Math.Round(timer.Left.TotalMinutes)))}.";
        switch (AskTools.T(a, "do"))
        {
            case "cancel":
                if (!timer.On) return new("No timer was on.");
                timer.Stop();
                return new("The timer is cancelled.");
            case "start":
                var (hours, minutes) = AskTools.Time(a);
                var at = AskTools.T(a, "at");
                var before = timer.Settings.Action;
                timer.Set("action", AskTools.T(a, "action"), 0, false);
                if (timer.Start(at.Length > 0 ? "at" : "after", hours, minutes, at) is not { } problem) return new(Left());
                timer.Set("action", before, 0, false);
                return AskResult.Wrong(problem);
            default: return new(timer.On ? Left() : "No timer is on.");
        }
    }

    private AskResult Countdown(JsonObject a)
    {
        var list = _main.Session.Countdowns;
        if (AskTools.T(a, "do") == "list")
        {
            var soon = list.Events.Select(e => (Title: e["title"]?.ToString() ?? "", At: CountdownMerge.FromStamp(CountdownMerge.Target(e)).LocalDateTime)).Where(e => e.At > DateTime.Now).OrderBy(e => e.At).Take(15).ToList();
            return new(soon.Count == 0 ? "Nothing is coming up." : string.Join("\n", soon.Select(e => $"{e.Title}: {e.At.ToString("ddd d MMM yyyy HH:mm", CultureInfo.InvariantCulture)}")));
        }
        if (!DateTime.TryParseExact(AskTools.T(a, "date"), ["yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return AskResult.Wrong("The date must be like 2027-03-20 or 2027-03-20 18:00.");
        list.Put(new JsonObject { ["title"] = AskTools.T(a, "title"), ["emoji"] = "📅", ["targetDate"] = CountdownMerge.ToStamp(new DateTimeOffset(date)) });
        return new($"“{AskTools.T(a, "title")}” is on the Countdowns page for {date.ToString("dddd d MMMM yyyy HH:mm", CultureInfo.InvariantCulture)}.");
    }

    private async Task<AskResult> OpenAsync(string name)
    {
        // Games by name first: the Start menu often doesn't have them.
        var game = _main.Games.Games.Select(g => (Game: g, Score: SpotlightSearch.Match(g.Name, name))).Where(g => g.Score > 0).OrderByDescending(g => g.Score).FirstOrDefault();
        var mine = _main.MyApps.Categories.All.SelectMany(c => c.Apps).Select(x => (App: x, Score: SpotlightSearch.Match(x.Name, name))).Where(x => x.Score > 0).OrderByDescending(x => x.Score).FirstOrDefault();
        var app = _main.Spotlight.Search.Apps(name, _ => 0).OrderByDescending(i => i.Score).FirstOrDefault();
        var start = app is null ? 0 : SpotlightSearch.Match(app.Title, name);
        if (game.Game is not null && game.Score >= Math.Max(mine.Score, start)) return _main.Games.Play(game.Game) is { } wrong ? AskResult.Wrong(wrong) : new($"{game.Game.Name} is starting.");
        if (mine.App is not null && mine.Score >= start) return await _main.MyApps.OpenAsync(mine.App.Id, false) is { } wrong ? AskResult.Wrong(wrong) : new($"{mine.App.Name} is open.");
        if (app?.Path is null) return AskResult.Wrong($"No app or game called “{name}” is on this PC.");
        Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{app.Path}") { UseShellExecute = true })?.Dispose();
        return new($"{app.Title} is open.");
    }

    private async Task<AskResult> FindAsync(string words, string kind, int days)
    {
        var q = new FileQuery(kind is "" or "any" ? "all" : kind, words, Limit: 10);
        if (days > 0) q = q with { Rule = new FileRule(false, [new("age", "less", $"{days}")]) };
        var list = await _main.Files.ListAsync(q, hidden: false);
        // Small models put words in that aren't in the name; the longest one is most likely the real one.
        if (list.Files.Count == 0 && words.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 1 } some) list = await _main.Files.ListAsync(q with { Text = some.MaxBy(w => w.Length)! }, hidden: false);
        _found = [.. list.Files.Where(f => !f.IsFolder)];
        if (_found.Count == 0) return AskResult.Wrong("No file like that in the folders on the Files page.");
        var text = new StringBuilder(list.Count > _found.Count ? $"{list.Count} files, the newest {_found.Count}:\n" : "");
        for (var i = 0; i < _found.Count; i++)
            text.Append(CultureInfo.InvariantCulture, $"{i + 1}. {_found[i].Name}, in {Path.GetFileName(_found[i].Folder)}, {DateTimeOffset.FromUnixTimeMilliseconds(_found[i].Date).LocalDateTime:d MMM yyyy}, {SpotlightSearch.SizeText(_found[i].Size)}\n");
        return new(text.ToString());
    }

    private AskResult Open(int number, bool folder)
    {
        if (number < 1 || number > _found.Count) return AskResult.Wrong("Find the file first, then use its number.");
        var file = _found[number - 1];
        if (!File.Exists(file.Path)) return AskResult.Wrong($"{file.Name} isn't there any more.");
        // Programs and scripts are only shown: starting one is the user's own click.
        var safe = file.Kind is FileKind.Document or FileKind.Picture or FileKind.Video or FileKind.Audio;
        if (folder || !safe) { MainWindow.ShowInFolder(file.Path); return new($"{file.Name} is shown in its folder."); }
        MainWindow.OpenFile(file.Path);
        return new($"{file.Name} is open.");
    }

    private static string Status()
    {
        var s = SystemMonitor.Read();
        static string Gb(long? b) => $"{(b ?? 0) / 1073741824.0:0.#} GB";
        var t = new StringBuilder();
        if (s.Cpu is { } cpu) t.Append(CultureInfo.InvariantCulture, $"Processor: {cpu:0}% used\n");
        t.Append(CultureInfo.InvariantCulture, $"Memory: {Gb(s.Ram)} of {Gb(s.RamTotal)} used\n");
        if (s.GpuName is not null) t.Append(CultureInfo.InvariantCulture, $"Graphics card: {s.GpuName}, {s.Gpu:0}% used, {s.GpuTemp:0} °C, {Gb(s.Vram)} of {Gb(s.VramTotal)} memory used (this AI itself uses part of it)\n");
        if (s.Uptime is { } up) t.Append(CultureInfo.InvariantCulture, $"On for {up / 3600} hours\n");
        foreach (var d in FileLibrary.Drives()) t.Append($"Drive {d.Name}: {Gb(d.Free)} free of {Gb(d.Total)}\n");
        var most = new Dictionary<string, long>();
        foreach (var p in Process.GetProcesses())
            using (p) try { most[p.ProcessName] = most.GetValueOrDefault(p.ProcessName) + p.WorkingSet64; } catch (Exception ex) { Log.Quiet(ex); }
        t.Append($"Most memory: {string.Join(", ", most.OrderByDescending(m => m.Value).Take(7).Select(m => $"{m.Key} {Gb(m.Value)}"))}");
        return t.ToString();
    }

    private async Task<AskResult> SearchAsync(string words, string question, CancellationToken ct)
    {
        var hits = await _web.SearchAsync(words, ct);
        if (hits.Count == 0) return AskResult.Wrong("Nothing was found.");
        foreach (var h in hits) if (Address(h.Url) is { } u) _pages.Add(u);
        // The first pages are read at once: small models seldom ask for them, and the short texts alone are often old.
        var read = await Task.WhenAll(hits.Take(2).Select(async h =>
        {
            using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
            soon.CancelAfter(TimeSpan.FromSeconds(8));
            try { return (await _web.ReadAsync(h.Url, $"{words} {question}", 1800, soon.Token)).Text; }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Log.Quiet(ex); return ""; }
        }));
        var text = new StringBuilder();
        for (var i = 0; i < Math.Min(6, hits.Count); i++)
        {
            text.Append($"{i + 1}. {hits[i].Title}\n{hits[i].Url}\n{hits[i].About}\n");
            if (i < read.Length && read[i].Length > 0) text.Append($"From the page: {read[i]}\n");
            text.Append('\n');
        }
        return new(text.ToString(), Links: [.. hits.Take(4).Select(h => new AskLink(h.Title, h.Url))]);
    }

    private static string? Address(string text) =>
        Uri.TryCreate(text.Trim('(', ')', ',', '<', '>', '"'), UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u!.AbsoluteUri : null;

    // MARK: Shortcut

    public string? HotkeyError { get; private set; }

    public void SetHotkey(uint modifiers, uint key, string? label)
    {
        var k = _config.Hotkey;
        var old = (k.Modifiers, k.Key, k.Label);
        (k.Modifiers, k.Key, k.Label) = (modifiers, key, key == 0 ? null : label);
        HotkeyError = null;
        if (Register()) Save();
        else
        {
            HotkeyError = Taken(label);
            (k.Modifiers, k.Key, k.Label) = old;
            Register();
        }
        Tell();
    }

    public void Pause(bool paused) { if (paused) Release(); else Register(); }

    private static string Taken(string? label) => $"{label} is already taken (by Grim or another app). Pick another shortcut.";

    private bool Register()
    {
        Release();
        return _config.Hotkey.Key == 0 || (_registered = RegisterHotKey(_hwnd, HotkeyId, _config.Hotkey.Modifiers | ModNoRepeat, _config.Hotkey.Key));
    }

    private void Release() { if (_registered) UnregisterHotKey(_hwnd, HotkeyId); _registered = false; }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData)
    {
        if (msg != WmHotkey || wParam.ToInt32() != HotkeyId) return DefSubclassProc(hwnd, msg, wParam, lParam);
        _ui.TryEnqueue(() => _main.Spotlight.ToggleAsk());
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        GameGuard.Changed -= OnGame;
        Release();
        RemoveWindowSubclass(_hwnd, _proc, SubclassId);
        _idle.Stop();
        _tell.Stop();
        _fetch?.Cancel();
        Chat.Stop();
        // Ollama lets go of it by itself after the minutes that were set; "until Grim quits" is now.
        if (_otherLoaded is { } name && _config.KeepMinutes == 0) try { Task.Run(() => _ollama.FreeAsync(name)).Wait(1500); } catch (AggregateException ex) { Log.Quiet(ex); }
        Engine.Dispose();
        _ollama.Dispose();
        _web.Dispose();
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id, IntPtr refData);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
