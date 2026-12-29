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

Directory.Delete(root, true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
