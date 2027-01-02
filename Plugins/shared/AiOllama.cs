using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Drop;

/// Where a question goes: Grim's own AI, or a model in Ollama when that has a name.
public sealed record AiRoute(HttpClient Client, string? Ollama = null, bool Thinks = true, string Keep = "10m");

/// Models that are in Ollama already (https://ollama.com), so nothing is downloaded twice. Grim only talks to the Ollama on this PC,
/// and leaves out its cloud models: with those, every question would be sent away.
public sealed class AiOllama : IDisposable
{
    public sealed record Model(string Name, double Gigabytes, bool Tools, bool Thinks);

    public const string Prefix = "ollama:";
    private readonly HttpClient _http;

    public AiOllama(string? address = null)
    {
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(2) })
        { BaseAddress = new Uri(address ?? $"http://127.0.0.1:{Port(Environment.GetEnvironmentVariable("OLLAMA_HOST"))}"), Timeout = Timeout.InfiniteTimeSpan };
        Server = Serve;
    }

    /// The port someone set for Ollama. The address itself is always this PC.
    public static int Port(string? host) => host is not null && host.LastIndexOf(':') is var at and >= 0 && int.TryParse(host[(at + 1)..].TrimEnd('/'), out var port) && port is > 0 and < 65536 ? port : 11434;

    /// What is downloaded there, or null when Ollama isn't running.
    public async Task<List<Model>?> ListAsync()
    {
        try
        {
            using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var all = await _http.GetFromJsonAsync<JsonNode>("/api/tags", soon.Token);
            var models = new List<Model>();
            foreach (var m in (all?["models"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (m["name"]?.ToString() is not { Length: > 0 } name || m["remote_host"]?.ToString() is { Length: > 0 } || m["remote_model"]?.ToString() is { Length: > 0 } || IsCloud(name)) continue;
                JsonArray can;
                try { can = m["capabilities"] as JsonArray ?? await AbilitiesAsync(name, soon.Token); }
                catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or InvalidOperationException) { Log.Quiet(ex); continue; }       // a broken one doesn't hide the others
                bool Can(string what) => can.Any(c => c?.ToString() == what);
                if (!Can("completion")) continue;                                              // only for searching, not for talking
                models.Add(new(name, (m["size"]?.GetValue<double>() ?? 0) / 1e9, Can("tools"), Can("thinking")));
            }
            return models;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            if (ex is not (HttpRequestException or OperationCanceledException)) Log.Warn("ai", $"Ollama answered in a way that isn't understood: {ex.GetType().Name}");
            return null;
        }
    }

    /// How to open it, null when it isn't on this PC. For tests: another way.
    public Func<Func<Task>?> Opener { get; init; } = () => Program() is { } exe ? () => RunAsync(exe) : null;
    /// Checks to wait for the app before its server is started alone. Each takes up to three seconds.
    public int Patience { get; init; } = 5;
    public Action? Server { get; init; }
    private Process? _server;
    private ProcessJob? _job;

    private void Serve()
    {
        if (_server is { HasExited: false } || Program() is not { } exe) return;
        _server?.Dispose();
        _server = Process.Start(new ProcessStartInfo(exe, "serve") { CreateNoWindow = true, UseShellExecute = false });
        if (_server is not null && OperatingSystem.IsWindows()) (_job ??= new ProcessJob()).Add(_server);
    }

    public bool Installed => Opener() is not null;

    /// Opens Ollama when it's closed, and says what it has. Null when that didn't work.
    public async Task<List<Model>?> OpenAsync()
    {
        if (await ListAsync() is { } there) return there;
        if (Opener() is not { } open) return null;
        Log.Info("ai", "Opening Ollama");
        try { await open(); } catch (Exception ex) { Log.Error("ai", "Ollama couldn't be opened", ex); return null; }
        for (var n = 0; n < 24; n++)
        {
            if (await ListAsync() is { } models) return models;
            // Its app is open, but not the part that answers: that one is started without the app, and ends with the add-on.
            if (n == Patience && Server is { } serve)
            {
                Log.Info("ai", "Ollama's app doesn't answer, so its server is started alone");
                try { serve(); } catch (Exception ex) { Log.Error("ai", "Ollama's server couldn't be started", ex); }
            }
            await Task.Delay(500);
        }
        Log.Warn("ai", "Ollama was opened, but doesn't answer");
        return null;
    }

    private static string? Program()
    {
        if (!OperatingSystem.IsWindows()) return null;
        // The folders are read again each time: Grim may have been open since before Ollama was installed.
        var folders = new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama") }
            .Concat(new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine }.SelectMany(t => (Environment.GetEnvironmentVariable("PATH", t) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
        return folders.Where(Path.IsPathFullyQualified).Select(f => Path.Combine(f, "ollama.exe")).FirstOrDefault(File.Exists);
    }

    /// Any command of Ollama opens its app first, without a window, when it's closed.
    private static async Task RunAsync(string exe)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, "list") { CreateNoWindow = true, UseShellExecute = false });
        if (p is null) return;
        using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await p.WaitForExitAsync(soon.Token); } catch (OperationCanceledException) { }
    }

    public static bool IsCloud(string name) => name.EndsWith(":cloud", StringComparison.OrdinalIgnoreCase) || name.EndsWith("-cloud", StringComparison.OrdinalIgnoreCase);

    /// Older versions of Ollama tell it for one model at a time.
    private async Task<JsonArray> AbilitiesAsync(string name, CancellationToken ct)
    {
        using var answer = await _http.PostAsJsonAsync("/api/show", new { model = name }, ct);
        return (await answer.Content.ReadFromJsonAsync<JsonNode>(ct))?["capabilities"] as JsonArray ?? [];
    }

    /// The one to start with when nothing was chosen: able to use tools, and the largest that leaves room on the graphics card.
    public static Model? Best(IEnumerable<Model> models, double room) => models.Where(m => m.Tools && m.Gigabytes < room * .8).MaxBy(m => m.Gigabytes);

    public AiRoute Route(Model m, int keepMinutes) => new(_http, m.Name, m.Thinks, keepMinutes > 0 ? $"{keepMinutes}m" : "-1m");

    /// Loads the model ahead, or lets go of it.
    public async Task LoadAsync(string name, int keepMinutes, CancellationToken ct) => await SetAsync(name, keepMinutes > 0 ? $"{keepMinutes}m" : "-1m", ct);
    public async Task FreeAsync(string name) { try { using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await SetAsync(name, "0s", soon.Token); } catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { Log.Quiet(ex); } }

    private async Task SetAsync(string name, string keep, CancellationToken ct)
    {
        using var answer = await _http.PostAsJsonAsync("/api/generate", new { model = name, keep_alive = keep, stream = false, options = new { num_ctx = AiEngine.Context } }, ct);
        answer.EnsureSuccessStatusCode();
    }

    /// The same talk in Ollama's own form. (Its OpenAI form can't set how much of the talk is kept, which is too little by default.)
    public static JsonObject Body(JsonObject ask, AiRoute to, bool think)
    {
        var names = new Dictionary<string, string>();
        var messages = new JsonArray();
        foreach (var m in ((JsonArray)ask["messages"]!).OfType<JsonObject>())
        {
            var copy = new JsonObject { ["role"] = m["role"]!.ToString(), ["content"] = m["content"]?.ToString() ?? "" };
            if (m["tool_calls"] is JsonArray calls)
                copy["tool_calls"] = new JsonArray([.. calls.OfType<JsonObject>().Select(c =>
                {
                    var (id, name) = (c["id"]!.ToString(), c["function"]!["name"]!.ToString());
                    names[id] = name;
                    JsonNode args;
                    try { args = JsonNode.Parse(c["function"]!["arguments"]!.ToString()) as JsonObject ?? []; } catch (System.Text.Json.JsonException) { args = new JsonObject(); }
                    return (JsonNode)new JsonObject { ["id"] = id, ["function"] = new JsonObject { ["name"] = name, ["arguments"] = args } };
                })]);
            if (m["tool_call_id"]?.ToString() is { } of) { copy["tool_call_id"] = of; copy["tool_name"] = names.GetValueOrDefault(of, ""); }
            messages.Add(copy);
        }
        var body = new JsonObject
        {
            ["model"] = to.Ollama, ["messages"] = messages, ["stream"] = true, ["think"] = think && to.Thinks, ["keep_alive"] = to.Keep, ["truncate"] = false,
            ["options"] = new JsonObject
            {
                ["num_ctx"] = AiEngine.Context, ["num_predict"] = ask["max_tokens"]!.DeepClone(), ["temperature"] = ask["temperature"]!.DeepClone(),
                ["top_p"] = ask["top_p"]!.DeepClone(), ["top_k"] = ask["top_k"]!.DeepClone(),
            },
        };
        if (ask["tools"] is { } tools) body["tools"] = tools.DeepClone();
        return body;
    }

    /// One line of Ollama's answer, as Grim's own AI would have said it.
    public static JsonObject? Line(string line, ref int calls)
    {
        if (JsonNode.Parse(line) is not JsonObject said) return null;
        if (said["error"] is { } error) return new() { ["error"] = error.DeepClone() };
        var delta = new JsonObject { ["content"] = said["message"]?["content"]?.ToString() };
        if (said["message"]?["tool_calls"] is JsonArray { Count: > 0 } some)
        {
            var all = new JsonArray();
            foreach (var c in some.OfType<JsonObject>())
                all.Add(new JsonObject { ["index"] = calls++, ["id"] = c["id"]?.ToString(), ["function"] = new JsonObject { ["name"] = c["function"]?["name"]?.ToString(), ["arguments"] = (c["function"]?["arguments"] ?? new JsonObject()).ToJsonString() } });
            delta["tool_calls"] = all;
        }
        var part = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta, ["finish_reason"] = said["done_reason"]?.ToString() }) };
        if (said["eval_count"] is JsonValue n && said["eval_duration"] is JsonValue t && t.TryGetValue<double>(out var ns) && ns > 0 && n.TryGetValue<double>(out var count))
            part["timings"] = new JsonObject { ["predicted_per_second"] = count / ns * 1e9 };
        return part;
    }

    public void Dispose() { _http.Dispose(); _job?.Dispose(); _server?.Dispose(); }
}
