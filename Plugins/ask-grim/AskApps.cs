using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Drop;

/// Another app on this PC that lets Ask Grim use some of its tools, such as a video editor.
/// While it's open it keeps a small file in %LOCALAPPDATA%\Grim\Apps, and answers on this PC only. What is in the file: README.md.
public sealed record AskApp(string Name, string About, Uri Address, string Key, IReadOnlyList<string> Words, IReadOnlyList<AskTool> Tools);

public sealed partial class AskApps(string folder) : IDisposable
{
    private const int MostTools = 12, MostFile = 64_000, MostAnswer = 200_000;
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(3) }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = MostAnswer };

    public List<AskApp> All()
    {
        var all = new List<AskApp>();
        try
        {
            if (!Directory.Exists(folder)) return all;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.json").OrderBy(f => f.Name).Take(10))
                try
                {
                    if (file.Length <= MostFile && Read(File.ReadAllText(file.FullName)) is { } app && all.All(a => a.Name != app.Name)) all.Add(app);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) { Log.Warn("ask", $"{file.Name} isn't understood: {ex.Message}"); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Quiet(ex); }
        return all;
    }

    /// Only the apps that a question is about: every tool more makes a small model choose worse.
    public List<AskApp> For(string question, IEnumerable<string> usedBefore)
    {
        var before = usedBefore.ToHashSet();
        return [.. All().Where(a => a.Tools.Any(t => before.Contains(t.Name)) || a.Words.Append(a.Name).Any(w => Regex.IsMatch(question, $@"(?<![\p{{L}}\p{{N}}])(ال|وال|بال|لل)?{Regex.Escape(w)}(s|es)?(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)))).Take(2)];
    }

    /// An app from its file. Null when something in it isn't allowed.
    public static AskApp? Read(string text)
    {
        if (JsonNode.Parse(text) is not JsonObject o) return null;
        string T(JsonNode? n, int most) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? Spaces().Replace(v.ToString(), " ").Trim() is var s && s.Length > most ? s[..most] : s : "";
        var (name, key) = (T(o["name"], 40), T(o["key"], 200));
        // This PC and nothing else: a question may not leave it through here.
        if (name.Length == 0 || key.Length < 16 || !Uri.TryCreate(T(o["address"], 200), UriKind.Absolute, out var at) || at.Scheme != "http" || !IPAddress.TryParse(at.Host.Trim('[', ']'), out var ip) || !IPAddress.IsLoopback(ip)) return null;
        var tools = new List<AskTool>();
        foreach (var t in (o["tools"] as JsonArray ?? []).OfType<JsonObject>().Take(MostTools))
        {
            var (called, about) = (T(t["name"], 50), T(t["about"], 300));
            if (!Called().IsMatch(called) || about.Length == 0 || AskTools.Find(called) is not null || tools.Any(x => x.Name == called)) continue;
            if (Shape(t["with"] as JsonObject ?? [], t["needs"] as JsonArray ?? []) is not { } shape) continue;
            var (says, looks, asks) = (T(t["says"], 80) is { Length: > 0 } s ? s : called.Replace('_', ' '), IsTrue(t["looks"]), IsTrue(t["asks"]));
            tools.Add(new(called, $"{name}: {about}", shape) { Acts = !looks, Asks = _ => asks, App = name, Says = a => $"{name}: {says}{Filled(a)}" });
        }
        return tools.Count == 0 ? null : new(name, T(o["about"], 200), at, key, [.. (o["words"] as JsonArray ?? []).Select(w => T(w, 40)).Where(w => w.Length > 1).Take(40)], tools);
    }

    private static bool IsTrue(JsonNode? n) => n?.GetValueKind() == JsonValueKind.True;
    /// What the AI filled in is shown too: it's what gets allowed.
    private static string Filled(JsonObject a) => a.Count == 0 ? "" : " (" + string.Join(", ", a.Select(x => $"{x.Key.Replace('_', ' ')}: {(x.Value?.ToString() is { Length: > 60 } s ? s[..60] + "…" : x.Value)}")) + ")";

    private static string? Shape(JsonObject with, JsonArray needs)
    {
        var known = new JsonObject();
        foreach (var (key, value) in with.Take(12))
        {
            if (!Called().IsMatch(key) || value is not JsonObject rule || rule["type"]?.ToString() is not ("string" or "integer" or "number" or "boolean") and not null || rule["type"] is null) return null;
            var clean = new JsonObject { ["type"] = rule["type"]!.ToString() };
            if (rule["about"]?.ToString() is { Length: > 0 } about) clean["description"] = about.Length > 200 ? about[..200] : about;
            if (rule["enum"] is JsonArray some)
            {
                if (clean["type"]!.ToString() != "string" || some.Count is 0 or > 40 || some.Any(c => c?.GetValueKind() != JsonValueKind.String)) return null;
                clean["enum"] = some.DeepClone();
            }
            known[key] = clean;
        }
        var must = needs.Select(n => n?.ToString() ?? "").ToList();
        if (must.Any(n => !known.ContainsKey(n))) return null;
        return new JsonObject { ["type"] = "object", ["properties"] = known, ["required"] = new JsonArray([.. must.Select(n => (JsonNode)n)]) }.ToJsonString();
    }

    /// Does one thing in the app. Its file is read again: it has a new address each time it's opened.
    public async Task<AskResult> DoAsync(AskTool tool, JsonObject args, CancellationToken ct)
    {
        if (All().FirstOrDefault(a => a.Name == tool.App) is not { } app) return Closed(tool.App!);
        using var ask = new HttpRequestMessage(HttpMethod.Post, app.Address) { Content = new StringContent(new JsonObject { ["tool"] = tool.Name, ["with"] = args.DeepClone() }.ToJsonString(), Encoding.UTF8, "application/json") };
        ask.Headers.Authorization = new("Bearer", app.Key);
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
        soon.CancelAfter(TimeSpan.FromMinutes(10));                  // an export takes its time
        try
        {
            using var answer = await _http.SendAsync(ask, soon.Token);
            if (!answer.IsSuccessStatusCode) return AskResult.Wrong($"{app.Name} couldn't do it (it answered {(int)answer.StatusCode}).");
            if (JsonNode.Parse(await answer.Content.ReadAsStringAsync(soon.Token)) is not JsonObject said || said["text"]?.ToString() is not { Length: > 0 } text) return AskResult.Wrong($"{app.Name} gave no answer.");
            return new(text, IsTrue(said["failed"])) { Outside = IsTrue(said["outside"]) };
        }
        catch (HttpRequestException ex) { Log.Quiet(ex); return Closed(app.Name); }
        catch (JsonException) { return AskResult.Wrong($"{app.Name} answered in a way that Grim doesn't understand."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return AskResult.Wrong($"{app.Name} took longer than 10 minutes."); }
    }

    private static AskResult Closed(string name) => AskResult.Wrong($"{name} isn't open. The user has to open it first.");

    [GeneratedRegex("^[a-z][a-z0-9_]{1,39}$")] private static partial Regex Called();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    public void Dispose() => _http.Dispose();
}
