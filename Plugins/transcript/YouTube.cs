using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Drop;

/// Asks YouTube for the captions a video already has. It has no open way to do that, so the ways its own apps and its page use are tried in turn,
/// and the next one is tried too when one has captions but hands over no words. Only the video's id leaves this PC, and only to YouTube.
public sealed partial class YouTube : IDisposable
{
    public sealed record Track(string Id, string Language, string Name, bool Auto, string Url);
    public sealed record Video(string Id, string Title, string Author, double Length, List<Track> Tracks);
    public sealed record Answer(Video Video, Track Track, List<Line> Lines);

    private const string Browser = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36";
    private static readonly (string Name, string Version, string Agent)[] Apps =
    [
        ("ANDROID", "20.10.38", "com.google.android.youtube/20.10.38 (Linux; U; Android 11) gzip"),
        ("IOS", "20.10.4", "com.google.ios.youtube/20.10.4 (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X;)"),
        ("MWEB", "2.20260101.01.00", Browser),
    ];

    private readonly HttpClient _http;

    /// For tests: another YouTube.
    public YouTube(HttpMessageHandler? instead = null)
    {
        _http = new(instead ?? new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(8) }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 30_000_000 };
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
    }

    /// The id in an address of a video, or what was typed when it is one.
    public static string? VideoId(string typed)
    {
        var text = typed.Trim().Trim('"', '<', '>');
        if (Id().IsMatch(text)) return text;
        return Address().Match(text) is { Success: true } m ? m.Groups[1].Value : null;
    }

    /// wanted: a track's id, or languages in the order they're liked.
    public async Task<Answer> ReadAsync(string id, string? trackId, string? language, CancellationToken ct)
    {
        var (answered, none, empty, reason) = (false, false, false, "");
        foreach (var way in Apps.Select(a => (Func<Task<JsonNode?>>)(() => AppAsync(a.Name, a.Version, a.Agent, id, ct))).Append(() => PageAsync(id, ct)))
        {
            try
            {
                var said = await way();
                answered = true;
                if (said is null) continue;
                var status = Text(said["playabilityStatus"]?["status"]);
                if (Open(id, said) is not { Tracks.Count: > 0 } video)
                {
                    if (status is "OK") none = true;
                    else if (reason == "" || status is not "LOGIN_REQUIRED") reason = status is "LOGIN_REQUIRED" ? "signin" : Text(said["playabilityStatus"]?["reason"]);
                    continue;
                }
                var track = Choose(video.Tracks, trackId, language);
                if (await LinesAsync(track, ct) is { Count: > 0 } lines) return new(video, track, lines);
                empty = true;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or XmlException or InvalidOperationException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                Log.Warn("transcript", $"One way to YouTube failed: {ex.GetType().Name}");
            }
        }
        throw new TranscriptProblem(empty ? "YouTube has captions for this video but didn't hand over the words. Try again in a while, or open a subtitle file."
            : none ? "This video has no captions."
            : reason == "signin" ? "YouTube wants a sign-in for this video, so its captions can't be read here."
            : reason != "" ? $"YouTube says: {reason}"
            : answered ? "YouTube answered in a way this add-on doesn't know. Try again in a while."
            : "YouTube couldn't be reached. Check the internet and try again.");
    }

    /// The one that was asked for, the language chosen the last time, and else the language that's spoken. Made by a person goes before automatic.
    public static Track Choose(List<Track> tracks, string? id, string? language)
    {
        var spoken = tracks.Find(t => t.Auto)?.Language;
        Track? In(string? wanted) => wanted is null ? null : tracks.Where(t => Same(t.Language, wanted)).OrderBy(t => t.Auto).FirstOrDefault();
        return tracks.Find(t => t.Id == id) ?? In(language) ?? In(spoken) ?? In("en") ?? tracks[0];
    }
    private static bool Same(string a, string b) => a.Split('-')[0].Equals(b.Split('-')[0], StringComparison.OrdinalIgnoreCase);

    // MARK: Asking

    private async Task<JsonNode?> AppAsync(string name, string version, string agent, string id, CancellationToken ct)
    {
        var client = new JsonObject { ["clientName"] = name, ["clientVersion"] = version, ["hl"] = "en" };
        if (name == "ANDROID") client["androidSdkVersion"] = 30;
        if (name == "IOS") { client["deviceMake"] = "Apple"; client["deviceModel"] = "iPhone16,2"; }
        var body = new JsonObject { ["context"] = new JsonObject { ["client"] = client }, ["videoId"] = id, ["contentCheckOk"] = true, ["racyCheckOk"] = true };
        using var ask = new HttpRequestMessage(HttpMethod.Post, "https://www.youtube.com/youtubei/v1/player?prettyPrint=false") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        return JsonNode.Parse(await GetAsync(ask, agent, ct));
    }

    private async Task<JsonNode?> PageAsync(string id, CancellationToken ct)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Get, $"https://www.youtube.com/watch?v={id}&hl=en");
        ask.Headers.TryAddWithoutValidation("Cookie", "SOCS=CAI");      // without it, Europe gets the question about cookies in place of the video
        var html = await GetAsync(ask, Browser, ct);
        return Player().Match(html) is { Success: true } m ? First(html.AsSpan(m.Index + m.Length)) : null;
    }

    /// The JSON that a text begins with, whatever follows it.
    private static JsonNode? First(ReadOnlySpan<char> text)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text.ToArray()));
        return JsonNode.Parse(ref reader);
    }

    private async Task<string> GetAsync(HttpRequestMessage ask, string agent, CancellationToken ct)
    {
        ask.Headers.TryAddWithoutValidation("User-Agent", agent);
        using var answer = await _http.SendAsync(ask, ct);
        answer.EnsureSuccessStatusCode();
        return await answer.Content.ReadAsStringAsync(ct);
    }

    /// A word of YouTube's answer: plain, or one of the two ways it writes what people read.
    private static string Text(JsonNode? node) => node switch
    {
        JsonObject o when o["runs"] is JsonArray runs => string.Concat(runs.Select(r => r?["text"]?.ToString())),
        JsonObject o => o["simpleText"]?.ToString() ?? "",
        JsonValue v => v.ToString(),
        _ => "",
    };

    private static Video Open(string id, JsonNode said)
    {
        var tracks = new List<Track>();
        foreach (var t in said["captions"]?["playerCaptionsTracklistRenderer"]?["captionTracks"] as JsonArray ?? [])
        {
            if (Text(t?["baseUrl"]) is not { Length: > 0 } url || !Uri.TryCreate(url, UriKind.Absolute, out var at) || at.Scheme != "https" || !(at.Host == "youtube.com" || at.Host.EndsWith(".youtube.com"))) continue;
            var (language, auto) = (Text(t!["languageCode"]), Text(t["kind"]) == "asr");
            var track = $"{language}{(auto ? ".auto" : "")}";
            if (tracks.Exists(x => x.Id == track)) track += $".{tracks.Count}";
            var name = Text(t["name"]).Replace(" (auto-generated)", "");
            tracks.Add(new(track, language, name == "" ? language : name, auto, url));
        }
        var about = said["videoDetails"];
        return new(id, Text(about?["title"]) is { Length: > 0 } title ? title : "YouTube video", Text(about?["author"]), double.TryParse(Text(about?["lengthSeconds"]), CultureInfo.InvariantCulture, out var s) ? s : 0, tracks);
    }

    // MARK: The words

    private async Task<List<Line>> LinesAsync(Track track, CancellationToken ct)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Get, Format().Replace(track.Url, "") + "&fmt=json3");
        var text = (await GetAsync(ask, Browser, ct)).TrimStart();
        return text == "" ? [] : Join(text[0] == '{' ? FromJson(text) : FromXml(text));
    }

    private static List<Line> FromJson(string text) => [.. (JsonNode.Parse(text)?["events"] as JsonArray ?? []).Select(e =>
    {
        double N(string key) => double.TryParse(e?[key]?.ToString(), CultureInfo.InvariantCulture, out var ms) ? ms / 1000 : 0;
        return new Line(N("tStartMs"), N("tStartMs") + N("dDurationMs"), CaptionFile.Plain(string.Concat((e?["segs"] as JsonArray ?? []).Select(s => s?["utf8"]?.ToString()))));
    }).Where(l => l.Text.Length > 0)];

    /// The older ways: <text start="1.5" dur="2"> in seconds, and <p t="1500" d="2000"> in thousandths.
    private static List<Line> FromXml(string text) => [.. XDocument.Parse(text).Descendants().Where(x => x.Name.LocalName is "text" or "p").Select(x =>
    {
        double N(string key) => double.TryParse(x.Attribute(key)?.Value, CultureInfo.InvariantCulture, out var n) ? n : 0;
        var (start, length) = x.Name.LocalName == "p" ? (N("t") / 1000, N("d") / 1000) : (N("start"), N("dur"));
        return new Line(start, start + length, CaptionFile.Plain(WebUtility.HtmlDecode(x.Value)));
    }).Where(l => l.Text.Length > 0)];

    /// Automatic captions come in scraps of a few words. Put together they can be read: up to the end of a sentence, a pause, 18 words or 8 seconds.
    public static List<Line> Join(List<Line> scraps)
    {
        var all = CaptionFile.Neat(scraps);
        int Words(string text) => text.Count(c => c == ' ') + 1;
        if (all.Count < 4 || all.Average(l => Words(l.Text)) >= 7) return all;
        var made = new List<Line>();
        foreach (var l in all)
        {
            if (made.Count > 0 && made[^1] is var was && !".!?؟。".Contains(was.Text[^1]) && Words(was.Text) + Words(l.Text) <= 18 && l.End - was.Start <= 8 && l.Start - was.End <= 1.2)
                made[^1] = new(was.Start, l.End, $"{was.Text} {l.Text}");
            else made.Add(l);
        }
        return made;
    }

    public void Dispose() => _http.Dispose();

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")] private static partial Regex Id();
    [GeneratedRegex(@"^(?:https?://)?(?:(?:www\.|m\.|music\.)?youtube(?:-nocookie)?\.com/(?:watch/?\?(?:[^#\s]*&)?v=|embed/|shorts/|live/|v/)|youtu\.be/)([A-Za-z0-9_-]{11})(?![A-Za-z0-9_-])", RegexOptions.IgnoreCase)] private static partial Regex Address();
    [GeneratedRegex(@"ytInitialPlayerResponse\s*=\s*(?=\{)")] private static partial Regex Player();
    [GeneratedRegex(@"&fmt=[^&]*")] private static partial Regex Format();
}
