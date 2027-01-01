using System.Text.Json.Nodes;
using Drop;

int passed = 0, failed = 0;
void Check(string what, bool ok, object? got = null)
{
    if (ok) { passed++; return; }
    failed++;
    Console.WriteLine($"FAILED  {what}{(got is null ? "" : $"  (got {got})")}");
}
string Refused(string path)
{
    try { SetupBackup.Read(path); return ""; } catch (InvalidDataException ex) { return ex.Message; }
}

var root = Directory.CreateTempSubdirectory("grim-backup").FullName;
string a = Path.Combine(root, "old"), b = Path.Combine(root, "new");
void Put(string pc, string name, string text) { var p = Path.Combine(pc, name); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
JsonObject Get(string pc, string name) => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(pc, name)))!;
const string OldHome = @"C:\Users\rs", NewHome = @"D:\Users\Rami";
string Event(int n, string title, double edited) =>
    $$"""{"id":"AAAAAAAA-0000-0000-0000-00000000000{{n}}","title":"{{title}}","emoji":"x","targetDate":900000000,"accentHex":"theme","createdAt":1,"modifiedAt":{{edited}}}""";

// The old PC, with everything that must not leave it
Put(a, "settings.json", """{"Theme":"black","Accent":"teal","Onboarded":true,"ReceiveDirectory":"C:\\Users\\rs\\Drops","Sidebar":"{\"v\":1}"}""");
Put(a, "gameboost-settings.json", """{"Games":[{"Path":"C:\\Users\\rs\\g.exe","Name":"G","Close":["c:\\users\\rs\\x.exe","c:\\users\\rsother\\y.exe"]}],"SavedPowerPlan":"SECRET-plan"}""");
Put(a, "spotlight.json", """{"Key":32,"Usage":{"SECRET-history":{"Count":1}},"Pins":[{"Id":"file:C:\\Users\\rs\\a.txt","Title":"a","Path":"C:\\Users\\rs\\a.txt"}]}""");
Put(a, "countdowns.json", $$"""{"v":1,"events":[{{Event(1, "Both", 10)}},{{Event(2, "Deleted later", 10)}},{{Event(3, "Edited later", 10)}}],"deleted":{"AAAAAAAA-0000-0000-0000-000000000004":5},"alerts":false,"peers":{"SECRET-fp":{"Name":"iPhone","At":"2026-01-01"} },"checked":5}""");
Put(a, "DiscordMusic/settings.json", """{"On":true,"KeepAwake":true,"Parts":"SECRET-parts"}""");
foreach (var secret in new[] { "identity.bin", "paired.json", "musicbot.json", "device-status.json", "DiscordMusic/token.bin", "DiscordMusic/helper.bin" })
    Put(a, secret, """{"token":"SECRET"}""");
Put(a, "shelf.json", """{"Items":["SECRET-file"],"EdgeZone":false}""");
Put(a, "mic.json", "{ broken");
Put(a, "apps.json", """{"Categories":[{"Id":"1","Name":"Tools","Icon":"toolbox","Apps":[{"Id":"2","Name":"P","Target":"C:\\Users\\rs\\Portable\\p.exe"},{"Id":"3","Name":"Q","Target":"app:Q_x!App"}]}]}""");
Put(a, "Avatar/avatar.png", "picture");

var file = Path.Combine(root, "my.grimbackup");
SetupBackup.Write(file, SetupBackup.Make(a, OldHome, "OLD-PC", true, new JsonObject { ["sidebar"] = "collapsed", ["odd"] = 5 }).ToJsonString());
var text = File.ReadAllText(file);
Check("nothing secret or of this PC only", !text.Contains("SECRET") && !text.Contains("identity") && !text.Contains("paired"), text);
var backup = SetupBackup.Read(file);
Check("says where it's from", SetupBackup.Text(backup, "pc") == "OLD-PC" && SetupBackup.Flag(backup, "startWithWindows") == true);
Check("a broken file is left out", !((JsonObject)backup["files"]!).ContainsKey("mic.json"));

// Another PC with a setup of its own
Put(b, "settings.json", """{"Theme":"dark","Onboarded":false,"NewerSetting":7}""");
Put(b, "paired.json", "mine");
Put(b, "gameboost-settings.json", """{"Games":[],"SavedPowerPlan":"my plan"}""");
Put(b, "shelf.json", """{"Items":["my file"],"EdgeZone":true}""");
Put(b, "Avatar/avatar.jpg", "old");
Put(b, "countdowns.json", $$"""{"v":1,"events":[{{Event(1, "Both", 10)}},{{Event(3, "Edited here", 20)}},{{Event(5, "Added since", 20)}}],"deleted":{"AAAAAAAA-0000-0000-0000-000000000002":50},"alerts":true,"peers":{"fp":{"Name":"Mine","At":"2026-01-01"} },"checked":9}""");
Check("nothing waiting", !SetupBackup.ApplyPending(b, NewHome) && SetupBackup.TakePage(b) is null);
SetupBackup.Stage(backup, b);
Check("staging changes nothing yet", (string?)Get(b, "settings.json")["Theme"] == "dark");
Check("restored at start", SetupBackup.ApplyPending(b, NewHome));
Check("only once", !SetupBackup.ApplyPending(b, NewHome));

var s = Get(b, "settings.json");
Check("settings", (string?)s["Theme"] == "black" && (string?)s["Accent"] == "teal" && (string?)s["Sidebar"] == "{\"v\":1}", s);
Check("this PC's own and newer settings stay", (bool?)s["Onboarded"] == false && (int?)s["NewerSetting"] == 7, s);
var portable = Get(b, "apps.json")["Categories"]![0]!["Apps"]!;
Check("app categories, with portable apps in this PC's user folder", (string?)portable[0]!["Target"] == @"D:\Users\Rami\Portable\p.exe" && (string?)portable[1]!["Target"] == "app:Q_x!App", portable);
Check("the user folder is this PC's", (string?)s["ReceiveDirectory"] == @"D:\Users\Rami\Drops", s);
var g = Get(b, "gameboost-settings.json");
var game = g["Games"]![0]!;
Check("games", (string?)game["Path"] == @"D:\Users\Rami\g.exe" && (string?)game["Close"]![0] == @"d:\users\rami\x.exe" && (string?)game["Close"]![1] == @"c:\users\rsother\y.exe", g);
Check("the power plan to go back to stays", (string?)g["SavedPowerPlan"] == "my plan", g);
Check("pins", (string?)Get(b, "spotlight.json")["Pins"]![0]!["Id"] == @"file:D:\Users\Rami\a.txt");
Check("the Shelf's items stay", (string?)Get(b, "shelf.json")["Items"]![0] == "my file" && (bool?)Get(b, "shelf.json")["EdgeZone"] == false);
Check("pairing stays", File.ReadAllText(Path.Combine(b, "paired.json")) == "mine" && !File.Exists(Path.Combine(b, "identity.bin")));
Check("the Discord bot isn't turned on", !Get(b, "DiscordMusic/settings.json").ContainsKey("On") && (bool?)Get(b, "DiscordMusic/settings.json")["KeepAwake"] == true);
Check("one picture", Directory.GetFiles(Path.Combine(b, "Avatar")).Single().EndsWith("avatar.png"));
var c = Get(b, "countdowns.json");
var titles = string.Join(",", ((JsonArray)c["events"]!).Select(e => (string?)e!["title"]).Order());
Check("no countdown is lost", titles == "Added since,Both,Deleted later,Edited here", titles);
var back = ((JsonArray)c["events"]!).First(e => (string?)e!["title"] == "Deleted later")!;
Check("a returned countdown is newer than its deletion", (double?)back["modifiedAt"] > 50 && ((JsonObject)c["deleted"]!).Count == 0, c);
Check("alerts and iPhones", (bool?)c["alerts"] == false && c["peers"]!["fp"] is not null, c);
var page = SetupBackup.TakePage(b);
Check("the page's part, once", (string?)page?["sidebar"] == "collapsed" && page!.Count == 1 && SetupBackup.TakePage(b) is null, page);

// Files that aren't backups, or try to do more
Put(root, "x", "hello"); Check("not a backup", Refused(Path.Combine(root, "x")).Contains("isn't a Grim backup"));
Put(root, "x", """{"format":"grim-setup","version":2,"files":{}}"""); Check("newer", Refused(Path.Combine(root, "x")).Contains("newer Grim"));
Put(root, "x", """{"format":"grim-setup","version":1,"files":{"a":1,"a":2}}"""); Check("damaged", Refused(Path.Combine(root, "x")) != "");
Put(b, "restore-pending.json", """{"format":"grim-setup","version":1,"files":{"identity.bin":{"x":1},"../evil.json":{"x":1},"update.json":{"Auto":false,"Ready":{"Path":"evil.exe"}}},"picture":{"type":".exe","data":"AAAA"}}""");
Check("applied", SetupBackup.ApplyPending(b, NewHome));
Check("only known files and settings are written", !File.Exists(Path.Combine(b, "identity.bin")) && !File.Exists(Path.Combine(root, "evil.json"))
    && !Get(b, "update.json").ContainsKey("Ready") && (bool?)Get(b, "update.json")["Auto"] == false && !File.Exists(Path.Combine(b, "Avatar", "avatar.exe")));
Put(b, "restore-pending.json", """{"format":"grim-setup","version":1,"files":{"settings.json":{"Theme":"dark"}},"picture":{"type":".png","data":"not base64"}}""");
Check("a bad part changes nothing", !SetupBackup.ApplyPending(b, NewHome) && (string?)Get(b, "settings.json")["Theme"] == "black" && SetupBackup.Error is not null && !File.Exists(Path.Combine(b, "restore-pending.json")));

// Add-ons: the small text files they keep go along, and only such files come back
string c1 = Path.Combine(root, "c1"), c2 = Path.Combine(root, "c2");
Put(c1, "Plugins/Data/ask-grim/keep/Rules/coding.md", "mine"); Put(c1, "Plugins/Data/ask-grim/keep/Rules/قواعدي.md", "ar"); Put(c1, "Plugins/Data/ask-grim/keep/Rules/note.exe", "no"); Put(c1, "Plugins/Data/ask-grim/keep/learned.json", """{"Examples":[{"Question":"q"}]}"""); Put(c1, "Plugins/Data/ask-grim/habits.json", "{}"); Put(c1, "Plugins/Data/shared/ai/ai.json", "{}"); Put(c2, "Plugins/Data/ask-grim/keep/Rules/coding.md", "old"); Put(c2, "Plugins/Data/ask-grim/keep/Rules/own.md", "own");
var asked = SetupBackup.Make(c1, NewHome, "PC", false, null);
Check("only what is in keep", asked["addOns"]!.AsObject().Count == 3, asked["addOns"]);
asked["addOns"]!["../../evil.md"] = "x"; asked["addOns"]!["ask-grim/evil.md"] = "x"; asked["addOns"]!["ask-grim/keep/../evil.md"] = "x";
Put(c2, "restore-pending.json", asked.ToJsonString());
Check("an add-on's files", SetupBackup.ApplyPending(c2, NewHome) && File.ReadAllText(Path.Combine(c2, "Plugins/Data/ask-grim/keep/Rules/coding.md")) == "mine" && File.ReadAllText(Path.Combine(c2, "Plugins/Data/ask-grim/keep/Rules/قواعدي.md")) == "ar" && File.Exists(Path.Combine(c2, "Plugins/Data/ask-grim/keep/Rules/own.md"))
    && Directory.GetFiles(Path.Combine(c2, "Plugins/Data/ask-grim/keep/Rules")).Length == 3 && !File.Exists(Path.Combine(c2, "evil.md")) && Directory.GetFiles(c2, "evil*", SearchOption.AllDirectories).Length == 0);
Check("and its other file", Get(c2, "Plugins/Data/ask-grim/keep/learned.json").ContainsKey("Examples"));

Directory.Delete(root, recursive: true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
