using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Drop;

/// Where a question goes: Grim's own AI, or a model in Ollama when that has a name.
public sealed record AskRoute(HttpClient Client, string? Ollama = null, bool Thinks = true, string Keep = "10m");

/// Models that are in Ollama already (https://ollama.com), so nothing is downloaded twice. Grim only talks to the Ollama on this PC,
/// and leaves out its cloud models: with those, every question would be sent away.
public sealed class AskOllama : IDisposable
{
    public sealed record Model(string Name, double Gigabytes, bool Tools, bool Thinks);

    public const string Prefix = "ollama:";
    private readonly HttpClient _http;

    public AskOllama(string? address = null)
    {
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(2) })
        { BaseAddress = new Uri(address ?? $"http://127.0.0.1:{Port(Environment.GetEnvironmentVariable("OLLAMA_HOST"))}"), Timeout = Timeout.InfiniteTimeSpan };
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
                var can = m["capabilities"] as JsonArray ?? await AbilitiesAsync(name, soon.Token);
                bool Can(string what) => can.Any(c => c?.ToString() == what);
                if (!Can("completion")) continue;                                              // only for searching, not for talking
                models.Add(new(name, (m["size"]?.GetValue<double>() ?? 0) / 1e9, Can("tools"), Can("thinking")));
            }
            return models;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException) { return null; }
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

    public AskRoute Route(Model m, int keepMinutes) => new(_http, m.Name, m.Thinks, keepMinutes > 0 ? $"{keepMinutes}m" : "-1m");

    /// Loads the model ahead, or lets go of it.
    public async Task LoadAsync(string name, int keepMinutes, CancellationToken ct) => await SetAsync(name, keepMinutes > 0 ? $"{keepMinutes}m" : "-1m", ct);
    public async Task FreeAsync(string name) { try { using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await SetAsync(name, "0s", soon.Token); } catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { Log.Quiet(ex); } }

    private async Task SetAsync(string name, string keep, CancellationToken ct)
    {
        using var answer = await _http.PostAsJsonAsync("/api/generate", new { model = name, keep_alive = keep, stream = false, options = new { num_ctx = AskEngine.Context } }, ct);
        answer.EnsureSuccessStatusCode();
    }

    /// The same talk in Ollama's own form. (Its OpenAI form can't set how much of the talk is kept, which is too little by default.)
    public static JsonObject Body(JsonObject ask, AskRoute to, bool think)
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
                ["num_ctx"] = AskEngine.Context, ["num_predict"] = ask["max_tokens"]!.DeepClone(), ["temperature"] = ask["temperature"]!.DeepClone(),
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

    public void Dispose() => _http.Dispose();
}
