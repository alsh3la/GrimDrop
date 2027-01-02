using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Drop;
using GrimPlugins;

if (args is ["real", var address])
{
    using var real = new YouTube();
    Log.To = (text, _) => Console.WriteLine(text);
    try { var a = await real.ReadAsync(YouTube.VideoId(address)!, null, null, default); Console.WriteLine($"{a.Video.Title} ({a.Track.Name}): {a.Lines.Count} lines\n{CaptionFile.Write("txt", [.. a.Lines.Take(8)], true)}"); return 0; }
    catch (TranscriptProblem ex) { Console.WriteLine(ex.Message); return 1; }
}

var (good, bad) = (0, 0);
void Check(string what, bool ok, object? got = null) { if (ok) good++; else { bad++; Console.WriteLine($"WRONG {what}   got: {got}"); } }
string Show(IEnumerable<Line> lines) => string.Join(" | ", lines.Select(l => $"{l.Start:0.##}-{l.End:0.##} {l.Text}"));

// MARK: Files

var (srt, timed) = CaptionFile.Read("\uFEFF1\r\n00:00:01,500 --> 00:00:03,000\r\n<i>مرحبا</i> {\\an8}hi\r\nsecond row\r\n\r\n2\r\n01:00:04,000 --> 01:00:05,000\r\n5 < 6 &amp; 7\r\n");
Check("srt", timed && Show(srt) == "1.5-3 مرحبا hi second row | 3604-3605 5 < 6 & 7", Show(srt));
Check("vtt", Show(CaptionFile.Read("WEBVTT\n\nNOTE 1:2\nx\n\ncue\n00:01.000 --> 00:02.000 align:start\n<c.yellow>hel<00:00:01.500>lo</c>\n").Lines) == "1-2 hello");
Check("sbv", Show(CaptionFile.Read("0:00:01.000,0:00:03.000\nhello there\n\n0:00:04.000,0:00:06.000\nsecond\n").Lines) == "1-3 hello there | 4-6 second", Show(CaptionFile.Read("0:00:01.000,0:00:03.000\nhello there\n\n0:00:04.000,0:00:06.000\nsecond\n").Lines));
Check("text with times", CaptionFile.Read("1:02 hi\n[1:05] yo\n1:00:00\nabove\n") is { Timed: true } t1 && Show(t1.Lines) == "62-65 hi | 65-70 yo | 3600-3605 above");
Check("plain text has no times", CaptionFile.Read("One line.\n\nAt 5:30 we left\n") is { Timed: false, Lines.Count: 2 });
Check("nothing in it", CaptionFile.Read("").Lines.Count == 0 && CaptionFile.Read("1\n00:00:01,000 --> 00:00:02,000\n\n").Lines is { Count: <= 2 });
Check("a line ends before the next", Show(CaptionFile.Neat([new(4, 9, "b"), new(1, 7, "a")])) == "1-4 a | 4-9 b");
Encoding Old(int page) => CodePagesEncodingProvider.Instance.GetEncoding(page)!;
Check("an older Arabic file", CaptionFile.Decode(Old(1256).GetBytes("مرحبا بكم hi")) == "مرحبا بكم hi");
Check("an older Western file", CaptionFile.Decode(Old(1252).GetBytes("café déjà vu")) == "café déjà vu");
Check("UTF-8 and UTF-16", CaptionFile.Decode("مرحبا é"u8.ToArray()) == "مرحبا é" && CaptionFile.Decode([0xFF, 0xFE, .. Encoding.Unicode.GetBytes("مرحبا")]) == "مرحبا");
foreach (var type in new[] { "srt", "vtt" }) Check($"{type}: what is written is read back", Show(CaptionFile.Read(CaptionFile.Write(type, srt, true)).Lines) == Show(srt), CaptionFile.Write(type, srt, true));
Check("srt as players want it", CaptionFile.Write("srt", srt, true).StartsWith("1\n00:00:01,500 --> 00:00:03,000\n") && CaptionFile.Write("vtt", srt, true).StartsWith("WEBVTT\n\n00:00:01.500 --> "));
Check("text with and without times", CaptionFile.Write("txt", srt, true).Contains("1:00:04  5 < 6") && CaptionFile.Write("txt", srt, false).StartsWith("مرحبا"));

// MARK: Addresses

const string Id = "dQw4w9WgXcQ";
foreach (var x in new[] { Id, $"https://www.youtube.com/watch?v={Id}&t=3", $"https://youtu.be/{Id}?si=x", $"m.youtube.com/watch?app=desktop&v={Id}", $"https://youtube.com/shorts/{Id}", $"https://www.youtube.com/live/{Id}?feature=share", $" https://music.youtube.com/watch?v={Id} " })
    Check(x, YouTube.VideoId(x) == Id, YouTube.VideoId(x));
foreach (var x in new[] { "", "hello", "https://example.com/watch?v=" + Id, "https://notyoutube.com/watch?v=" + Id, "https://www.youtube.com/@someone", $"https://youtu.be/{Id}x" }) Check($"not a video: {x}", YouTube.VideoId(x) is null, YouTube.VideoId(x));

// MARK: YouTube

var site = new Fake();
async Task<(YouTube.Answer? Said, string Problem)> Ask(string? track = null, string? language = null)
{
    site.Asked.Clear();
    using var tube = new YouTube(site);
    try { return (await tube.ReadAsync(Id, track, language, default), ""); } catch (TranscriptProblem ex) { return (null, ex.Message); }
}
site.App = _ => Fake.Video();
var (said, problem) = await Ask();
Check("the words", said is { Video: { Title: "A {title} \"}", Author: "Me", Length: 65 }, Track.Id: "ar" } && Show(said.Lines) == "0-2 hello world | 2-4 it's & done", said is null ? problem : $"{said.Track.Id} {Show(said.Lines)}");
Check("only what is needed is asked", site.Asked.Count == 2, string.Join(", ", site.Asked));
Check("a track of another site isn't asked", said!.Video.Tracks.Count == 3, said.Video.Tracks.Count);
Check("the language from the last time", (await Ask(language: "en-GB")).Said?.Track.Id == "en" && (await Ask(language: "fr")).Said?.Track.Id == "ar");
Check("the one that was chosen", (await Ask("ar.auto", "en")).Said?.Track is { Id: "ar.auto", Auto: true, Name: "Arabic" });
site.Words = url => url.Contains("from=ANDROID") ? "" : "<transcript><text start=\"1.5\" dur=\"2\">it&amp;#39;s &lt;i&gt;old&lt;/i&gt;</text></transcript>";
(said, problem) = await Ask();
Check("no words: the next way is tried, and the old kind is read", said is not null && Show(said.Lines) == "1.5-3.5 it's old", said is null ? problem : Show(said.Lines));
site.Words = _ => "";
Check("no words at all", (await Ask()).Problem.Contains("didn't hand over"), problem);
site.Words = null;
site.App = _ => Fake.Status("LOGIN_REQUIRED", "Sign in");
site.Page = $"<script>var ytInitialPlayerResponse = {Fake.Video()};var meta = {{}};</script>";
Check("out of the page, whatever is in the title", (await Ask()).Said?.Video.Title == "A {title} \"}", (await Ask()).Problem);
site.Page = null;
Check("a sign-in", (await Ask()).Problem.Contains("sign-in"));
site.App = _ => Fake.Status("ERROR", "This video is unavailable");
Check("YouTube's own reason", (await Ask()).Problem == "YouTube says: This video is unavailable", (await Ask()).Problem);
site.App = _ => Fake.Status("OK", "");
Check("no captions", (await Ask()).Problem == "This video has no captions.");
site.App = _ => "<html>";
Check("something else than an answer", (await Ask()).Problem.StartsWith("YouTube"));
site.App = _ => throw new HttpRequestException("x");
Check("no internet", (await Ask()).Problem.Contains("couldn't be reached"), (await Ask()).Problem);
var scraps = Enumerable.Range(0, 30).Select(n => new Line(n, n + 3, n == 5 ? "stop here." : "two words")).ToList();
var joined = YouTube.Join(scraps);
Check("scraps are put together", joined.Count is > 3 and < 10 && joined[0] is { Start: 0, End: 6 } && joined.All(l => l.End - l.Start <= 8) && string.Join(' ', joined.Select(l => l.Text)) == string.Join(' ', scraps.Select(l => l.Text)), Show(joined));

// MARK: The add-on

var folder = Directory.CreateTempSubdirectory("grim-transcript").FullName;
site.App = _ => Fake.Video();
var grim = new FakeGrim(folder);
var addOn = new Transcript { Tube = () => new(site) };
addOn.Start(grim);
JsonObject With(params (string, string)[] all) { var o = new JsonObject(); foreach (var (k, v) in all) o[k] = v; return o; }
async Task<JsonNode> Do(string what, params (string, string)[] with) { await addOn.OnMessageAsync(what, With(with)); return grim.Last("all"); }
var all = await Do("show");
Check("nothing at first", all["doc"] is null && all["recent"]!.AsArray().Count == 0);
Check("not a video", (await Do("read", ("url", "hello")))["problem"]!.ToString().Contains("isn't the address"));
all = await Do("read", ("url", "https://youtu.be/" + Id));
Check("a video is open", all["doc"]?["title"]?.ToString() == "A {title} \"}" && all["problem"]!.ToString() == "" && !(bool)all["busy"]! && all["doc"]!["words"]!.ToString() == "5", all.ToJsonString());
await Do("lines");
Check("its words", grim.Last("lines")["lines"]!.AsArray().Count == 2 && grim.Last("lines")["key"]!.ToString() == all["doc"]!["key"]!.ToString());
await Do("open", ("line", "1")); await Do("open", ("line", "99"));
Check("a line opens the video there", grim.Opened.SequenceEqual([$"https://www.youtube.com/watch?v={Id}&t=2s"]), string.Join(", ", grim.Opened));
await Do("copy"); Check("copied with times", grim.Copied == "0:00  hello world\n0:02  it's & done\n", grim.Copied);
await Do("times", ("on", "false")); await Do("copy"); Check("and without", grim.Copied.StartsWith("hello world"));
await Do("save"); Check("saved", grim.Asked == "A {title} }.srt" && File.ReadAllText(grim.Target).StartsWith("1\n00:00:00,000 --> 00:00:02,000\nhello"), grim.Asked);
all = await Do("track", ("id", "en")); Check("another language", all["doc"]!["track"]!.ToString() == "en");

var file = Path.Combine(folder, "plain.txt"); File.WriteAllText(file, "One\nTwo\n"); grim.Pick = file;
all = await Do("pick"); Check("a file", all["doc"]!["kind"]!.ToString() == "file" && !(bool)all["doc"]!["timed"]! && all["recent"]!.AsArray().Count == 2, all.ToJsonString());
await Do("save"); Check("a text without times is saved as text", grim.Asked == "plain.txt" && File.ReadAllText(file) == "One\nTwo\n", grim.Asked);
var none = Path.Combine(folder, "none.srt"); File.WriteAllText(none, ""); grim.Pick = none;
all = await Do("pick"); Check("an empty file says so, and what was open stays", all["problem"]!.ToString().Contains("no words") && all["doc"]!["title"]!.ToString() == "plain.txt");
grim.Pick = Path.Combine(folder, "a.mp4"); Check("not a video file", (await Do("pick"))["problem"]!.ToString().Contains("doesn't listen"));
all = await Do("close"); Check("closed", all["doc"] is null && all["problem"]!.ToString() == "");
await Do("again", ("kind", "file"), ("id", "C:\\other.txt")); Check("only what is in the list is opened again", grim.Last("all")["doc"] is null);

// Stopping, and a newer one in place of the one that's being read
site.Wait = new();
var slow = addOn.OnMessageAsync("read", With(("url", Id)));
Check("busy", (bool)grim.Last("all")["busy"]!);
await addOn.OnMessageAsync("stop", []); await slow;
Check("stopped without a problem", !(bool)grim.Last("all")["busy"]! && grim.Last("all")["problem"]!.ToString() == "" && grim.Last("all")["doc"] is null);
slow = addOn.OnMessageAsync("read", With(("url", Id)));
all = await Do("again", ("kind", "file"), ("id", file)); await slow;
Check("the newer one wins", grim.Last("all")["doc"]?["title"]?.ToString() == "plain.txt" && !(bool)grim.Last("all")["busy"]!);
site.Wait = null;
addOn.OnShortcut(); Check("its shortcut", grim.Panel == 1);
addOn.Dispose();

addOn = new() { Tube = () => new(site) }; addOn.Start(grim);
all = await Do("show"); Check("kept for the next time", all["recent"]!.AsArray().Count == 2 && !(bool)all["times"]! && File.ReadAllText(Path.Combine(folder, "keep", "transcript.json")).Contains("\"Language\":\"en\""), all.ToJsonString());
Check("the list is cleared", (await Do("forget"))["recent"]!.AsArray().Count == 0);
addOn.Dispose();
File.WriteAllText(Path.Combine(folder, "keep", "transcript.json"), "{\"Type\":\"exe\",\"Recent\":[null,{\"Kind\":\"x\"}]}");
addOn = new() { Tube = () => new(site) }; addOn.Start(grim);
all = await Do("show"); Check("a changed list does no harm", all["saveAs"]!.ToString() == "srt" && all["recent"]!.AsArray().Count == 0);
addOn.Dispose();
Check("nothing went wrong", grim.Problems.IsEmpty, string.Join("; ", grim.Problems));
Directory.Delete(folder, recursive: true);

Console.WriteLine(bad == 0 ? $"All {good} good" : $"{bad} wrong, {good} good");
return bad == 0 ? 0 : 1;

sealed class Fake : HttpMessageHandler
{
    public Func<string, string> App = _ => "{}";
    public Func<string, string>? Words;
    public string? Page;
    public TaskCompletionSource? Wait;
    public List<string> Asked = [];

    public static string Video(string from = "") => new JsonObject
    {
        ["playabilityStatus"] = new JsonObject { ["status"] = "OK" },
        ["captions"] = new JsonObject { ["playerCaptionsTracklistRenderer"] = new JsonObject { ["captionTracks"] = new JsonArray(
            Track("en", "English", null, from), Track("ar", "Arabic", "asr", from), Track("ar", "Arabic", null, from),
            new JsonObject { ["baseUrl"] = "https://evilyoutube.com/api/timedtext?v=1", ["languageCode"] = "de", ["name"] = new JsonObject { ["simpleText"] = "x" } }) } },
        ["videoDetails"] = new JsonObject { ["title"] = "A {title} \"}", ["author"] = "Me", ["lengthSeconds"] = "65" },
    }.ToJsonString();
    private static JsonObject Track(string language, string name, string? kind, string from) => new()
    {
        ["baseUrl"] = $"https://www.youtube.com/api/timedtext?v=1&from={from}&fmt=srv3&lang={language}", ["languageCode"] = language, ["kind"] = kind,
        ["name"] = new JsonObject { ["runs"] = new JsonArray(new JsonObject { ["text"] = name + (kind is null ? "" : " (auto-generated)") }) },
    };
    public static string Status(string status, string reason) => new JsonObject { ["playabilityStatus"] = new JsonObject { ["status"] = status, ["reason"] = reason } }.ToJsonString();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage ask, CancellationToken ct)
    {
        var url = ask.RequestUri!.ToString();
        Asked.Add(url);
        if (Wait is not null) await Wait.Task.WaitAsync(ct);
        string? body;
        if (url.Contains("/player"))
        {
            var name = JsonNode.Parse(await ask.Content!.ReadAsStringAsync(ct))!["context"]!["client"]!["clientName"]!.ToString();
            body = App(name).Replace("from=", "from=" + name);
        }
        else if (url.Contains("/watch")) body = Page;
        else if (url.Contains("fmt=srv3") || !url.Contains("fmt=json3")) body = null;
        else body = Words is not null ? Words(url) : """{"events":[{"tStartMs":0,"dDurationMs":2500,"segs":[{"utf8":"hello "},{"utf8":"world"}]},{"tStartMs":1500,"aAppend":1,"segs":[{"utf8":"\n"}]},{"tStartMs":2000,"dDurationMs":2000,"segs":[{"utf8":"it's &\ndone"}]}]}""";
        return new(body is null ? HttpStatusCode.Forbidden : HttpStatusCode.OK) { Content = new StringContent(body ?? "") };
    }
}

sealed class FakeGrim(string folder) : IGrim
{
    private readonly ConcurrentQueue<JsonNode> _said = [];
    public ConcurrentQueue<string> Problems = [];
    public List<string> Opened = [];
    public string Copied = "", Asked = "", Pick = "", Target = Path.Combine(folder, "saved");
    public int Panel;
    public JsonNode Last(string type) => _said.Last(m => m["type"]!.ToString() == type);
    public string Folder => folder;
    public string Shared(string name) => folder;
    public void Show(object message) => _said.Enqueue(JsonSerializer.SerializeToNode(message, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!);
    public void Run(Action what) { lock (this) what(); }
    public void Notice(string title, string text) { }
    public void Log(string text, Exception? problem = null) { if (problem is not null) Problems.Enqueue($"{text}: {problem.Message}"); }
    public bool Watched => true;
    public bool GameRunning => false;
    public event Action? GameChanged { add { } remove { } }
    public void TogglePanel() => Panel++;
    public void OpenLink(string url) => Opened.Add(url);
    public void Copy(string text) => Copied = text;
    public void ShowInFolder(string path) { }
    public Task<string?> PickFileAsync(params string[] types) => Task.FromResult<string?>(Pick);
    public Task<string?> SaveFileAsync(string name) { Asked = name; return Task.FromResult<string?>(Target); }
    public Task<GrimAnswer> DoAsync(string what, JsonObject with, CancellationToken ct = default) => Task.FromResult(new GrimAnswer(""));
}
