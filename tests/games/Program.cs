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

// MARK: Details, against stand-ins for Steam and the account service
web = new Web(jpg, png);
data = In("Details", "Grim");
Directory.CreateDirectory(data);
playing = false;
key = null;
var service = new Service();
bool signedIn = false, online = true;
var sources = new GameInfoSources(new ArtworkSources(new HttpClient(web), () => null)) { Service = service.Ask, HasService = () => signedIn };
GameDetails Details() => new(data, Path.Combine(data, "Artwork"), sources, () => !playing, () => online) { Pause = TimeSpan.Zero };
var details = Details();
GameInfo? Info(LibraryGame g) => details.Get(g)?.Info;
int Times(string part) => web.Asked.Count(u => u.Contains(part));

playing = true;
await details.UpdateAsync([portal]);
await details.OpenAsync(portal);
(playing, online) = (false, false);
await details.UpdateAsync([portal]);
Check("details: nothing while playing or with looking online off", web.Asked.Count == 0 && details.Get(portal) is null);
online = true;
await details.UpdateAsync([portal, witcher, fan]);
Check("details from Steam", Info(portal) is { Name: "Portal 2", Released: "18 April 2011", Coming: false } p2 && p2.Developers.SequenceEqual(["Valve"]) && p2.Genres.SequenceEqual(["Action", "Adventure"]), Info(portal)?.Released);
Check("the text is plain", Info(portal)!.About == "Think & <play>\n\n• With portals\n• With friends\n\nThe end", Info(portal)!.About);
Check("requirements", string.Join("|", Info(portal)!.Minimum.Select(n => n.Name + "=" + n.Value)) == "OS=Windows 7|Memory=2 GB: at least|=A mouse" && Info(portal)!.Recommended.Count == 0, string.Join("|", Info(portal)!.Minimum.Select(n => n.Name + "=" + n.Value)));
Check("scores and links", string.Join("|", Info(portal)!.Scores.Select(s => s.Value + " " + s.About)) == "98% Overwhelmingly Positive, 400,000 reviews|95 out of 100" && Info(portal)!.Links.Select(l => l.Name).SequenceEqual(["Steam"]), string.Join("|", Info(portal)!.Scores.Select(s => s.Value + " " + s.About)));
Check("screenshots, only from Steam's servers", Info(portal)!.Shots is [{ File: { } shotFile }] && File.Exists(Path.Combine(data, "Artwork", shotFile)));
Check("games from elsewhere by name", Info(witcher)?.Name == "The Witcher 3: Wild Hunt");
Check("an unknown one stays unknown", details.Get(fan) is { Info: null, Full: false });
Check("signed out, the service isn't asked", service.Asked.Count == 0);
var before = web.Asked.Count;
details = Details();
await details.UpdateAsync([portal, witcher, fan]);
await details.OpenAsync(portal);
Check("saved, and not asked again", web.Asked.Count == before && Info(portal)?.Shots[0].File is not null);
Check("a screenshot in full size", await details.LargeAsync(portal, 0) is { } largeFile && File.Exists(Path.Combine(data, "Artwork", largeFile)) && await details.LargeAsync(portal, 5) is null);

signedIn = true;
await details.UpdateAsync([portal, witcher, fan], force: true);
Check("signed in, IGDB adds to it", Info(portal)!.Sources.Select(s => s.Name).SequenceEqual(["Steam", "IGDB"]) && Info(portal)!.Scores.Any(s => s is { From: "IGDB players", Value: "91" })
    && Info(portal)!.Links.Any(l => l.Name == "Wikipedia") && Info(portal)!.Links.All(l => l.Url.StartsWith("https:")), string.Join(",", Info(portal)!.Links.Select(l => l.Name)));
Check("GameBrain only for what the others don't have", Info(fan) is { Name: "Fan Game", Released: "1 February 2020" } fanInfo && fanInfo.Scores is [{ Value: "80" }] && service.Asked.Count(a => a.StartsWith("gamebrain")) == 2, string.Join(" ", service.Asked));
service.Trouble = new(true, "limit");
var prey = Game("gog", "5", "Prey");
await details.UpdateAsync([prey]);
Check("IGDB used up: GameBrain isn't spent on it", details.Get(prey) is { Info: null, Full: false } && !service.Asked.Any(a => a == "gamebrain?name=Prey"));
service.Trouble = null;
await details.UpdateAsync([prey], force: true);
Check("two games with one name: neither", details.Get(prey) is { Info: null });

// Where to buy
await details.OpenAsync(portal);
Check("prices by the number on Steam", details.Price(portal) is { Stores: "9.99", StoresLow: "0.99", Keyshops: null, Currency: "USD", Url: "https://gg.deals/game/portal-2/" }, details.Price(portal));
var pricesAsked = service.Asked.Count;
await details.OpenAsync(portal);
Check("prices aren't asked for twice", service.Asked.Count == pricesAsked);
await details.OpenAsync(witcher);
Check("a price from another address isn't shown", service.Asked.Contains("ggdeals?steam=292030") && details.Price(witcher) is null);
await details.OpenAsync(fan);
Check("by name, only for the same name", service.Asked.Contains("ggdeals?slug=fan-game") && details.Price(fan) is null);

// The wishlist
GameWishlist Wishlist(string folder) => new(folder, details, sources, () => !playing, () => online) { Pause = TimeSpan.Zero };
IReadOnlyList<(GameChoice Choice, string? File)> choices = [];
var wishes = Wishlist(data);
await details.FindAsync("Portal", (items, _, n) => (choices, note) = (items, n));
Check("a found game goes on the wishlist, once", wishes.Add(details.Found(0)!) is null && wishes.Add(details.Found(0)!) is null && wishes.Games is [{ Key: "steam:620", Name: "Portal 2" }] && wishes.Has(new(Igdb: "72")) && details.Found(9) is null);
playing = true;
await wishes.UpdateAsync();
Check("nothing is looked up while playing", wishes.Games[0].Genres.Count == 0 && !wishes.Priced(wishes.Games[0]));
playing = false;
await wishes.UpdateAsync();
var wish = wishes.Games[0];
Check("its category, date, page, cover and price", wish.Genres.SequenceEqual(["Action", "Adventure"]) && wish is { Released: "18 April 2011", Coming: false, Page: "https://store.steampowered.com/app/620/" }
    && wishes.Cover(wish) is { } wishCover && File.Exists(Path.Combine(data, "Artwork", wishCover)) && wishes.Price(wish) is { Stores: "9.99" }, string.Join(",", wish.Genres));
before = web.Asked.Count;
await wishes.UpdateAsync();
Check("not asked for again", web.Asked.Count == before);
wishes = Wishlist(data);
Check("remembered after a restart", wishes.Games is [{ Key: "steam:620", Genres.Count: 2 }]);
service.Trouble = new(true, "limit");
await wishes.UpdateAsync();
Check("no prices: it says so, and the game stays", wishes.Problem is not null && !wishes.Busy && wishes.Games.Count == 1);
service.Trouble = null;
var wishBackup = SetupBackup.Make(data, "/home/a", "PC", false, null);
Check("the wishlist goes in the backup, when it was looked up doesn't", wishBackup["files"]!["wishlist.json"] is System.Text.Json.Nodes.JsonObject wishFile && wishFile.ContainsKey("Games") && !wishFile.ContainsKey("Looked"));
var odd = In("Wishes", "Grim");
Directory.CreateDirectory(odd);
File.WriteAllText(Path.Combine(odd, "wishlist.json"), """{"Games":[null,{"Key":"steam:../x","Name":"A","Steam":"../x"},{"Key":"steam:5","Name":"B","Steam":"5","Page":"file:///c:/x"}],"Looked":null}""");
Check("a broken file breaks nothing", Wishlist(odd).Games is [{ Name: "B", Page: null, Genres.Count: 0 }]);
wishes.Remove("steam:620");
Check("removed", wishes.Games.Count == 0 && Wishlist(data).Games.Count == 0);

// Correcting
await details.FindAsync("Prey", (items, _, n) => (choices, note) = (items, n));
Check("choices with year and studio", string.Join("|", choices.Select(c => $"{c.Choice.Name} {c.Choice.Year} {c.Choice.Studio}")) == "Prey 2017 Arkane|Prey 2006 Human Head" && note is null, string.Join("|", choices.Select(c => $"{c.Choice.Name} {c.Choice.Year} {c.Choice.Studio}")));
await details.FindAsync("Portal", (items, _, n) => (choices, note) = (items, n));
Check("the same game from both places is one choice", choices is [{ Choice: { Ids: { Steam: "620", Igdb: "72" }, From: "Steam" }, File: not null }], choices.Count);
var pictures = new Artwork(data, new ArtworkSources(new HttpClient(web), () => null), () => null, () => true);
await pictures.UpdateAsync([witcher]);
var wrongCover = pictures.Get(witcher.Key, "cover")!.File;
Check("choosing", details.Choose(witcher.Key, 0) && details.IsFixed(witcher.Key) && details.Get(witcher) is null && !details.Choose(witcher.Key, 7));
await details.OpenAsync(witcher);
await pictures.UpdateAsync([details.As(witcher)]);
Check("details and artwork are the chosen game's", Info(witcher)?.Name == "Portal 2" && pictures.Get(witcher.Key, "cover") is { } newCover && newCover.File != wrongCover && !File.Exists(Path.Combine(pictures.Folder, wrongCover)));
backup = SetupBackup.Make(data, "/home/a", "PC", false, null);
var other = In("Details 2", "Grim");
SetupBackup.Stage(backup, SetupMade(other));
SetupBackup.ApplyPending(other, "/home/b");
Check("the correction goes to another PC, the details don't", backup["files"]!["gamedetails.json"] is not null
    && new GameDetails(other, Path.Combine(other, "Artwork"), sources, () => true, () => true) is var there && there.IsFixed(witcher.Key) && there.Get(witcher) is null && there.As(witcher).Id == "620");
details = Details();
Check("remembered after a restart", details.IsFixed(witcher.Key) && Info(witcher)?.Name == "Portal 2");
details.Skip(witcher.Key);
await details.UpdateAsync([witcher], force: true);
await pictures.UpdateAsync([details.As(witcher)]);
Check("no details", details.Skipped(witcher) && details.Get(witcher) is null && pictures.Get(witcher.Key, "cover") is null);
details.Skip(portal.Key);
Check("a Steam game without details keeps its artwork", details.Get(portal) is null && details.As(portal) == portal);
details.Unfix(witcher.Key);
details.Unfix(portal.Key);
await details.UpdateAsync([witcher, portal]);
await pictures.UpdateAsync([details.As(witcher)]);
Check("back to automatic", Info(witcher)?.Name == "The Witcher 3: Wild Hunt" && Info(portal)?.Name == "Portal 2" && pictures.Get(witcher.Key, "cover") is not null && !details.IsFixed(witcher.Key));

// A correction while the wrong game is on its way
web.Wait = new TaskCompletionSource();
var metro = Game("epic", "m", "Portal 2 Deluxe Edition");
var looking = details.OpenAsync(metro);
Check("busy", details.Busy(metro.Key));
details.Skip(metro.Key);
web.Wait.SetResult();
web.Wait = null;
await looking;
Check("the wrong details that arrive late aren't kept", details.Get(metro) is null && !details.Busy(metro.Key));

// Old details, and no connection
void Older(int days)
{
    foreach (var f in Directory.GetFiles(Path.Combine(data, "GameDetails")))
    {
        var e = System.Text.Json.JsonSerializer.Deserialize<GameDetails.Entry>(File.ReadAllText(f))!;
        e.At -= TimeSpan.FromDays(days);
        File.WriteAllText(f, System.Text.Json.JsonSerializer.Serialize(e));
    }
    details = Details();
}
Older(8);
before = Times("appdetails");
await details.UpdateAsync([portal]);
Check("a week later there's nothing to do", Times("appdetails") == before);
Older(31);
web.Down = true;
await details.UpdateAsync([portal]);
Check("no connection: the saved details stay, and it's told", Info(portal)?.Name == "Portal 2" && details.Problem(portal.Key) is not null && !details.Busy(portal.Key));
web.Down = false;
await details.UpdateAsync([portal]);
Check("after a month they're renewed", Times("appdetails") > before && details.Problem(portal.Key) is null && details.Get(portal)!.At > DateTimeOffset.Now.AddMinutes(-5));

// One part of Steam's store is broken
var half = Game("epic", "h", "Portal 2");
web.Broken = "appreviews";
await details.UpdateAsync([half]);
Check("without the reviews, the rest is there", Info(half) is { Name: "Portal 2", Minimum.Count: > 0 } && !Info(half)!.Scores.Any(s => s.Value == "98%"));
web.Broken = "appdetails";
var alone = Game("steam", "620", "Portal 2") with { Key = "alone" };
var next = Game("epic", "n", "Nobody Knows This");
await details.UpdateAsync([alone]);
Check("Steam's page is broken: IGDB alone", Info(alone)?.Sources.Select(s => s.Name).SequenceEqual(["IGDB"]) == true && details.Get(alone) is { Full: false, Steam: "620" });
signedIn = false;
var broken = Game("epic", "b", "The Witcher 3: Wild Hunt");
await details.UpdateAsync([broken, next]);
Check("without IGDB it says why, and the next game is still looked up", details.Problem(broken.Key)?.Contains("403") == true && details.Get(broken) is null && details.Get(next) is { Info: null });
web.Broken = null;
web.Mark = true;
await details.UpdateAsync([broken]);
Check("answers with a byte order mark are read", Info(broken)?.Name == "The Witcher 3: Wild Hunt" && details.Problem(broken.Key) is null);
web.Mark = false;
Check("no game breaks on odd answers", GameInfoReader.Steam("1", System.Text.Json.JsonDocument.Parse("""{"name":5,"pc_requirements":[],"screenshots":[1,{}],"release_date":"x","metacritic":{"score":"9"},"website":"javascript:alert(1)"}""").RootElement, default) is { Name: "", Links.Count: 1, Shots.Count: 0 }
    && GameInfoReader.Igdb(System.Text.Json.JsonDocument.Parse("""{"involved_companies":[3],"websites":[{"url":"file:///c:/x"}],"screenshots":[{"image_id":"../x"}]}""").RootElement) is { Links.Count: 0, Shots.Count: 0 });

static string SetupMade(string folder) { Directory.CreateDirectory(folder); return folder; }

Directory.Delete(root, true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

/// Answers like Steam and SteamGridDB do.
sealed class Web(byte[] jpg, byte[] png) : HttpMessageHandler
{
    public readonly List<string> Asked = [];
    public readonly HashSet<string> KeySentTo = [];
    public bool Down, Mark;
    public string? Broken;
    public TaskCompletionSource? Wait;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (Wait is { } wait) await wait.Task;
        var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
        lock (Asked) Asked.Add(url);
        if (Down) throw new HttpRequestException("down");
        if (Broken is { } part && url.Contains(part)) return new(System.Net.HttpStatusCode.Forbidden);
        var key = request.Headers.Authorization?.Parameter;
        if (key is not null) lock (KeySentTo) KeySentTo.Add(request.RequestUri.Host);

        HttpResponseMessage Json(string json) => new(System.Net.HttpStatusCode.OK) { Content = new StringContent((Mark ? "\uFEFF" : "") + json) };
        HttpResponseMessage Picture(byte[] data) => new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        HttpResponseMessage None() => new(System.Net.HttpStatusCode.NotFound) { Content = new StringContent("<html>") };
        string Item(int id, string name, int type) => $$"""{"success":1,"appid":{{id}},"name":"{{name}}","type":{{type}},"assets":{"asset_url_format":"steam/apps/{{id}}/${FILENAME}?t=1","library_capsule":"c.jpg","library_capsule_2x":"c2.jpg","header":"h.jpg","library_hero":"b.jpg"} }""";

        HttpResponseMessage answer;
        if (url.Contains("appdetails"))
        {
            var id = url.Split("appids=")[1].Split('&')[0];
            answer = Json($$"""{"{{id}}":""" + (id switch
            {
                "620" => """
                    {"success":true,"data":{"type":"game","name":"Portal 2","short_description":"Puzzles","about_the_game":"<h1>Think &amp; &lt;play&gt;</h1><ul class=\"bb_ul\"><li>With <b>portals</b><br></li><li>With friends</li></ul><script>x</script><p>The end<img src=x></p>",
                    "developers":["Valve"],"publishers":["Valve"],"genres":[{"id":"1","description":"Action"},{"id":"2","description":"Adventure"}],"release_date":{"coming_soon":false,"date":"18 Apr, 2011"},
                    "pc_requirements":{"minimum":"<strong>Minimum:</strong><br><ul class=\"bb_ul\"><li><strong>OS *:</strong> Windows 7<br></li><li><strong>Memory:</strong> 2 GB: at least</li><li>A mouse</li></ul>"},
                    "metacritic":{"score":95,"url":"https://www.metacritic.com/x"},"website":"javascript:alert(1)",
                    "screenshots":[{"path_thumbnail":"https://evil.example/s.jpg","path_full":"https://evil.example/l.jpg"},{"path_thumbnail":"https://shared.akamai.steamstatic.com/s.600x338.jpg?t=1","path_full":"https://shared.akamai.steamstatic.com/l.1920x1080.jpg?t=1"}]}}
                    """,
                "292030" => """{"success":true,"data":{"type":"game","name":"The Witcher 3: Wild Hunt"}}""",
                _ => """{"success":false}""",
            }) + "}");
        }
        else if (url.Contains("appreviews"))
            answer = Json(url.Contains("/620?") ? """{"query_summary":{"review_score_desc":"Overwhelmingly Positive","total_positive":392000,"total_reviews":400000}}""" : """{"query_summary":{"total_reviews":0}}""");
        else if (url.Contains("GetItems"))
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
        return answer;
    }
}

/// Answers like the account service (Account/cloud/src/games.js).
sealed class Service
{
    public readonly List<string> Asked = [];
    public GameServiceException? Trouble;

    public Task<System.Text.Json.Nodes.JsonObject> Ask(string ask, CancellationToken ct)
    {
        ask = Uri.UnescapeDataString(ask);
        Asked.Add(ask);
        if (Trouble is not null) throw Trouble;
        const string portal = """{"id":72,"name":"Portal 2","url":"https://www.igdb.com/games/portal-2","rating":91.4,"rating_count":3000,"first_release_date":1303084800,"cover":{"image_id":"co1"},"external_games":[{"uid":"620","external_game_source":1}],"websites":[{"type":1,"url":"javascript:alert(1)"},{"type":3,"url":"https://en.wikipedia.org/wiki/Portal_2"}]}""";
        string Prey(int id, long day, string studio) => $$"""{"id":{{id}},"name":"Prey","first_release_date":{{day}},"involved_companies":[{"developer":true,"company":{"name":"{{studio}}"} }]}""";
        var games = ask switch
        {
            "igdb?steam=620" or "igdb?id=72" or "igdb?name=Portal" => portal,
            "igdb?name=Prey" => Prey(1, 1493942400, "Arkane") + "," + Prey(2, 1152576000, "Human Head"),
            "ggdeals?steam=620" => """{"title":"Portal 2","url":"https://gg.deals/game/portal-2/","prices":{"currentRetail":"9.99","currentKeyshops":null,"historicalRetail":"0.99","historicalKeyshops":"x","currency":"USD"}}""",
            "ggdeals?steam=292030" => """{"title":"The Witcher 3: Wild Hunt","url":"https://evil.example/","prices":{"currentRetail":"9.99","currency":"USD"}}""",
            "ggdeals?slug=fan-game" => """{"title":"Fan Game 2","url":"https://gg.deals/game/fan-game-2/","prices":{"currentRetail":"9.99","currency":"USD"}}""",
            "gamebrain?name=Fan Game" => """{"id":5,"name":"Fan Game"}""",
            "gamebrain?id=5" => """{"id":5,"name":"Fan Game","release_date":"2020-02-01","rating":{"mean":0.8,"count":3},"link":"https://gamebrain.co/game/fan"}""",
            _ => "",
        };
        return Task.FromResult((System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse($$"""{"games":[{{games}}]}""")!);
    }
}
