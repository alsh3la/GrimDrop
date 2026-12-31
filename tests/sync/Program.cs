using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Drop;

int passed = 0, failed = 0;
void Check(string what, bool ok, object? got = null)
{
    if (ok) { passed++; return; }
    failed++;
    Console.WriteLine($"FAILED  {what}{(got is null ? "" : $"  (got {got})")}");
}

var root = Directory.CreateTempSubdirectory("grim-sync").FullName;
var address = args.FirstOrDefault() ?? "http://127.0.0.1:8799";
const string Code = "test-code", Password = "correct horse battery";
var wire = new Wire();
var http = new HttpClient(wire);
byte[] Flip(byte[] data) => [.. data.Select(b => (byte)(b ^ 0x5A))];

Pc New(string name, string home)
{
    var data = Path.Combine(root, name);
    Directory.CreateDirectory(data);
    var account = new OwnAccount(http, Path.Combine(data, "account.bin"), Flip, Flip);
    JsonObject Make() => SetupBackup.Make(data, home, name, true, new JsonObject { ["fl-last"] = home + name });
    return new(data, home, account, new SetupSync(account, Path.Combine(data, "sync.json"), () => Task.FromResult(Make())));
}
void Theme(Pc pc, string theme) => File.WriteAllText(Path.Combine(pc.Data, "settings.json"),
    new JsonObject { ["Theme"] = theme, ["ReceiveDirectory"] = pc.Home + @"\Drops" }.ToJsonString());
JsonObject Settings(Pc pc) => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(pc.Data, "settings.json")))!;
/// Accepts what is offered, with these parts from the other PC (null: what changed there), and "restarts" when there's something to load.
async Task<bool> Accept(Pc pc, string[]? take = null, string? revision = null)
{
    var restart = await pc.Sync.AcceptAsync(revision ?? pc.Sync.Offer!.Online.Revision, take ?? [.. pc.Sync.Offer!.Changes.Where(c => c.Who != "mine").Select(c => c.Part)], setup => SetupBackup.Stage(setup, pc.Data));
    if (!restart) return false;
    SetupBackup.ApplyPending(pc.Data, pc.Home);
    SetupBackup.TakePage(pc.Data);
    await pc.Sync.CheckAsync();              // Grim does this right after it started
    return true;
}
string Asked(Pc pc) => pc.Sync.Offer is { } o ? string.Join(", ", o.Changes.Select(c => $"{c.Part}: {c.Who}{(c.Combined ? "+" : "")}")) : "nothing";
void Shortcut(Pc pc, string text) => File.WriteAllText(Path.Combine(pc.Data, "shortcuts.json"), new JsonObject { ["Items"] = new JsonArray(new JsonObject { ["Keys"] = ";a", ["Text"] = text }) }.ToJsonString());
string? ShortcutOf(Pc pc) => (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(pc.Data, "shortcuts.json")))!["Items"]![0]!["Text"];
async Task<string> Refused(Func<Task> work) { try { await work(); return ""; } catch (AccountException ex) { return ex.Message; } }
async Task<string?> Ask(string path, object body) => (await (await http.PostAsJsonAsync($"{address}/v1/{path}", body)).Content.ReadFromJsonAsync<JsonObject>())!.ToJsonString();

// Whatever an earlier run left. The guesses at the end of that run block this for 15 minutes.
if (await Ask("reset", new { setup = Code }) is { } left && left != "{}") { Console.WriteLine($"The service isn't fresh ({left}): start it again."); return 1; }

// An account made with Google, from nothing
using var google = new FakeGoogle();
var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
var page = "";
void Browser(string url) => _ = Task.Run(async () => { try { page = await browser.GetStringAsync(url); } catch (Exception ex) { page = ex.Message; } });
var fresh = New("G-PC", @"C:\Users\g");
Check("Google: no account yet", (await Refused(() => fresh.Account.SignInWithGoogleAsync(address, "G-PC", Browser, default))).Contains("Create it first"));
Check("Google: the setup code counts", (await Refused(() => fresh.Account.CreateWithGoogleAsync(address, "guess", "G-PC", Browser, _ => { }, default))).Contains("setup code"));
var googleCode = "";
await fresh.Account.CreateWithGoogleAsync(address, Code, "G-PC", Browser, c => googleCode = c, default);
Check("Google: made and signed in", fresh.Account is { SignedIn: true, Name: "rs@gmail.com" } && await fresh.Account.GoogleAsync(default) == "RS@gmail.com" && googleCode.Length == 29, fresh.Account.Name);
Check("Google: the browser says to go back", page.Contains("Go back to Grim"), page);
await fresh.Account.WriteAsync("made with Google", "x", [], "G-PC", null, default);
var fresh2 = New("G-PC2", @"C:\Users\g");
await fresh2.Account.SignInWithGoogleAsync(address, "G-PC2", Browser, default);
Check("Google: another PC opens it without a password", await fresh2.Account.ReadAsync(default) == "made with Google");
await fresh2.Account.RecoverAsync(address, "rs@gmail.com", googleCode, Password, _ => { }, default);
await fresh2.Account.SignInAsync(address, "RS@gmail.com", Password, "G-PC2", default);
Check("Google: with the recovery code it gets a password", await fresh2.Account.ReadAsync(default) == "made with Google");
await Ask("reset", new { setup = Code });
Check("Google: starting over forgets it", (await Refused(() => fresh2.Account.SignInWithGoogleAsync(address, "x", Browser, default))).Contains("Create it first"));
wire.Puts = 0;

// Making the account, and signing in
var old = New("OLD-PC", @"C:\Users\rs");
Theme(old, "black");
Check("a stranger can't make the account", (await Refused(() => old.Account.CreateAsync(address, "rs", Password, "guess", _ => { }, default))).Contains("setup code"));
Check("a short password is refused", (await Refused(() => old.Account.CreateAsync(address, "rs", "short", Code, _ => { }, default))).Contains("at least"));
Check("only https", (await Refused(() => old.Account.SignInAsync("http://example.com", "rs", Password, "x", default))).Contains("address"));
wire.Sent.Clear();
var recovery = "";
await old.Account.CreateAsync(address, " RS ", Password, Code, c => recovery = c, default);
await old.Account.SignInAsync(address, "RS", Password, "OLD-PC", default);
Check("signed in", old.Account is { SignedIn: true, Name: "rs" }, old.Account.Name);
Check("the password never leaves the PC", wire.Sent.Count > 0 && !wire.Sent.Any(s => s.Contains("horse") || s.Contains(recovery)) && recovery.Length == 29, recovery);
Check("only one account", (await Refused(() => New("X", "x").Account.CreateAsync(address, "eve", Password, Code, _ => { }, default))).Contains("already"));
Check("remembered after a restart", New("OLD-PC", old.Home).Account.SignedIn);

// Game details come through the service, which has the keys
Check("game details", (await old.Account.GamesAsync("igdb?steam=620", default))["games"]?[0]?["name"]?.ToString() == "Portal 2");
async Task<GameServiceException?> NoGames(Pc pc, string ask) { try { await pc.Account.GamesAsync(ask, default); return null; } catch (GameServiceException ex) { return ex; } }
Check("no key for a source is told", await NoGames(old, "gamebrain?name=x") is { Ready: false } noKey && noKey.Message.Contains("deploy.bat -Games"));
Check("a source that's down", await NoGames(old, "igdb?id=500") is { Ready: true });
Check("not without signing in", await NoGames(New("STRANGER", "x"), "igdb?steam=620") is { Ready: false } && (await browser.GetAsync($"{address}/v1/games/igdb?steam=620")).StatusCode == System.Net.HttpStatusCode.Unauthorized);

// The first PC saves its setup
await old.Sync.CheckAsync();
Check("saved online", wire.Puts == 1 && old.Sync.Problem is null, old.Sync.Problem);
Check("the service can't read it", !wire.Sent.Any(s => s.Contains("Theme") || s.Contains("OLD-PC\",\"made")));
await old.Sync.CheckAsync();
Check("nothing changed, nothing sent", wire.Puts == 1);
Theme(old, "dark");
await old.Sync.CheckAsync();
Check("a change goes online", wire.Puts == 2 && old.Sync.Problem is null, old.Sync.Problem);

// A new PC with its own fresh settings
var pc2 = New("NEW-PC", @"D:\Users\Rami");
Theme(pc2, "black");
Check("a wrong password", (await Refused(() => pc2.Account.SignInAsync(address, "rs", Password + "!", "NEW-PC", default))).Contains("wrong") && !pc2.Account.SignedIn);
Check("a wrong name says the same", (await Refused(() => pc2.Account.SignInAsync(address, "eve", Password, "NEW-PC", default))).Contains("user ID or password"));
await pc2.Account.SignInAsync(address, "Rs", Password, "NEW-PC", default);
await pc2.Sync.CheckAsync();
Check("asks first", pc2.Sync.Offer is { First: true, Online.Pc: "OLD-PC" } && Asked(pc2) == "Look: theirs" && wire.Puts == 2 && (string?)Settings(pc2)["Theme"] == "black", Asked(pc2));
pc2.Sync.NotNow();
await pc2.Sync.CheckAsync();
Check("a declined change is remembered, and nothing is overwritten", pc2.Sync.PutOff && wire.Puts == 2);
Check("loaded, in this PC's user folder", await Accept(pc2) && (string?)Settings(pc2)["Theme"] == "dark" && (string?)Settings(pc2)["ReceiveDirectory"] == @"D:\Users\Rami\Drops", Settings(pc2));
await pc2.Sync.CheckAsync();
Check("the same now", pc2.Sync.Offer is null && wire.Puts == 2);
await old.Sync.CheckAsync();
Check("the old PC has nothing to do", old.Sync.Offer is null && wire.Puts == 2);

// A different part on each PC: both stay
Theme(pc2, "blue");
await pc2.Sync.CheckAsync();
Shortcut(old, "from the old PC");
await old.Sync.CheckAsync();
Check("it says what changed where", Asked(old) == "Look: theirs, Text shortcuts: mine" && !old.Sync.PutOff && (string?)Settings(old)["Theme"] == "dark" && wire.Puts == 3, Asked(old));
var steps = new List<string>();
void Note() { if (old.Sync.Busy && steps.LastOrDefault() != old.Sync.Step) steps.Add(old.Sync.Step); }
old.Sync.Changed += Note;
Check("both changes on this PC", await Accept(old, ["Look"]) && (string?)Settings(old)["Theme"] == "blue" && ShortcutOf(old) == "from the old PC", old.Sync.Problem);
old.Sync.Changed -= Note;
Check("each step is told", string.Join(" ", steps).StartsWith("look get combine send load"), string.Join(" ", steps));
Check("the folder of this PC stays", (string?)Settings(old)["ReceiveDirectory"] == old.Home + @"\Drops", Settings(old));
await pc2.Sync.CheckAsync();
Check("the other PC is only asked about the rest", Asked(pc2) == "Text shortcuts: theirs", Asked(pc2));
Check("and has both as well", await Accept(pc2) && (string?)Settings(pc2)["Theme"] == "blue" && ShortcutOf(pc2) == "from the old PC");
await pc2.Sync.CheckAsync();
await old.Sync.CheckAsync();
Check("then it's quiet", Asked(old) == "nothing" && Asked(pc2) == "nothing" && wire.Puts == 4, wire.Puts);

// The same change on both isn't a question
Theme(pc2, "same"); Theme(old, "same"); Shortcut(old, "newer");
await pc2.Sync.CheckAsync();
await old.Sync.CheckAsync();
Check("the same change on both: nothing to ask", Asked(old) == "nothing" && wire.Puts == 6 && old.Sync.Problem is null, Asked(old));
await pc2.Sync.CheckAsync();
await Accept(pc2);

// The same part on both: a choice, and only what was shown is accepted
Theme(pc2, "theirs"); Theme(old, "mine");
await pc2.Sync.CheckAsync();
await old.Sync.CheckAsync();
Check("both changed the same part", Asked(old) == "Look: both", Asked(old));
Shortcut(pc2, "while it was open");
await pc2.Sync.CheckAsync();
var (puts, shown) = (wire.Puts, old.Sync.Offer!.Online.Revision);
Check("something newer came in: it asks again and changes nothing", !await Accept(old, []) && wire.Puts == puts && old.Sync.Offer!.Online.Revision != shown && Asked(old) == "Look: both, Text shortcuts: theirs" && old.Sync.Problem is null, Asked(old));
Check("an answer to the earlier question doesn't count", !await Accept(old, [], shown) && wire.Puts == puts && old.Sync.Offer is not null);
Check("keeping only this PC's needs no restart", !await Accept(old, []) && old.Sync.Offer is null && wire.Puts == puts + 1 && (string?)Settings(old)["Theme"] == "mine" && ShortcutOf(old) == "newer", old.Sync.Problem);
await pc2.Sync.CheckAsync();
Check("the other PC may take one and refuse one", Asked(pc2) == "Look: theirs, Text shortcuts: theirs" && await Accept(pc2, ["Look"]) && (string?)Settings(pc2)["Theme"] == "mine" && ShortcutOf(pc2) == "while it was open", Asked(pc2));
await old.Sync.CheckAsync();
Check("what it refused goes back as its own", Asked(old) == "Text shortcuts: theirs" && await Accept(old) && ShortcutOf(old) == "while it was open", Asked(old));

// Countdowns are put together one by one, deletions too
JsonObject Day(string id, string title) => new() { ["id"] = id, ["title"] = title, ["emoji"] = "x", ["accentHex"] = "theme", ["targetDate"] = 9e8, ["createdAt"] = 1.0, ["modifiedAt"] = 1.0 };
string[] ids = [.. Enumerable.Range(0, 3).Select(_ => Guid.NewGuid().ToString().ToUpperInvariant())];
void Days(Pc pc, string[] deleted, params JsonObject[] days) => File.WriteAllText(Path.Combine(pc.Data, "countdowns.json"), new JsonObject { ["v"] = 1, ["alerts"] = true, ["events"] = new JsonArray(days),
    ["deleted"] = new JsonObject(deleted.Select(id => KeyValuePair.Create(id, (JsonNode?)800_000_000.0))) }.ToJsonString());
string DaysOf(Pc pc) => string.Join(" ", ((JsonArray)JsonNode.Parse(File.ReadAllText(Path.Combine(pc.Data, "countdowns.json")))!["events"]!).Select(e => (string?)e!["title"]).Order());
Days(old, [], Day(ids[0], "eid"));
await old.Sync.CheckAsync(); await pc2.Sync.CheckAsync();
Check("a new list of countdowns", await Accept(pc2) && DaysOf(pc2) == "eid", old.Sync.Problem ?? pc2.Sync.Problem);
Days(pc2, [ids[0]], Day(ids[1], "trip"));
Days(old, [], Day(ids[0], "eid"), Day(ids[2], "exam"));
await pc2.Sync.CheckAsync(); await old.Sync.CheckAsync();
Check("changed on both: no choice needed", Asked(old) == "Countdowns: both+", Asked(old));
Check("both new ones stay, the deleted one is gone", await Accept(old, []) && DaysOf(old) == "exam trip", DaysOf(old));
await pc2.Sync.CheckAsync(); await Accept(pc2); await pc2.Sync.CheckAsync(); await old.Sync.CheckAsync();
Check("the same on the other PC", DaysOf(pc2) == "exam trip" && Asked(pc2) == "nothing" && Asked(old) == "nothing", DaysOf(pc2));
var late = "";
try { await pc2.Account.WriteAsync("{}", "x", [], "NEW-PC", "an-older-revision", default); } catch (ChangedOnlineException) { late = "refused"; }
Check("two PCs saving at once can't undo each other", late == "refused");
var now = (await old.Account.LatestAsync(default))!.Revision;
var race = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
{
    var pc = i % 2 == 0 ? old : pc2;
    try { return (await pc.Account.WriteAsync($"race {i}", $"print {i}", [], "PC", now, default)).Revision; } catch (ChangedOnlineException) { return null; }
}));
var winner = Array.FindIndex(race, r => r is not null);
Check("six at the same moment: one wins, and its setup is the one online", race.Count(r => r is not null) == 1
    && (await old.Account.LatestAsync(default))!.Fingerprint == $"print {winner}" && await pc2.Account.ReadAsync(default) == $"race {winner}", string.Join(",", race));
// What the race left there isn't a setup, so start over
await old.Sync.DeleteOnlineAsync();
await old.Sync.CheckAsync();
await pc2.Sync.CheckAsync();
Check("syncing goes on", old.Sync.Problem is null && pc2.Sync.Problem is null && Asked(pc2) == "nothing", Asked(pc2));

// A big setup, with a picture
Directory.CreateDirectory(Path.Combine(old.Data, "Avatar"));
var picture = new byte[9_000_000];
new Random(1).NextBytes(picture);
File.WriteAllBytes(Path.Combine(old.Data, "Avatar", "avatar.png"), picture);
await old.Sync.CheckAsync();
await pc2.Sync.CheckAsync();
await Accept(pc2);
Check("9 MB there and back", File.ReadAllBytes(Path.Combine(pc2.Data, "Avatar", "avatar.png")).SequenceEqual(picture), old.Sync.Problem ?? pc2.Sync.Problem);

Directory.Delete(Path.Combine(old.Data, "Avatar"), recursive: true);
await old.Sync.CheckAsync();
await pc2.Sync.CheckAsync();
Check("a picture taken away is taken away there too", Asked(pc2) == "Account picture: theirs" && await Accept(pc2) && !Directory.Exists(Path.Combine(pc2.Data, "Avatar")), Asked(pc2));

// Things that go wrong
wire.Down = true;
Theme(old, "later");
await old.Sync.CheckAsync();
Check("offline is said, not thrown", old.Sync.Problem?.Contains("reached") == true && !old.Sync.Busy, old.Sync.Problem);
wire.Down = false;
await old.Sync.CheckAsync();
Check("sent when back online", old.Sync.Problem is null, old.Sync.Problem);
Shortcut(pc2, "just before");
await pc2.Sync.CheckAsync();
await Accept(pc2);
await old.Sync.CheckAsync();
if (await old.Sync.AcceptAsync(old.Sync.Offer!.Online.Revision, ["Text shortcuts"], setup => SetupBackup.Stage(setup, old.Data))) SetupBackup.ApplyPending(old.Data, old.Home);
wire.Down = true;
await old.Sync.CheckAsync();                    // Grim restarted, without internet
Shortcut(old, "offline");
wire.Down = false;
await old.Sync.CheckAsync();
await pc2.Sync.CheckAsync();
Check("a change made offline right after loading still goes online", Asked(pc2) == "Text shortcuts: theirs" && await Accept(pc2) && ShortcutOf(pc2) == "offline", Asked(pc2));
Theme(old, "later still"); await old.Sync.CheckAsync();
await pc2.Sync.CheckAsync();
wire.Damage = true;
var untouched = Settings(pc2).ToJsonString();
Check("a damaged setup is refused", !await Accept(pc2) && pc2.Sync.Problem?.Contains("damaged") == true && Settings(pc2).ToJsonString() == untouched, pc2.Sync.Problem);
wire.Damage = false;

// Another app, with the same login, must not see Grim's data
var other = new HttpClient { BaseAddress = new Uri(address) };
Check("nothing without signing in", (int)(await other.GetAsync("/v1/data/setup")).StatusCode == 401);
other.DefaultRequestHeaders.Authorization = new("Bearer", await wire.LoginAsync(address, "other-app"));
Check("each app has its own data", (int)(await other.GetAsync("/v1/data/setup")).StatusCode == 404);

// A forgotten password
const string Newer = "another long password";
Check("a wrong recovery code", (await Refused(() => pc2.Account.RecoverAsync(address, "rs", "00000-00000-00000-00000-00000", Newer, _ => { }, default))).Contains("recovery code is wrong"));
var second = "";
await pc2.Account.RecoverAsync(address, "rs", recovery.ToLowerInvariant().Replace("-", " "), Newer, c => second = c, default);
await old.Sync.CheckAsync();
Check("every PC has to sign in again", old.Sync.Problem?.Contains("Sign in again") == true && !old.Account.SignedIn, old.Sync.Problem);
Check("the old password is gone", (await Refused(() => old.Account.SignInAsync(address, "rs", Password, "OLD-PC", default))).Contains("wrong"));
Check("the code worked once", second != recovery && (await Refused(() => old.Account.RecoverAsync(address, "rs", recovery, Newer, _ => { }, default))).Contains("wrong"));
await old.Account.SignInAsync(address, "rs", Newer, "OLD-PC", default);
await pc2.Account.SignInAsync(address, "rs", Newer, "NEW-PC", default);
await pc2.Sync.CheckAsync();
Check("the setup online still opens", await Accept(pc2) && (string?)Settings(pc2)["Theme"] == "later still", pc2.Sync.Problem);
await old.Sync.CheckAsync();
Check("and syncing goes on", old.Sync.Problem is null && old.Sync.Offer is null, old.Sync.Problem);

// Google as a second way in
var pc3 = New("THIRD-PC", @"E:\rs");
Check("not before it's connected", (await Refused(() => pc3.Account.SignInWithGoogleAsync(address, "THIRD-PC", Browser, default))).Contains("isn't connected"));
Check("connecting needs the password", (await Refused(() => old.Account.ConnectGoogleAsync("not the password", "OLD-PC", Browser, default))).Contains("wrong") && old.Account.SignedIn);
await old.Account.ConnectGoogleAsync(Newer, "OLD-PC", Browser, default);
Check("connected, and still signed in", await old.Account.GoogleAsync(default) == "RS@gmail.com" && await old.Account.LatestAsync(default) is not null);
await old.Account.DisconnectGoogleAsync(default);
Check("disconnected", await old.Account.GoogleAsync(default) is null && (await Refused(() => pc3.Account.SignInWithGoogleAsync(address, "THIRD-PC", Browser, default))).Contains("isn't connected"));
await old.Account.ConnectGoogleAsync(Newer, "OLD-PC", Browser, default);
await pc3.Account.SignInWithGoogleAsync(address, "THIRD-PC", Browser, default);
await pc3.Sync.CheckAsync();
Check("a new PC gets the setup with Google alone", pc3.Account.Name == "rs" && pc3.Sync.Offer is { First: true } && await Accept(pc3) && (string?)Settings(pc3)["Theme"] == "later still", pc3.Sync.Problem);
var pc4 = New("PC4", @"E:\x");
google.Sub = "someone-else";
Check("someone else's Google account", (await Refused(() => pc4.Account.SignInWithGoogleAsync(address, "PC4", Browser, default))).Contains("isn't the Google account"));
(google.Sub, google.Audience) = ("rs-1", "another-app");
Check("a sign-in for another app", (await Refused(() => pc4.Account.SignInWithGoogleAsync(address, "PC4", Browser, default))).Contains("didn't accept"));
(google.Audience, google.Nonce) = (null, "another");
Check("a sign-in from another time", (await Refused(() => pc4.Account.SignInWithGoogleAsync(address, "PC4", Browser, default))).Contains("didn't accept"));
(google.Nonce, google.Cancels) = (null, true);
Check("cancelled at Google", (await Refused(() => pc4.Account.SignInWithGoogleAsync(address, "PC4", Browser, default))).Contains("cancelled"));
google.Cancels = false;
var ticket = await GoogleTicket.AskAsync(address, Browser, default);
Check("a ticket without its secret", (await Ask("google/login", new { ticket = ticket.Ticket, secret = "guess", app = "grim", device = "x" }))!.Contains("old-ticket"));
Check("a ticket changed on the way", (await Ask("google/login", new { ticket = "x" + ticket.Ticket, secret = ticket.Secret, app = "grim", device = "x" }))!.Contains("old-ticket"));
using (var stop = new CancellationTokenSource())
{
    var stopped = false;
    try { await pc4.Account.SignInWithGoogleAsync(address, "PC4", _ => stop.CancelAfter(100), stop.Token); } catch (OperationCanceledException) { stopped = true; }
    Check("cancelled in Grim", stopped && !pc4.Account.SignedIn);
}
// Reading Google Drive: the key goes to the PC that asked, and nowhere else
var drive = await old.Account.ConnectDriveAsync(Browser, default);
Check("Drive connected", drive is { Refresh: "lasting", Access: "for-an-hour" } && drive.Until > DateTimeOffset.Now.AddMinutes(50) && page.Contains("Go back to Grim"), drive);
Check("a new key for an hour", (await old.Account.RenewDriveAsync("lasting", default)) is { Refresh: "lasting", Access: "for-an-hour" });
var off = false;
try { await old.Account.RenewDriveAsync("taken-back", default); } catch (DriveOffException) { off = true; }
Check("Google ended it", off && old.Account.SignedIn);
Check("not without the account", (await Refused(() => pc4.Account.ConnectDriveAsync(Browser, default))).Contains("signed out") && (await Ask("google/drive/refresh", new { refresh = "lasting" }))!.Contains("signed-out"));
var forLogin = await GoogleTicket.AskAsync(address, Browser, default);
var token = (string)JsonNode.Parse(Flip(File.ReadAllBytes(Path.Combine(old.Data, "account.bin"))))!["Token"]!;
using (var ask = new HttpRequestMessage(HttpMethod.Post, $"{address}/v1/google/drive") { Content = JsonContent.Create(new { ticket = forLogin.Ticket, secret = forLogin.Secret }) })
{
    ask.Headers.Authorization = new("Bearer", token);
    Check("a sign-in ticket opens no Drive", (await (await http.SendAsync(ask)).Content.ReadAsStringAsync()).Contains("old-ticket"));
}
google.Scope = "openid";
Check("the box wasn't ticked", (await Refused(() => old.Account.ConnectDriveAsync(Browser, default))).Contains("tick the box"));
google.Cancels = true;
Check("Drive cancelled at Google", (await Refused(() => old.Account.ConnectDriveAsync(Browser, default))).Contains("cancelled"));
google.Cancels = false;

// Leaving
await pc2.Sync.DeleteOnlineAsync();
Check("deleted online", pc2.Sync.Problem is null && await pc2.Account.LatestAsync(default) is null, pc2.Sync.Problem);
var session = File.ReadAllBytes(Path.Combine(pc2.Data, "account.bin"));
await pc2.Account.SignOutAsync();
Check("signed out", !pc2.Account.SignedIn && !File.Exists(Path.Combine(pc2.Data, "account.bin")));
File.WriteAllBytes(Path.Combine(pc2.Data, "account.bin"), session);
var again = New("NEW-PC", pc2.Home);
await again.Sync.CheckAsync();
Check("the old sign-in no longer works", again.Sync.Problem?.Contains("Sign in again") == true && !again.Account.SignedIn, again.Sync.Problem);
var said = "";
for (var i = 0; i < 12; i++) said = await Refused(() => again.Account.SignInAsync(address, "rs", "guess number " + i, "x", default));
Check("guessing is stopped", said.Contains("Too many"), said);
Check("a signed-in PC doesn't notice", await old.Account.LatestAsync(default) is null && old.Account.SignedIn);

Directory.Delete(root, recursive: true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

/// Stands in for Google: says yes at once, and gives what the real one would.
class FakeGoogle : IDisposable
{
    public string Sub = "rs-1";
    public string? Audience, Nonce;
    public bool Cancels;
    public string Scope = "https://www.googleapis.com/auth/drive.readonly";
    private readonly System.Net.HttpListener _web = new();
    private string _nonce = "", _back = "";

    public FakeGoogle()
    {
        _web.Prefixes.Add("http://127.0.0.1:8798/");
        _web.Start();
        _ = Task.Run(async () =>
        {
            while (_web.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await _web.GetContextAsync(); } catch { return; }
                var q = c.Request.QueryString;
                if (c.Request.Url!.AbsolutePath == "/auth")
                {
                    (_nonce, _back) = (q["nonce"] ?? "", q["redirect_uri"]!);
                    var good = q["client_id"] == "test-id" && q["response_type"] == "code"
                        && (q["scope"] == "openid email" || q["scope"] == "https://www.googleapis.com/auth/drive.readonly" && q["access_type"] == "offline" && q["prompt"]!.Contains("consent"));
                    c.Response.Redirect($"{_back}?state={Uri.EscapeDataString(q["state"]!)}&{(Cancels || !good ? "error=access_denied" : "code=the-code")}");
                }
                else if (c.Request.Url.AbsolutePath == "/twitch") c.Response.OutputStream.Write("""{"access_token":"igdb-token","expires_in":5000000}"""u8);
                else if (c.Request.Url.AbsolutePath == "/igdb/games")
                {
                    var ask = await new StreamReader(c.Request.InputStream).ReadToEndAsync();
                    if (c.Request.Headers["Authorization"] != "Bearer igdb-token" || ask.Contains("id = 500")) c.Response.StatusCode = 500;
                    c.Response.OutputStream.Write("""[{"id":72,"name":"Portal 2","external_games":[{"uid":"620","external_game_source":1}]}]"""u8);
                }
                else
                {
                    var form = System.Web.HttpUtility.ParseQueryString(await new StreamReader(c.Request.InputStream).ReadToEndAsync());
                    if (form["grant_type"] == "refresh_token")
                    {
                        if (form["refresh_token"] != "lasting") { c.Response.StatusCode = 400; c.Response.OutputStream.Write("""{"error":"invalid_grant"}"""u8); }
                        else c.Response.OutputStream.Write("""{"access_token":"for-an-hour","expires_in":3599}"""u8);
                        c.Response.Close();
                        continue;
                    }
                    if (form["code"] != "the-code" || form["client_id"] != "test-id" || form["client_secret"] != "test-secret" || form["redirect_uri"] != _back) c.Response.StatusCode = 400;
                    var claims = new JsonObject { ["iss"] = "https://accounts.google.com", ["aud"] = Audience ?? "test-id", ["sub"] = Sub, ["email"] = "RS@gmail.com",
                        ["nonce"] = Nonce ?? _nonce, ["exp"] = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds() };
                    var token = "x." + Convert.ToBase64String(Encoding.UTF8.GetBytes(claims.ToJsonString())).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".x";
                    c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(new JsonObject { ["id_token"] = token, ["scope"] = Scope, ["refresh_token"] = "lasting", ["access_token"] = "for-an-hour", ["expires_in"] = 3599 }.ToJsonString()));
                }
                c.Response.Close();
            }
        });
    }

    public void Dispose() => _web.Close();
}

record Pc(string Data, string Home, OwnAccount Account, SetupSync Sync);

/// The way to the service: remembers what was sent, and can be cut or damage what comes back.
class Wire() : DelegatingHandler(new HttpClientHandler { UseProxy = false })
{
    public bool Down, Damage;
    public int Puts;
    public readonly List<string> Sent = [];
    private string? _login;

    /// Signs in as another app with what Grim sent.
    public async Task<string> LoginAsync(string address, string app)
    {
        using var http = new HttpClient();
        var body = _login!.Replace("\"app\":\"grim\"", $"\"app\":\"{app}\"");
        return (string)(await (await http.PostAsync($"{address}/v1/login", new StringContent(body))).Content.ReadFromJsonAsync<JsonObject>())!["token"]!;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage ask, CancellationToken ct)
    {
        if (Down) throw new HttpRequestException("offline");
        var body = ask.Content is null ? "" : Encoding.UTF8.GetString(await ask.Content.ReadAsByteArrayAsync(ct));
        if (body.Length < 1_000_000) Sent.Add(ask.Headers + body);
        var answer = await base.SendAsync(ask, ct);
        if (ask.Method == HttpMethod.Put && answer.IsSuccessStatusCode) Puts++;
        if (ask.RequestUri!.AbsolutePath.EndsWith("/login") && answer.IsSuccessStatusCode) _login = body;
        if (Damage && ask.RequestUri.AbsolutePath.EndsWith("/content"))
        {
            var bytes = await answer.Content.ReadAsByteArrayAsync(ct);
            bytes[bytes.Length / 2] ^= 1;
            answer.Content = new ByteArrayContent(bytes);
        }
        return answer;
    }
}
