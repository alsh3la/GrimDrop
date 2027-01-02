using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GrimPlugins;

namespace Drop;

/// The AI on this PC, for every add-on that wants one: which model, getting it, and when it's in the memory. The choice and the downloads are
/// shared by the add-ons (a folder they have together). Everything but the work itself happens in Grim's own thread.
public sealed class LocalAi : IDisposable
{
    public sealed class Config
    {
        public string Model { get; set; } = AiEngine.Models[0].Id;
        public int KeepMinutes { get; set; } = 10;        // stays in the memory this long after the last answer; 0: until Grim quits
        public bool InGames { get; set; }
    }

    public static readonly int[] Keeps = [2, 10, 30, 0];

    private readonly IGrim _grim;
    private readonly string _file;
    private readonly Timer _idle;
    private readonly AiOllama _ollama;
    private Config _config = new();
    private CancellationTokenSource? _fetch;
    private DateTime _used = DateTime.UtcNow;
    private int _working;
    private string? _otherLoaded;

    public LocalAi(IGrim grim, AiOllama? ollama = null)
    {
        _grim = grim;
        _ollama = ollama ?? new();
        var folder = grim.Shared("ai");
        Directory.CreateDirectory(folder);
        _file = Path.Combine(folder, "ai.json");
        Read();
        Engine = new(folder);
        Engine.Changed += Tell;
        grim.GameChanged += OnGame;
        _idle = new(_ => grim.Run(Rest), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20));
    }

    public event Action? Changed;
    /// It leaves the memory although something may still be asked: whoever waits for it stops.
    public event Action? Freeing;

    public AiEngine Engine { get; }
    public IReadOnlyList<AiOllama.Model> Others { get; private set; } = [];
    /// Ollama: "looking", "opening", "on", "closed" (on this PC, but it doesn't answer) or "none".
    public string Place { get; private set; } = "looking";
    private bool _looking;
    /// The graphics card's whole memory in GB; 0 when it can't be read.
    public double Room { get; private set; }
    public string? Fetching { get; private set; }
    public double Progress { get; private set; }
    public string? Problem { get; set; }

    private AiModel Model => AiEngine.Model(_config.Model);
    private string? Other => _config.Model.StartsWith(AiOllama.Prefix) ? _config.Model[AiOllama.Prefix.Length..] : null;
    public bool Ready => Other is { } name ? Others.Any(m => m.Name == name) : Engine.Here(Model);
    public string ModelName => Other ?? Model.Name;
    public string? Loaded => Engine.Running?.Id ?? (_otherLoaded is { } name ? AiOllama.Prefix + name : null);
    private bool Paused => _grim.GameRunning && !_config.InGames;

    private void Tell() => _grim.Run(() => Changed?.Invoke());
    private void Read() { try { if (File.Exists(_file)) _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(_file)) ?? new(); } catch (Exception ex) { Log.Quiet(ex); } }
    private void Save() { try { File.WriteAllText(_file, JsonSerializer.Serialize(_config)); } catch (Exception ex) { Log.Quiet(ex); } }

    /// For the page: what there is, and what is chosen.
    public object View() => new
    {
        model = _config.Model, name = ModelName, ready = Ready, loaded = Loaded, fetching = Fetching, progress = Math.Round(Progress, 3), problem = Problem, place = Place, keep = _config.KeepMinutes, _config.InGames,
        models = AiEngine.Models.Select(m => new { m.Id, m.Name, m.About, m.Gigabytes, m.Memory, here = Engine.Here(m), begun = Engine.Begun(m), other = Others.FirstOrDefault(o => o.Name == m.InOllama)?.Name }),
        ollama = Others.Select(m => new { id = AiOllama.Prefix + m.Name, m.Name, gigabytes = Math.Round(m.Gigabytes, 1), m.Tools, tooBig = Room > 0 && m.Gigabytes > Room * .9 }),
    };

    /// Looks what Ollama has. When nothing was downloaded for Grim yet, one of those is used.
    /// Ollama is opened for it when there's no other AI to use, or when that was asked for.
    public async Task LookAsync(bool open = false)
    {
        if (_looking) return;
        _looking = true;
        try { await LookNowAsync(open); } finally { _looking = false; }
    }

    private async Task LookNowAsync(bool open)
    {
        Read();                                                                                // another add-on may have chosen
        try { if (Room == 0) Room = double.TryParse((await _grim.DoAsync("graphics_memory", [])).Text, CultureInfo.InvariantCulture, out var gb) ? gb : 0; }
        catch (Exception ex) { Log.Quiet(ex); }
        var found = await Task.Run(_ollama.ListAsync);
        if (found is null && _ollama.Installed && (open || Other is not null || (!Ready && Fetching is null)))
        {
            _grim.Run(() => { Place = "opening"; Changed?.Invoke(); });
            found = await Task.Run(_ollama.OpenAsync);
        }
        var place = found is not null ? "on" : _ollama.Installed ? "closed" : "none";
        var others = found ?? [];
        _grim.Run(() =>
        {
            (Others, Place) = (others, place);
            if (!Ready && Fetching is null && Engine.Begun(Model) == 0 && AiOllama.Best(others, Room > 0 ? Room : 10) is { } best) Set("model", false, AiOllama.Prefix + best.Name);
            Changed?.Invoke();
        });
    }

    /// The way to the model, which is loaded first when it isn't.
    public async Task<AiRoute> RouteAsync(CancellationToken ct)
    {
        if (Other is null && !Ready) throw new InvalidOperationException("Choose an AI first.");
        if (Paused) throw new InvalidOperationException("A game is running, so the graphics memory is left to it. Ask again after it, or let the AI work while a game runs.");
        if (Other is { } other)
        {
            if (await _ollama.OpenAsync() is not { } all) throw new InvalidOperationException("Ollama isn't running. Open it, then ask again.");
            if (all.FirstOrDefault(m => m.Name == other) is not { } model) throw new InvalidOperationException($"{other} isn't in Ollama any more. Choose another model.");
            _otherLoaded = other;
            return _ollama.Route(model, _config.KeepMinutes);
        }
        return new(await Engine.StartAsync(Model, ct));
    }

    /// One question with one whole answer, without thinking first: for work that Grim checks itself.
    public async Task<string> SayAsync(string system, string user, int most, CancellationToken ct)
    {
        using var _ = Use();
        var route = await RouteAsync(ct);
        var body = new JsonObject
        {
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = user }),
            ["max_tokens"] = most, ["temperature"] = .2, ["top_p"] = .9, ["top_k"] = 20, ["min_p"] = 0, ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
        };
        if (route.Ollama is not null) body = AiOllama.Body(body, route, false);
        body["stream"] = false;
        using var answer = await route.Client.PostAsJsonAsync(route.Ollama is null ? "/v1/chat/completions" : "/api/chat", body, ct);
        if (!answer.IsSuccessStatusCode) throw new InvalidOperationException($"The AI didn't answer ({(int)answer.StatusCode}). Try again.");
        var said = JsonNode.Parse(await answer.Content.ReadAsStringAsync(ct));
        return (route.Ollama is null ? said?["choices"]?[0]?["message"]?["content"] : said?["message"]?["content"])?.ToString() ?? "";
    }

    /// It stays in the memory while something works with it, and some minutes after.
    public IDisposable Use()
    {
        Interlocked.Increment(ref _working);
        return new Using(() => { _used = DateTime.UtcNow; Interlocked.Decrement(ref _working); });
    }
    private sealed class Using(Action end) : IDisposable { private Action? _end = end; public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke(); }

    /// Loads it while the question is still being typed.
    public async void Warm()
    {
        _used = DateTime.UtcNow;
        if (!Ready || Paused || Loaded is not null || Engine.Starting) return;
        try
        {
            if (Other is not { } other) { await Task.Run(() => Engine.StartAsync(Model, CancellationToken.None)); return; }
            _otherLoaded = other;
            await _ollama.LoadAsync(other, _config.KeepMinutes, CancellationToken.None);
        }
        catch (Exception ex) { _otherLoaded = null; Log.Warn("ai", $"Couldn't load ahead: {ex.Message}"); }
    }

    private void Rest()
    {
        if (_working > 0 || Engine.Starting) { _used = DateTime.UtcNow; return; }
        if (Loaded is not null && _config.KeepMinutes > 0 && DateTime.UtcNow - _used > TimeSpan.FromMinutes(_config.KeepMinutes)) Free();
    }

    public void Free()
    {
        Freeing?.Invoke();
        Engine.Stop();
        if (_otherLoaded is { } name) { _otherLoaded = null; _ = _ollama.FreeAsync(name); Tell(); }
    }

    private void OnGame() => _grim.Run(() => { if (Paused && (Loaded is not null || Engine.Starting)) Free(); });

    /// The page's buttons. False when it isn't one of them.
    public async Task<bool> OnMessageAsync(string what, JsonObject data)
    {
        string T(string key) => data[key]?.ToString() ?? "";
        switch (what)
        {
            case "aiLook": await LookAsync(open: true); return true;
            case "aiFetch": await FetchAsync(T("id")); return true;
            case "aiFetchStop": _fetch?.Cancel(); return true;
            case "aiRemove": Remove(T("id")); return true;
            case "aiFree": Free(); return true;
            case "aiSet": Set(T("key"), T("on") == "true", T("text")); return true;
            case "aiWarm": Warm(); return true;
            default: return false;
        }
    }

    private async Task FetchAsync(string id)
    {
        if (Fetching is not null) return;
        var model = AiEngine.Model(id);
        (Fetching, Progress, Problem) = (model.Id, Engine.Begun(model), null);
        var stop = _fetch = new CancellationTokenSource();
        Tell();
        string? problem = null;
        try { await Task.Run(() => Engine.FetchAsync(model, x => { Progress = x; Tell(); }, stop.Token)); }
        catch (Exception) when (stop.IsCancellationRequested) { problem = ""; }
        catch (Exception ex) { Log.Error("ai", $"{model.Name} couldn't be downloaded", ex); problem = ex.Message; }
        _grim.Run(() =>
        {
            (Fetching, _fetch) = (null, null);
            if (problem is null) { Set("model", false, model.Id); if (!_grim.Watched) _grim.Notice("The AI is ready", $"{model.Name} is on this PC now."); }
            else if (problem.Length > 0) Problem = problem;
            Changed?.Invoke();
        });
    }

    private void Remove(string id)
    {
        var model = AiEngine.Model(id);
        if (Fetching == model.Id) return;
        try { if (Engine.Running == model) Free(); Engine.Remove(model); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = $"{model.Name} couldn't be removed: {ex.Message}"; }
        Tell();
    }

    private void Set(string key, bool on, string text)
    {
        switch (key)
        {
            case "model" when AiEngine.Models.Any(m => m.Id == text) || (text.StartsWith(AiOllama.Prefix) && Others.Any(m => AiOllama.Prefix + m.Name == text)):
                if (_config.Model != text && Loaded is not null) Free();
                _config.Model = text;
                break;
            case "keep" when int.TryParse(text, out var n) && Keeps.Contains(n): _config.KeepMinutes = n; break;
            case "inGames": _config.InGames = on; if (!on) OnGame(); break;
            default: return;
        }
        Save();
        Tell();
    }

    public void Dispose()
    {
        _grim.GameChanged -= OnGame;
        _idle.Dispose();
        _fetch?.Cancel();
        Freeing?.Invoke();
        // Nobody needs it after this, so Ollama doesn't keep it either.
        if (_otherLoaded is { } name) try { Task.Run(() => _ollama.FreeAsync(name)).Wait(1500); } catch (AggregateException ex) { Log.Quiet(ex); }
        Engine.Dispose();
        _ollama.Dispose();
    }
}
