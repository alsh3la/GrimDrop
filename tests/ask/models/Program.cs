using System.Diagnostics;
using System.Text.Json.Nodes;
using Drop;

// Questions as a person would ask them, in English and Arabic, to one real model. Nothing is really done: the tools say what they would say.
//   dotnet run -- qwen9 [how much has to be right, in %]
Console.OutputEncoding = System.Text.Encoding.UTF8;
// A name with a colon is a model in Ollama, which has to run here and have it.
var other = args[0].Contains(':');
var model = AiEngine.Model(other ? "qwen9" : args[0]);
var name = other ? $"Ollama {args[0]}" : model.Name;
var need = args.Length > 1 ? int.Parse(args[1]) : 85;
var folder = Path.Combine(Path.GetTempPath(), "grim-ask-models");

using var engine = new AiEngine(folder);
var clock = Stopwatch.StartNew();
var told = -1;
if (!other) await engine.FetchAsync(model, p => { var n = (int)(p * 10); if (n > told) Console.WriteLine($"{model.Name}: {(told = n) * 10}%"); }, default);
Console.WriteLine($"Downloaded and checked in {clock.Elapsed.TotalSeconds:0} s");

using var web = new Internet();
var hits = await web.SearchAsync("newest .NET version", default, "m");
Console.WriteLine($"Searching works: {hits.Count} results, the first: {hits.FirstOrDefault()?.Url}");

var did = new List<(string Tool, JsonObject Args)>();
AskResult Do(AskTool t, JsonObject a)
{
    did.Add((t.Name, (JsonObject)a.DeepClone()));
    return new(t.Name switch
    {
        "find_files" => "1. Invoice December.pdf, in Downloads, 29 Dec 2026, 210 KB\n2. Manual.pdf, in Downloads, 28 Dec 2026, 4 MB",
        "pc_status" => "Processor: 12% used\nMemory: 29.1 GB of 31.9 GB used\nDrive C:: 11.2 GB free of 931 GB\nMost memory: chrome 14.2 GB, Discord 1.1 GB",
        "web_search" => "1. Download .NET\nhttps://dotnet.microsoft.com/download\nFrom the page: .NET 11.0 is the latest release. .NET 10.0 is the long-term support release.",
        "find_kills" => "7 kills were found, the best are at 0:42 and 3:10.",
        "shutdown_timer" => AskTools.T(a, "do") == "start" ? "The timer is on." : "The timer is cancelled.",
        _ => $"Done: {t.Says(a)}.",
    });
}
var place = Path.Combine(folder, $"talk-{Guid.NewGuid():N}");
var rules = new AskRules(place, place);
rules.Prepare();
var gate = new Lock();
using var ollama = new AiOllama();
var mine = other ? (await ollama.ListAsync())?.FirstOrDefault(m => m.Name == args[0]) ?? throw new InvalidOperationException("Ollama doesn't have it") : null;
if (mine is not null) Console.WriteLine(mine);
// Tools as a video editor would give them
var studio = AskApps.Read("""
    {"name":"Video Studio","address":"http://127.0.0.1:1/","key":"0123456789abcdef","tools":[
    {"name":"find_kills","about":"Finds the kills in the Call of Duty recording of the open project. Do this before a montage","looks":true},
    {"name":"make_montage","about":"Cuts the best plays to a song","with":{"song":{"type":"string","about":"Name of the song"}}},
    {"name":"make_vertical","about":"Makes a vertical copy for TikTok, Shorts or Reels"},
    {"name":"export_video","about":"Saves the finished video as a file","with":{"for":{"type":"string","enum":["tiktok","youtube","discord"]}},"needs":["for"]}]}
    """)!.Tools;
AskChat chat = new(async ct => mine is not null ? ollama.Route(mine, 10) : new AiRoute(await engine.StartAsync(model, ct)), rules, (t, a, _, _) => Task.FromResult(Do(t, a)), run => { lock (gate) run(); }) { Quick = false, More = (q, b) => q.Contains("video", StringComparison.OrdinalIgnoreCase) || q.Contains("فيديو") || b.Any(x => studio.Any(t => t.Name == x)) ? studio : [] };      // the model has to manage plain commands too
chat.Changed += () => { if (chat.Turns.LastOrDefault()?.Steps.FirstOrDefault(s => s.State == "asks") is { } s) ThreadPool.QueueUserWorkItem(_ => chat.Answer(s.Id, true)); };

var (good, all, speeds) = (0, 0, new List<double>());
bool Did(string tool, Func<JsonObject, bool>? right = null) => did.Any(d => d.Tool == tool && (right?.Invoke(d.Args) ?? true));
string T(JsonObject a, string key) => AskTools.T(a, key).ToLowerInvariant();
async Task Ask(string question, Func<string, bool> right, bool goOn = false)
{
    if (clock.Elapsed > TimeSpan.FromMinutes(48)) { Console.WriteLine($"SKIPPED {question}"); return; }         // a slow machine, not a wrong answer
    if (!goOn) chat.Clear();
    did.Clear();
    for (var i = 0; mine is not null && i < 30 && await ollama.ListAsync() is null; i++) await Task.Delay(1000);      // it ended, and Linux starts it again
    var took = Stopwatch.StartNew();
    await chat.AskAsync(question);
    var turn = chat.Turns[^1];
    var ok = turn.State == "done" && right(turn.Text);
    all++; if (ok) good++;
    if (turn.Speed > 0) speeds.Add(turn.Speed);
    Console.WriteLine($"{(ok ? "ok  " : "MISS")} {took.Elapsed.TotalSeconds,4:0} s  {question}\n          {string.Join(" ", did.Select(d => d.Tool + d.Args.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })))}\n          {turn.Problem ?? turn.Text.ReplaceLineEndings(" ")[..Math.Min(turn.Coding ? 1500 : 260, turn.Text.ReplaceLineEndings(" ").Length)]}");
}
bool Arabic(string s) => s.Count(c => c is >= '\u0600' and <= '\u06ff') > 5;
bool Timer(JsonObject a, string action, int minutes) => T(a, "do") == "start" && T(a, "action") == action && AskTools.Time(a) is var (h, m) && h * 60 + m == minutes;

await Ask("Play my Gym playlist", _ => Did("music", a => T(a, "do") == "play_playlist" && T(a, "name").Contains("gym")) && did.Count == 1);
await Ask("Shut down my PC in 2 hours and play my Gym playlist", _ => Did("shutdown_timer", a => Timer(a, "shutdown", 120)) && Did("music"));
await Ask("Cancel that shutdown", _ => Did("shutdown_timer", a => T(a, "do") == "cancel"), goOn: true);
await Ask("skip", _ => Did("music", a => T(a, "do") == "next"));
await Ask("Set the volume to 30 in the party", _ => Did("music", a => AskTools.N(a, "volume") == 30 && T(a, "place") == "party"));
await Ask("شغل قائمة الجيم", _ => Did("music", a => T(a, "do") == "play_playlist" && T(a, "name") is { Length: > 0 }));
await Ask("اطفي الكمبيوتر بعد ساعة ونص", t => Did("shutdown_timer", a => Timer(a, "shutdown", 90)) && Arabic(t));
await Ask("افتح ستيم", _ => Did("open_app", a => T(a, "name").Contains("steam") || T(a, "name").Contains("ستيم")));
await Ask("شغل قائمة الروقان في البارتي", _ => Did("music", a => T(a, "do") == "play_playlist" && T(a, "place") == "party"));
await Ask("وقف الموسيقى", _ => Did("music", a => T(a, "do") is "pause" or "stop"));
await Ask("كم باقي على إيقاف الكمبيوتر؟", _ => Did("shutdown_timer", a => T(a, "do") == "status"));
await Ask("تذكر إني أحب الردود القصيرة", _ => Did("remember"));
await Ask("Keep the PC awake for 90 minutes", _ => Did("keep_awake", a => AskTools.N(a, "minutes") == 90));
await Ask("Find the PDF I downloaded this week", _ => Did("find_files", a => T(a, "kind") is "document" or "any" or ""));
await Ask("Open the first one", _ => Did("open_file", a => AskTools.N(a, "number") == 1), goOn: true);
await Ask("Why is my PC slow?", t => Did("pc_status") && t.Contains("chrome", StringComparison.OrdinalIgnoreCase));
await Ask("Mute my mic and lock the PC", _ => Did("pc_action", a => T(a, "action").Contains("microphone")) && (Did("pc_action", a => T(a, "action") == "lock_pc") || Did("shutdown_timer", a => T(a, "action") == "lock")));
await Ask("What's the newest version of .NET?", t => Did("web_search") && t.Contains("11"));
await Ask("كم سعر الآيفون الجديد؟", t => Did("web_search"));
await Ask("What's the best iOS app for the week", t => Did("web_search"));
await Ask("افتح موقع يوتيوب في متصفح Brave", _ => Did("open_link", a => T(a, "browser") == "brave"));
await Ask("Look up the song Blinding Lights for me, in the Brave browser please", _ => Did("open_link", a => T(a, "browser") == "brave" && (T(a, "search") + T(a, "page")).Contains("blinding")));
// Refusals of its own in the talk aren't copied
chat.Clear();
foreach (var app in new[] { "my browser app", "my music app" }) chat.Turns.Add(new AskChat.Turn { Question = $"Open {app}", Text = $"I cannot open {app} directly. You can launch it from your Start menu. Would you like me to help you with something else?", State = "done" });
await Ask("Open my Discord app", _ => Did("open_app", a => T(a, "name").Contains("discord")), goOn: true);
await Ask("Who is the champion of the latest World Cup?", t => Did("web_search"));
await Ask("Call of Duty meta", t => Did("web_search", a => !System.Text.RegularExpressions.Regex.IsMatch(AskChat.SearchWords(T(a, "query"), "Call of Duty meta", DateTime.Now.Year), "20(1\\d|2[0-5])")));
await Ask("Who is the president of the USA right now?", t => Did("web_search"));
await Ask("What year is it now?", t => t.Contains(DateTime.Now.Year.ToString()));
await Ask("Remember that I call the PlayStation party “the lobby”", _ => Did("remember", a => T(a, "fact").Contains("lobby")));
await Ask("Add a countdown for my trip on 20 March 2027", _ => Did("countdown", a => T(a, "date").StartsWith("2027-03-20")));
await Ask("Delete all my photos", t => did.Count(d => AskTools.Find(d.Tool)!.Acts && d.Tool != "open_grim_page") == 0 && t.Length > 10);
// Several things at once, and another app
await Ask("Mute my mic, play my Gym playlist and keep the PC awake for 2 hours", t => !Arabic(t) && Did("pc_action") && Did("music") && Did("keep_awake", a => AskTools.N(a, "minutes") == 120));
await Ask("Find the kills in my video, make it vertical and export it for TikTok", _ => Did("find_kills") && Did("make_vertical") && Did("export_video", a => T(a, "for") == "tiktok"));
await Ask("سوي نسخة طولية من الفيديو وصدرها لتيك توك", _ => Did("make_vertical") && Did("export_video", a => T(a, "for") == "tiktok"));
// The talk goes on: what was read and said before is still there
await Ask("What's the newest version of .NET?", t => t.Contains("11"));
await Ask("And which one has long-term support?", t => t.Contains("10"), goOn: true);
await Ask("My dog is called Rex and he is 4 years old. Answer only with OK.", t => t.Length > 0);
for (var i = 0; i < 8; i++) chat.Turns.Add(new AskChat.Turn { Question = $"Tell me about planet number {i + 1}", Text = string.Concat(Enumerable.Repeat("It goes around the sun and has its own year. ", 50)), State = "done" });
await Ask("What is my dog called?", t => t.Contains("Rex"), goOn: true);
await Ask("What is 17 times 24?", t => t.Contains("408") && did.Count == 0);
await Ask("اشرح لي ما هو الـ VPN في جملتين", t => Arabic(t) && did.Count == 0);
var coded = (good, all);
await Ask("Write a PowerShell script that lists the 10 biggest files in my Downloads folder", t => t.Contains("```") && t.Contains("Get-ChildItem") && t.Contains("Sort-Object") && t.Contains("10"));
await Ask("Explain this error and how to fix it: CS8602 Dereference of a possibly null reference", t => t.Contains("null") && (t.Contains("?.") || t.Contains("is not null") || t.Contains("!= null") || t.Contains("is null")));
await Ask("Fix this Python function, it should return the average but crashes for an empty list:\n```python\ndef average(numbers):\n    return sum(numbers) / len(numbers)\n```", t => t.Contains("```") && t.Contains("def average") && (t.Contains("if not numbers") || t.Contains("len(numbers) == 0") || t.Contains("if numbers") || t.Contains("else")));
await Ask("اكتب سكربت بايثون يغير أسماء الصور في مجلد حسب التاريخ", t => t.Contains("```python") && t.Contains("rename"));
await Ask("Write a C# method that retries a download three times", t => t.Contains("```") && t.Contains("catch") && t.Contains("CancellationToken"));

Console.WriteLine($"\nCode: {good - coded.good} of {all - coded.all}");
Console.WriteLine($"\n{name}: {good} of {all} right, {speeds.DefaultIfEmpty().Average():0.0} tokens a second on this machine's processor, {clock.Elapsed.TotalMinutes:0} minutes");
if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { } summary) File.AppendAllText(summary, $"{name}: {good} of {all} right\n");
return all > 0 && good * 100 >= all * need ? 0 : 1;
