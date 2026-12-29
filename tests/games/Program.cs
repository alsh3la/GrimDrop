using System.Text;
using Drop;

int passed = 0, failed = 0;
void Check(string what, bool ok, object? got = null)
{
    if (ok) { passed++; return; }
    failed++;
    Console.WriteLine($"FAILED  {what}{(got is null ? "" : $"  (got {got})")}");
}
string Names(IEnumerable<InstalledGame> games) => string.Join(", ", games.Select(g => g.Name).Order(StringComparer.Ordinal));

var root = Directory.CreateTempSubdirectory("grim-games").FullName;
string In(params string[] parts) => Path.Combine([root, .. parts]);
string Put(string path, string text = "") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); return path; }
string Quoted(string path) => path.Replace("\\", "\\\\");

// MARK: Steam: two libraries, one of them on a drive that's gone
string steam = In("Steam"), second = In("Drive D", "SteamLibrary");
Put(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), $$"""
    // Valve writes this
    "libraryfolders"
    {
        "contentstatsid"  "-42"
        "0" { "path" "{{Quoted(steam)}}"  "apps" { "620" "123" } }
        "1" { "path" "{{Quoted(second)}}" }
        "2" { "path" "{{Quoted(In("gone"))}}" }
    }
    """);
void App(string library, string id, string name, string dir, string more = "\"StateFlags\" \"4\"", bool folder = true)
{
    Put(Path.Combine(library, "steamapps", $"appmanifest_{id}.acf"), $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"name\"\t\t\"{name}\"\n\t\"installdir\"\t\t\"{dir}\"\n\t{more}\n}}\n");
    if (folder) Directory.CreateDirectory(Path.Combine(library, "steamapps", "common", dir));
}
App(steam, "620", "Portal 2", "Portal 2", "\"StateFlags\" \"4\" \"LastPlayed\" \"1766000000\"");
App(second, "1091500", "Cyberpunk 2077™", "Cyberpunk 2077", "\"StateFlags\" \"1030\" \"LastPlayed\" \"0\"");    // updating
App(second, "10", "The \\\"Quoted\\\" Game", "Quoted");
App(steam, "11", "Still downloading", "Downloading", "\"StateFlags\" \"1026\"");
App(steam, "12", "Folder deleted", "Deleted", folder: false);
App(steam, "228980", "Steamworks Common Redistributables", "Steamworks Shared");
App(steam, "2805730", "Proton 9.0", "Proton 9.0");
Put(Path.Combine(steam, "steamapps", "appmanifest_13.acf"), "\"AppState\" { \"appid\" \"13");
Put(Path.Combine(steam, "steamapps", "appmanifest_14.acf"), "");
var fromSteam = InstalledGames.FromSteam(steam);
Check("Steam's games", Names(fromSteam) == "Cyberpunk 2077, Portal 2, The \"Quoted\" Game", Names(fromSteam));
Check("last played", fromSteam.Single(g => g.Id == "620").Played == DateTimeOffset.FromUnixTimeSeconds(1766000000) && fromSteam.Single(g => g.Id == "1091500").Played is null);
Check("Steam's folder", fromSteam.Single(g => g.Id == "1091500").Folder == Path.Combine(second, "steamapps", "common", "Cyberpunk 2077"));
var old = In("OldSteam");
Put(Path.Combine(old, "steamapps", "libraryfolders.vdf"), $"\"LibraryFolders\" {{ \"TimeNextStatsReport\" \"1\" \"1\" \"{Quoted(second)}\" }}");
Check("the older list of libraries", InstalledGames.FromSteam(old).Count == 2);
Check("no Steam", InstalledGames.FromSteam(In("nothing")).Count == 0);
var deep = new StringBuilder(); for (var i = 0; i < 5000; i++) deep.Append("\"a\" { ");
var refused = false;
try { Vdf.Parse(deep.ToString()); } catch (FormatException) { refused = true; }
Check("endless levels are refused", refused);

// MARK: Epic
var manifests = In("Manifests");
void Item(string file, string id, string name, string folder, string more)
{
    Directory.CreateDirectory(folder);
    Put(Path.Combine(manifests, file), $$"""{"AppName":"{{id}}","DisplayName":"{{name}}","InstallLocation":"{{Quoted(folder)}}"{{more}}}""");
}
Put(In("Epic", "rocketleague", "Binaries", "RocketLeague.exe"));
Item("a.item", "Sugar", "Rocket League®", In("Epic", "rocketleague"), ""","LaunchExecutable":"Binaries/RocketLeague.exe","AppCategories":["public","games"],"MainGameAppName":"Sugar" """);
Item("b.item", "UE_5.6", "Unreal Engine", In("Epic", "UE"), ""","AppCategories":["public","engines"]""");
Item("c.item", "Pass", "Season Pass", In("Epic", "rocketleague2"), ""","AppCategories":["games","addons"],"MainGameAppName":"Sugar" """);
Item("d.item", "Half", "Half There", In("Epic", "half"), ""","bIsIncompleteInstall":true""");
Item("e.item", "Out", "Outside", In("Epic", "outside"), ""","LaunchExecutable":"../rocketleague/Binaries/RocketLeague.exe" """);
Put(Path.Combine(manifests, "f.item"), "{ broken"); Put(Path.Combine(manifests, "g.item"), "[]");
var epic = InstalledGames.FromEpic(manifests);
Check("Epic's games", Names(epic) == "Outside, Rocket League", Names(epic));
Check("Epic's program", epic.Single(g => g.Id == "Sugar").Exe is { } launch && File.Exists(launch));
Check("a program outside the game's folder is ignored", epic.Single(g => g.Id == "Out").Exe is null);

// MARK: GOG
Put(In("GOG", "Witcher", "witcher3.exe"));
var gog = InstalledGames.FromGog([
    new("1", "The Witcher 3", In("GOG", "Witcher"), In("GOG", "Witcher", "witcher3.exe"), ""),
    new("2", "An add-on", In("GOG", "Witcher"), null, "1"),
    new("3", "Uninstalled", In("GOG", "Gone"), null, null),
    new("4", null, null, null, null)]);
Check("GOG's games", Names(gog) == "The Witcher 3" && gog[0].Exe is not null, Names(gog));

// MARK: Xbox: one drive with the usual folder, one with a folder of its own
string c = In("C"), d = In("D");
Put(Path.Combine(c, "XboxGames", "Forza Horizon 5", "Content", "ForzaHorizon5.exe"));
Put(Path.Combine(c, "XboxGames", "Forza Horizon 5", "Content", "MicrosoftGame.config"),
    """<?xml version="1.0"?><Game configVersion="1"><Identity Name="Microsoft.624F8B84B80" Publisher="x"/><ExecutableList><Executable Name="ForzaHorizon5.exe" Id="Game"/></ExecutableList><ShellVisuals DefaultDisplayName="Forza Horizon 5"/></Game>""");
Put(Path.Combine(c, "XboxGames", "GameSave", "Content", "readme.txt"));
Put(Path.Combine(d, "My Games", "Sea of Thieves", "Content", "MicrosoftGame.config"), """<Game><Identity Name="SoT"/><ShellVisuals DefaultDisplayName="ms-resource:AppName"/></Game>""");
Put(Path.Combine(d, "My Games", "Evil", "Content", "MicrosoftGame.config"), """<!DOCTYPE x [<!ENTITY e SYSTEM "file:///etc/passwd">]><Game>&e;</Game>""");
byte[] Root(params string[] folders) => [.. "RGBX"u8, .. BitConverter.GetBytes(folders.Length), .. Encoding.Unicode.GetBytes(string.Concat(folders.Select(f => f + "\0")))];
File.WriteAllBytes(Path.Combine(d, ".GamingRoot"), Root("My Games", "..\\C\\XboxGames"));
var xbox = InstalledGames.FromXbox([c, d, In("E")]);
Check("Xbox's games", Names(xbox) == "Forza Horizon 5, Sea of Thieves", Names(xbox));
Check("Xbox's program", xbox.Single(g => g.Name.StartsWith("Forza")).Exe is not null);

// MARK: One list with Game Boost
InstalledGame[] installed =
[
    new("steam", "1", "Big Game", @"D:\Steam\steamapps\common\Big"),
    new("steam", "2", "Big Game 2", @"D:\Steam\steamapps\common\Big 2", Played: DateTimeOffset.FromUnixTimeSeconds(100)),
    new("epic", "x", "The same folder", @"d:\steam\steamapps\common\big\"),
];
(string, string)[] boost =
[
    (@"D:\STEAM\steamapps\common\Big\bin\big.exe", "big"),
    (@"D:\Steam\steamapps\common\Big\launcher.exe", "launcher"),
    (@"E:\Mine\mine.exe", "Mine"), (@"e:\mine\MINE.exe", "Mine again"), (@"E:\Gone\gone.exe", "Gone"),
];
var mine = InstalledGames.KeyOf(@"E:\Mine\mine.exe");
var games = InstalledGames.Combine(installed, boost, new HashSet<string> { "steam:2" },
    new Dictionary<string, DateTimeOffset> { ["steam:1"] = DateTimeOffset.FromUnixTimeSeconds(5), ["steam:2"] = DateTimeOffset.FromUnixTimeSeconds(50) }, p => !p.Contains("Gone"));
Check("each game once", string.Join(",", games.Select(g => g.Key)) == $"steam:1,steam:2,{mine}", string.Join(",", games.Select(g => g.Key)));
Check("Game Boost's program goes with its game", games[0].BoostPath == boost[0].Item1 && games[0].Exe == boost[0].Item1 && games[1].BoostPath is null);
Check("hidden", games[1].Hidden && !games[0].Hidden);
Check("the later time counts", games[0].Played?.ToUnixTimeSeconds() == 5 && games[1].Played?.ToUnixTimeSeconds() == 100);
Check("whose program it is", InstalledGames.Owner(games, @"d:\steam\steamapps\common\big 2\x.exe")?.Key == "steam:2"
    && InstalledGames.Owner(games, @"E:\MINE\mine.exe")?.Key == mine && InstalledGames.Owner(games, @"E:\Mine\other.exe") is null);

// MARK: EA, Ubisoft, Battle.net and Riot
string ea = In("EA", "Battle"), ubi = In("Ubi", "Anno 1800"), wow = In("Blizzard", "WoW"), riot = In("Riot Games", "VALORANT", "live");
foreach (var f in new[] { ubi, wow, riot, In("Bad"), In("Client"), In("Old EA") }) Directory.CreateDirectory(f);
Put(Path.Combine(ea, "__Installer", "installerdata.xml"), "<DiPManifest version=\"4.0\"><contentIDs><contentID> 1042 </contentID></contentIDs><gameTitles><gameTitle locale=\"en_US\">Battle™ One</gameTitle></gameTitles></DiPManifest>");
Put(Path.Combine(ea, "battle.exe"));
Put(In("Bad", "__Installer", "installerdata.xml"), "<!DOCTYPE x [<!ENTITY a \"b\">]><x><contentID>&a;</contentID></x>");
InstalledGames.AppEntry[] apps =
[
    new("{1}", null, ea, "x", $"\"{Path.Combine(ea, "battle.exe")}\",0"),
    new("Steam App 5", "On Steam", ea, "steam"),
    new("{2}", "Bad file", In("Bad"), null),
    new("{3}", "Old EA game", In("Old EA"), @"""C:\Program Files\Common Files\EAInstaller\Old\Cleanup.exe"" uninstall_game"),
    new("{4}", "Some program", In("Client"), "uninstall.exe"),
    new("Uplay Install 4553", "Anno 1800", null, "uplay"),
    new("World of Warcraft", "World of Warcraft", wow, @"""C:\ProgramData\Battle.net\Agent\Blizzard Uninstaller.exe"" --lang=enUS --uid=wow --displayname=""World of Warcraft"""),
    new("Battle.net", "Battle.net", In("Client"), @"""C:\ProgramData\Battle.net\Agent\Blizzard Uninstaller.exe"" --lang=enUS --uid=battle.net"),
    new("Riot Game valorant.live", "VALORANT", riot, "RiotClientServices.exe --uninstall-product=valorant"),
    new("Riot Game Riot_Client.", "Riot Client", In("Client"), "RiotClientServices.exe"),
];
var eaGames = InstalledGames.FromEa(apps);
Check("EA's games", Names(eaGames) == "Bad file, Battle One, Old EA game", Names(eaGames));
Check("EA's id and program", eaGames[0] is { Id: "1042", Exe: not null } && eaGames[1].Id == "{2}", eaGames[0]);
var ubiGames = InstalledGames.FromUbisoft([("4553", ubi), ("1", In("nowhere")), ("2", null), ("9", In("Ubi"))], apps);
Check("Ubisoft's games", Names(ubiGames) == "Anno 1800, Ubi", Names(ubiGames));
Check("Battle.net's games", InstalledGames.FromBattleNet(apps) is [{ Id: "wow", Name: "World of Warcraft" }]);
Check("Riot's games", InstalledGames.FromRiot(apps) is [{ Id: "valorant.live", Name: "VALORANT" }]);

// MARK: Play
string? Start(string source, string id, string? exe = null, string? picked = null, string folder = @"D:\G") =>
    InstalledGames.Start(new($"{source}:{id}", source, id, "G", folder, exe, null, null, false), picked, p => !p.Contains("gone") && !p.Contains("helper") || p.Contains("Forza"))?.Target;
Check("play with the launcher", Start("steam", "620", @"D:\G\a.exe") == "steam://rungameid/620" && Start("ubisoft", "4553") == "uplay://launch/4553/0"
    && Start("epic", "Su gar&x") == "com.epicgames.launcher://apps/Su%20gar%26x?action=launch&silent=true");
Check("play with the program", Start("gog", "1", @"D:\G\a.exe") == @"D:\G\a.exe" && Start("riot", "x") is null && Start("ea", "1", @"D:\gone.exe") is null);
Check("Xbox's own starter", Start("xbox", "F", @"D:\G\a.exe", folder: "Forza")?.EndsWith("gamelaunchhelper.exe") == true && Start("xbox", "F", @"D:\G\a.exe") == @"D:\G\a.exe");
Check("the picked .exe wins, while it's there", Start("steam", "620", picked: @"E:\p.exe") == @"E:\p.exe" && Start("steam", "620", picked: @"E:\gone.exe") == "steam://rungameid/620"
    && Start("steam", "620", picked: @"E:\p.bat") == "steam://rungameid/620" && Start("steam", "6;0") is null);

// MARK: What stays open for max performance
Check("the game's launcher stays, others close", InstalledGames.IsLauncherOf("steam", @"C:\Steam\Steam.exe") && !InstalledGames.IsLauncherOf("steam", @"C:\Epic\EpicGamesLauncher.exe")
    && InstalledGames.IsLauncherOf("battlenet", @"C:\B\Battle.net.exe") && !InstalledGames.IsLauncherOf("steam", @"C:\chrome.exe"));
Check("a game added by hand keeps every launcher", InstalledGames.IsLauncherOf("added", @"C:\Steam\steam.exe") && InstalledGames.IsLauncherOf("added", @"C:\upc.exe") && !InstalledGames.IsLauncherOf("added", @"C:\chrome.exe"));
Check("the game's own programs", InstalledGames.IsPartOf(@"D:\G", null, @"d:\g\bin\x.exe") && !InstalledGames.IsPartOf(@"D:\G", null, @"D:\G2\x.exe")
    && InstalledGames.IsPartOf("", @"E:\a.exe", @"e:\A.exe") && !InstalledGames.IsPartOf("", null, @"E:\b.exe") && !InstalledGames.IsPartOf(@"E:\", null, @"E:\chrome.exe"));

// MARK: The same game?
string? Match(string name, params string[] results) => ArtworkSources.Match(name, results.Select((r, i) => (i.ToString(), r)).ToList());
Check("the exact name wins", Match("Portal 2", "Portal", "Portal 2", "Portal 2 Deluxe Edition") == "1");
Check("signs and accents don't matter", Match("Pokémon: Let’s Go & Win", "POKEMON™ - Lets go and win") == "0");
Check("the edition doesn't matter", Match("The Witcher 3: Wild Hunt - Game of the Year Edition", "The Witcher 3: Wild Hunt", "The Witcher 2") == "0");
Check("another game doesn't match", Match("Metro", "Metro 2033", "Metro Exodus") is null && Match("Doom", "Doom II") is null && Match("™", "a") is null);
Check("two with the same name: neither", Match("Prey", "Prey", "Prey") is null);

// MARK: Artwork, against a stand-in for Steam and SteamGridDB
byte[] jpg = [0xFF, 0xD8, 0xFF, 1], png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 2];
Check("pictures by their content", ArtworkSources.TypeOf(jpg) == ".jpg" && ArtworkSources.TypeOf(png) == ".png"
    && ArtworkSources.TypeOf("RIFF1234WEBPVP8 "u8) == ".webp" && ArtworkSources.TypeOf("<svg></svg>"u8) is null && ArtworkSources.TypeOf([]) is null);
Check("only their own servers", ArtworkSources.Allowed("https://shared.fastly.steamstatic.com/a.jpg") && ArtworkSources.Allowed("https://cdn2.steamgriddb.com/a.png")
    && !ArtworkSources.Allowed("http://cdn2.steamgriddb.com/a.png") && !ArtworkSources.Allowed("https://steamstatic.com.evil.com/a") && !ArtworkSources.Allowed("https://evilsteamstatic.com/a")
    && !ArtworkSources.Allowed("https://cdn2.steamgriddb.com:8443/a") && !ArtworkSources.Allowed("file:///c:/a.png"));

string data = In("Grim"), cache = Path.Combine(steam, "appcache", "librarycache");
void Picture(string path, byte[] bytes) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, bytes); }
Picture(Path.Combine(cache, "620", "library_600x900.jpg"), jpg);
Picture(Path.Combine(cache, "620", new string('a', 40), "library_hero_japanese.jpg"), [.. jpg, 9]);
Picture(Path.Combine(cache, "620", "library_hero_blur.jpg"), jpg);
Check("what Steam saved", string.Join(",", ArtworkSources.Saved(steam, "620").Select(i => i.Kind)) == "cover,background" && ArtworkSources.Saved(steam, "..").Count == 0);

var web = new Web(jpg, png);
string? key = null;
var playing = false;
Artwork New() => new(data, new ArtworkSources(new HttpClient(web), () => key), () => steam, () => !playing);
LibraryGame Game(string source, string id, string name) => new($"{source}:{id}", source, id, name, "x", null, null, null, false);
var portal = Game("steam", "620", "Portal 2");
var witcher = Game("gog", "77", "The Witcher 3: Wild Hunt - Complete Edition");
var fan = Game("epic", "fan", "Fan Game");
var tool = Game("steam", "900", "Tool");
LibraryGame[] mineAll = [portal, witcher, fan, tool];

var art = New();
playing = true;
await art.UpdateAsync(mineAll);
Check("nothing is fetched while playing", web.Asked.Count == 0 && art.Get(portal.Key, "cover") is null);
playing = false;
art.SetOnline(false);
await art.UpdateAsync(mineAll);
Check("offline: only what Steam saved", web.Asked.Count == 0 && art.Get(portal.Key, "cover") is { Source: "steam" } && art.Get(witcher.Key, "cover") is null);
art.SetOnline(true);
await art.UpdateAsync(mineAll);
string Kinds(LibraryGame g) => string.Join(",", ArtKind.All.Where(k => art.Get(g.Key, k) is not null));
Check("Steam's store fills the rest", Kinds(portal) == "cover,banner,background,logo", Kinds(portal));
Check("games from elsewhere by name", Kinds(witcher) == "cover,banner,background", Kinds(witcher));
Check("a game Steam doesn't sell stays plain", Kinds(fan) == "" && art.Problem is null, art.Problem);
Check("programs are told apart", art.IsSoftware(tool) && !art.IsSoftware(portal));
var asked = web.Asked.Count;
await art.UpdateAsync(mineAll);
Check("not asked again right away", web.Asked.Count == asked, web.Asked.Count - asked);

key = "wrong";
await art.UpdateAsync(mineAll, force: true);
Check("a wrong key is told", art.Problem?.Contains("key") == true, art.Problem);
key = "good";
await art.UpdateAsync(mineAll, force: true);
Check("SteamGridDB fills what's left", art.Get(fan.Key, "cover") is { Source: "steamgriddb", Author: "Ann" }, Kinds(fan));
Check("the key goes only to SteamGridDB", web.KeySentTo.SetEquals(["www.steamgriddb.com"]), string.Join(",", web.KeySentTo));

IReadOnlyList<Artwork.Candidate> shown = [];
string? note = null;
await art.FindAsync(portal, "cover", null, (items, _, n) => (shown, note) = (items, n));
Check("the picker shows all three sources", shown.Count == 3 && note is null && shown.All(c => File.Exists(Path.Combine(art.Folder, c.File))), $"{shown.Count} {note}");
Check("choosing", await art.PickAsync(portal.Key, shown.Single(c => c.Image.Source == "steamgriddb").Id) is null
    && art.IsPicked(portal.Key, "cover") && art.Get(portal.Key, "cover")!.Source == "steamgriddb");
Check("a choice that's gone", await art.PickAsync(portal.Key, 9999) is not null);
art.StopFinding();
Check("the small pictures are removed", !Directory.Exists(Path.Combine(art.Folder, "preview")));
await art.FindAsync(portal, "cover", "zzz", (items, _, n) => (shown, note) = (items, n));
Check("nothing found is told", shown.Count == 0 && note?.StartsWith("Nothing found") == true, note);

Picture(In("own.png"), png);
Put(In("page.png"), "<html>");
Check("your own picture", await art.UseFileAsync(fan.Key, "logo", In("own.png")) is null && art.Get(fan.Key, "logo") is { Source: "own" });
Check("not a picture", await art.UseFileAsync(fan.Key, "cover", In("page.png")) is not null && !art.IsPicked(fan.Key, "cover"));
art = New();
Check("remembered after a restart", art.IsPicked(portal.Key, "cover") && art.IsPicked(fan.Key, "logo") && Kinds(witcher) == "cover,banner,background");

// MARK: Artwork in a backup, brought to another PC
var backup = SetupBackup.Make(data, "/home/a", "PC", false, null);
var evil = "../../evil.png";
backup["artwork"]![evil] = Convert.ToBase64String(png);
data = In("Other PC", "Grim");
SetupBackup.Stage(backup, SetupMade(data));
Check("restored", SetupBackup.ApplyPending(data, "/home/b"), SetupBackup.Error);
art = New();
Check("your own picture comes along", art.Get(fan.Key, "logo") is { Source: "own" });
Check("found pictures don't, and nothing lands elsewhere", art.Get(witcher.Key, "cover") is null && !File.Exists(In("evil.png")) && !File.Exists(In("Other PC", "evil.png")));
await art.UpdateAsync([portal]);
Check("a chosen one is fetched again", art.Get(portal.Key, "cover") is { Source: "steamgriddb" } && art.IsPicked(portal.Key, "cover"));
art.Unpick(portal.Key, "cover");
await art.UpdateAsync([portal]);
Check("back to automatic", art.Get(portal.Key, "cover") is { Source: "steam" } && !art.IsPicked(portal.Key, "cover"));

web.Down = true;
art = New();
await art.UpdateAsync([witcher]);
Check("no connection is told, and nothing breaks", art.Problem is not null && !art.Busy, art.Problem);

static string SetupMade(string folder) { Directory.CreateDirectory(folder); return folder; }

Directory.Delete(root, true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

/// Answers like Steam and SteamGridDB do.
sealed class Web(byte[] jpg, byte[] png) : HttpMessageHandler
{
    public readonly List<string> Asked = [];
    public readonly HashSet<string> KeySentTo = [];
    public bool Down;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
        lock (Asked) Asked.Add(url);
        if (Down) throw new HttpRequestException("down");
        var key = request.Headers.Authorization?.Parameter;
        if (key is not null) lock (KeySentTo) KeySentTo.Add(request.RequestUri.Host);

        HttpResponseMessage Json(string json) => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) };
        HttpResponseMessage Picture(byte[] data) => new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        HttpResponseMessage None() => new(System.Net.HttpStatusCode.NotFound) { Content = new StringContent("<html>") };
        string Item(int id, string name, int type) => $$"""{"success":1,"appid":{{id}},"name":"{{name}}","type":{{type}},"assets":{"asset_url_format":"steam/apps/{{id}}/${FILENAME}?t=1","library_capsule":"c.jpg","library_capsule_2x":"c2.jpg","header":"h.jpg","library_hero":"b.jpg"} }""";

        HttpResponseMessage answer;
        if (url.Contains("GetItems"))
            answer = Json("""{"response":{"store_items":[""" + string.Join(",", new[] { (620, "Portal 2", 0), (292030, "The Witcher 3: Wild Hunt", 0), (900, "Tool", 6) }
                .Where(i => url.Contains($"\"appid\":{i.Item1}}}")).Select(i => Item(i.Item1, i.Item2, i.Item3)).Append("""{"success":15,"appid":0}""")) + "]}}");
        else if (url.Contains("storesearch"))
            answer = Json(url.Contains("Witcher") ? """{"items":[{"type":"app","id":292030,"name":"The Witcher 3: Wild Hunt"},{"type":"sub","id":5,"name":"The Witcher 3"}]}"""
                : url.Contains("Portal") ? """{"items":[{"type":"app","id":620,"name":"Portal 2"}]}""" : """{"total":0,"items":[]}""");
        else if (request.RequestUri.Host == "www.steamgriddb.com")
            answer = key != "good" ? new(System.Net.HttpStatusCode.Unauthorized)
                : url.Contains("autocomplete") ? Json(url.Contains("Fan") ? """{"data":[{"id":42,"name":"Fan Game"}]}""" : """{"data":[]}""")
                : url.Contains("/grids/game/42?") || url.Contains("/grids/steam/620?")
                    ? Json("""{"data":[{"id":1,"url":"https://evil.example/x.png"},{"id":2,"url":"https://cdn2.steamgriddb.com/grid/2.png","thumb":"https://cdn2.steamgriddb.com/thumb/2.png","author":{"name":"Ann"}}]}""") : None();
        else if (url.EndsWith("/620/logo.png")) answer = Picture(png);
        else if (url.EndsWith("/logo.png")) answer = None();
        else if (request.RequestUri.Host.EndsWith("steamstatic.com")) answer = Picture([.. jpg, (byte)url.Length, (byte)url[^8]]);
        else if (request.RequestUri.Host == "cdn2.steamgriddb.com") answer = Picture([.. png, 7]);
        else throw new InvalidOperationException("Asked a server it shouldn't: " + url);
        return Task.FromResult(answer);
    }
}
