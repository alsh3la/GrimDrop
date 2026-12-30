using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Drop;

/// A game a launcher has installed. Id is the launcher's own (Steam app id, Epic app name…), so artwork can be matched by it.
public sealed record InstalledGame(string Source, string Id, string Name, string Folder, string? Exe = null, DateTimeOffset? Played = null);

/// One game as the library shows it: installed by a launcher, known to Game Boost, or both.
/// Fix is set once someone said which game it really is (GameDetails.As): then Source, Id and Name are that game's, while Key stays.
public sealed record LibraryGame(string Key, string Source, string Id, string Name, string Folder, string? Exe,
                                 string? BoostPath, DateTimeOffset? Played, bool Hidden, string? Fix = null);

/// What Play opens: a program or a launcher's link. Label says it on the page.
public sealed record GameStart(string Target, string Label);

/// Finds installed games from the files the launchers keep. Only those files are read, never a game's process.
/// Everything here takes its folders as arguments, so tests/games runs it on made-up PCs.
public static class InstalledGames
{
    public const string Steam = "steam", Epic = "epic", Gog = "gog", Xbox = "xbox", Ea = "ea", Ubisoft = "ubisoft", BattleNet = "battlenet", Riot = "riot",
                        Added = "added";

    // MARK: Steam

    /// Steam lists as games some things that aren't: runtimes, and well-known tools.
    private static readonly HashSet<string> SteamTools =
    [
        "228980",                                                  // Steamworks Common Redistributables
        "1070560", "1391110", "1628350",                           // Steam Linux Runtime
        "250820",                                                  // SteamVR
        "431960", "993090", "388080", "629520",                    // Wallpaper Engine, Lossless Scaling, Borderless Gaming, Soundpad
        "223850", "365670", "431730", "1905180",                   // 3DMark, Blender, Aseprite, OBS Studio
    ];

    public static List<InstalledGame> FromSteam(string steam)
    {
        var games = new List<InstalledGame>();
        foreach (var library in SteamLibraries(steam))
        {
            var apps = Path.Combine(library, "steamapps");
            foreach (var file in Files(apps, "appmanifest_*.acf"))
            {
                if (Try(() => Vdf.Parse(File.ReadAllText(file))) is not { } root || root.Section("AppState") is not { } app) continue;
                var (id, name, dir) = (app.Text("appid"), app.Text("name"), app.Text("installdir"));
                if (id is null || dir is null || string.IsNullOrWhiteSpace(name)) continue;
                if (SteamTools.Contains(id) || name.StartsWith("Proton ", StringComparison.Ordinal) || name.StartsWith("Steam Linux Runtime", StringComparison.Ordinal)) continue;
                // Bit 4 = fully installed. A game being updated keeps it; one still downloading for the first time doesn't have it.
                if (int.TryParse(app.Text("StateFlags"), out var flags) && (flags & 4) == 0) continue;
                var folder = Path.Combine(apps, "common", dir);
                if (!Directory.Exists(folder)) continue;
                DateTimeOffset? played = long.TryParse(app.Text("LastPlayed"), out var at) && at is > 0 and < 32503680000 ? DateTimeOffset.FromUnixTimeSeconds(at) : null;
                games.Add(new(Steam, id, Clean(name), folder, Played: played));
            }
        }
        return games;
    }

    private static List<string> SteamLibraries(string steam)
    {
        var found = new List<string> { steam };
        var file = new[] { "steamapps", "config" }.Select(d => Path.Combine(steam, d, "libraryfolders.vdf")).FirstOrDefault(File.Exists);
        if (file is not null && Try(() => Vdf.Parse(File.ReadAllText(file)))?.Section("libraryfolders") is { } list)
            foreach (var (key, value) in list)
                if (int.TryParse(key, out _) && (value as string ?? (value as Vdf)?.Text("path")) is { Length: > 0 } path)
                    found.Add(path);
        return found.DistinctBy(Normal).ToList();
    }

    // MARK: Epic

    public static List<InstalledGame> FromEpic(string manifests)
    {
        var games = new List<InstalledGame>();
        foreach (var file in Files(manifests, "*.item"))
        {
            if (Try(() => JsonDocument.Parse(File.ReadAllText(file))) is not { } json) continue;
            using (json)
            {
                var item = json.RootElement;
                if (item.ValueKind != JsonValueKind.Object) continue;
                string? Text(string key) => item.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
                var (id, name, folder) = (Text("AppName"), Text("DisplayName"), Text("InstallLocation"));
                if (id is null || name is null || folder is null) continue;
                if (item.TryGetProperty("bIsIncompleteInstall", out var partial) && partial.ValueKind == JsonValueKind.True) continue;
                if (Text("MainGameAppName") is { } main && main != id) continue;                       // an add-on of another game
                // Unreal Engine and its plugins are in the same folder; games say so.
                if (item.TryGetProperty("AppCategories", out var kinds) && kinds.ValueKind == JsonValueKind.Array && kinds.GetArrayLength() > 0
                    && !kinds.EnumerateArray().Any(k => k.ValueKind == JsonValueKind.String && k.GetString() == "games")) continue;
                if (!Directory.Exists(folder)) continue;
                games.Add(new(Epic, id, Clean(name), folder, Program(folder, Text("LaunchExecutable"))));
            }
        }
        return games;
    }

    // MARK: GOG

    /// One key under HKLM\SOFTWARE\WOW6432Node\GOG.com\Games, as text.
    public sealed record GogEntry(string Id, string? Name, string? Folder, string? Exe, string? DependsOn);

    public static List<InstalledGame> FromGog(IEnumerable<GogEntry> entries) =>
        entries.Where(e => !string.IsNullOrWhiteSpace(e.Name) && string.IsNullOrEmpty(e.DependsOn) && Directory.Exists(e.Folder))
               .Select(e => new InstalledGame(Gog, e.Id, Clean(e.Name!), e.Folder!, Program(e.Folder!, e.Exe)))
               .ToList();

    // MARK: Xbox

    /// `drives` are roots such as D:\ . A drive with games has a .GamingRoot file that names their folder (XboxGames unless changed).
    public static List<InstalledGame> FromXbox(IEnumerable<string> drives)
    {
        var games = new List<InstalledGame>();
        foreach (var root in drives.SelectMany(XboxFolders).DistinctBy(Normal))
            foreach (var folder in Folders(root))
            {
                var content = Path.Combine(folder, "Content");
                var config = Path.Combine(content, "MicrosoftGame.config");
                if (!File.Exists(config) || Try(() => ReadXml(config)) is not { } xml) continue;
                string? Attribute(string element, string name) =>
                    xml.Descendants().FirstOrDefault(e => e.Name.LocalName == element)?.Attribute(name)?.Value is { Length: > 0 } v ? v : null;
                var shown = Attribute("ShellVisuals", "DefaultDisplayName");
                // Some games point to a name inside their own files; their folder has the plain one.
                if (string.IsNullOrWhiteSpace(shown) || shown.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase)) shown = Path.GetFileName(folder);
                games.Add(new(Xbox, Attribute("Identity", "Name") ?? Path.GetFileName(folder), Clean(shown), folder, Program(content, Attribute("Executable", "Name"))));
            }
        return games;
    }

    private static IEnumerable<string> XboxFolders(string drive)
    {
        yield return Path.Combine(drive, "XboxGames");
        if (Try(() => ReadGamingRoot(Path.Combine(drive, ".GamingRoot"))) is not { } named) yield break;
        foreach (var name in named) yield return Path.Combine(drive, name.Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar));
    }

    /// "RGBX", how many (4 bytes), then that many UTF-16 folder names, each ending with a zero.
    private static List<string>? ReadGamingRoot(string file)
    {
        if (!File.Exists(file) || new FileInfo(file).Length > 64 * 1024) return null;
        var bytes = File.ReadAllBytes(file);
        if (bytes.Length < 8 || Encoding.ASCII.GetString(bytes, 0, 4) != "RGBX") return null;
        return Encoding.Unicode.GetString(bytes, 8, (bytes.Length - 8) / 2 * 2).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                       .Where(n => !n.Contains("..") && !n.Contains(':')).ToList();
    }

    // MARK: EA, Ubisoft, Battle.net and Riot

    /// One program from Windows' list of installed apps (the Uninstall keys in the registry), as text.
    public sealed record AppEntry(string Key, string? Name, string? Folder, string? Uninstall, string? Icon = null);

    /// EA's installer leaves __Installer\installerdata.xml in every game, with its id and name.
    public static List<InstalledGame> FromEa(IEnumerable<AppEntry> apps)
    {
        var games = new List<InstalledGame>();
        foreach (var app in apps)
        {
            if (app.Key.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase) || !HasFolder(app.Folder)) continue;
            var data = Path.Combine(app.Folder!, "__Installer", "installerdata.xml");
            var known = File.Exists(data);
            if (!known && app.Uninstall?.Contains("EAInstaller", StringComparison.OrdinalIgnoreCase) != true) continue;
            var xml = known ? Try(() => ReadXml(data)) : null;
            string? Value(string element) => xml?.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals(element, StringComparison.OrdinalIgnoreCase))?.Value.Trim() is { Length: > 0 } v ? v : null;
            var name = string.IsNullOrWhiteSpace(app.Name) ? Value("gameTitle") : app.Name;
            if (name is not null) games.Add(new(Ea, Value("contentID") ?? app.Key, Clean(name), app.Folder!, IconProgram(app)));
        }
        return games;
    }

    /// `installs` is id and folder, from HKLM\SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs. The names are in Windows' list.
    public static List<InstalledGame> FromUbisoft(IEnumerable<(string Id, string? Folder)> installs, IReadOnlyCollection<AppEntry> apps)
    {
        var games = new List<InstalledGame>();
        foreach (var (id, folder) in installs)
        {
            if (!HasFolder(folder)) continue;
            var app = apps.FirstOrDefault(a => a.Key.Equals("Uplay Install " + id, StringComparison.OrdinalIgnoreCase));
            var name = string.IsNullOrWhiteSpace(app?.Name) ? Path.GetFileName(folder!.TrimEnd('/', '\\')) : app.Name;
            if (name.Length > 0) games.Add(new(Ubisoft, id, Clean(name), folder!, app is null ? null : IconProgram(app with { Folder = folder })));
        }
        return games;
    }

    /// Blizzard's uninstaller is called with the game's id: … Blizzard Uninstaller.exe" --lang=enUS --uid=wow --displayname="…"
    public static List<InstalledGame> FromBattleNet(IEnumerable<AppEntry> apps) =>
        apps.Where(a => a.Uninstall?.Contains("Blizzard Uninstaller.exe", StringComparison.OrdinalIgnoreCase) == true && HasFolder(a.Folder) && !string.IsNullOrWhiteSpace(a.Name))
            .Select(a => (App: a, Id: Option(a.Uninstall!, "--uid=")))
            .Where(a => a.Id is not (null or "battle.net" or "agent"))
            .Select(a => new InstalledGame(BattleNet, a.Id!, Clean(a.App.Name!), a.App.Folder!, IconProgram(a.App)))
            .ToList();

    /// Riot's keys are named "Riot Game valorant.live". Its client and Vanguard aren't games.
    public static List<InstalledGame> FromRiot(IEnumerable<AppEntry> apps)
    {
        const string prefix = "Riot Game ";
        return apps.Where(a => a.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && HasFolder(a.Folder) && !string.IsNullOrWhiteSpace(a.Name)
                               && !a.Key.Contains("client", StringComparison.OrdinalIgnoreCase))
                   .Select(a => new InstalledGame(Riot, a.Key[prefix.Length..].ToLowerInvariant(), Clean(a.Name!), a.Folder!, IconProgram(a)))
                   .ToList();
    }

    private static bool HasFolder(string? folder) => !string.IsNullOrWhiteSpace(folder) && Path.IsPathRooted(folder) && Directory.Exists(folder);

    private static string? Option(string command, string name)
    {
        var at = command.IndexOf(name, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : command[(at + name.Length)..].TrimStart('"').Split(' ', '"')[0].ToLowerInvariant() is { Length: > 0 } value ? value : null;
    }

    /// The entry's icon is often the game's own program: "D:\Game\game.exe",0
    private static string? IconProgram(AppEntry app) => Program(app.Folder!, app.Icon?.Split(',')[0].Trim().Trim('"'));

    private static XDocument ReadXml(string file)
    {
        using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader);
    }

    // MARK: One list

    /// Installed games and the games Game Boost knows, each once. `boost` is (path of the .exe, name); `played` is by Key.
    public static List<LibraryGame> Combine(IEnumerable<InstalledGame> installed, IEnumerable<(string Path, string Name)> boost,
                                            IReadOnlySet<string> hidden, IReadOnlyDictionary<string, DateTimeOffset> played, Func<string, bool> exists)
    {
        var games = new List<LibraryGame>();
        void Add(string key, string source, string id, string name, string folder, string? exe, string? boostPath, DateTimeOffset? last)
        {
            if (played.TryGetValue(key, out var seen) && (last is null || seen > last)) last = seen;
            games.Add(new(key, source, id, name, folder, exe, boostPath, last, hidden.Contains(key)));
        }

        // Two launchers can list the same folder: the first one keeps it.
        var list = installed.DistinctBy(g => Normal(g.Folder)).DistinctBy(g => g.Source + ":" + g.Id).ToList();
        var inside = new Dictionary<InstalledGame, string>();
        var others = new List<(string Path, string Name)>();
        foreach (var game in boost)
        {
            var path = Normal(game.Path);
            var home = list.Where(g => path.StartsWith(Normal(g.Folder) + "/", StringComparison.Ordinal)).MaxBy(g => Normal(g.Folder).Length);
            if (home is null) others.Add(game);
            else inside.TryAdd(home, game.Path);
        }
        foreach (var g in list) Add(g.Source + ":" + g.Id, g.Source, g.Id, g.Name, g.Folder, g.Exe ?? inside.GetValueOrDefault(g), inside.GetValueOrDefault(g), g.Played);
        foreach (var (path, name) in others.DistinctBy(o => Normal(o.Path)))
            if (exists(path)) Add(KeyOf(path), Added, path, Clean(name), path[..Math.Max(0, path.LastIndexOfAny(['\\', '/']))], path, path, null);
        return games;
    }

    /// The library's game that this .exe belongs to.
    public static LibraryGame? Owner(IEnumerable<LibraryGame> games, string exe)
    {
        var path = Normal(exe);
        return games.Where(g => g.Source == Added ? Normal(g.Id) == path : path.StartsWith(Normal(g.Folder) + "/", StringComparison.Ordinal))
                    .MaxBy(g => g.Source == Added ? int.MaxValue : g.Folder.Length);
    }

    /// The .exe picked by hand; otherwise the launcher, so updates and saves in the cloud keep working; otherwise the game's program.
    /// null: nothing is known, so one has to be picked.
    public static GameStart? Start(LibraryGame game, string? picked, Func<string, bool> exists)
    {
        if (picked is not null && IsProgram(picked) && exists(picked)) return new(picked, FileName(picked));
        if (game.Source == Steam && game.Id.Length > 0 && game.Id.All(char.IsAsciiDigit)) return new("steam://rungameid/" + game.Id, "Steam");
        if (game.Source == Epic) return new($"com.epicgames.launcher://apps/{Uri.EscapeDataString(game.Id)}?action=launch&silent=true", "Epic");
        if (game.Source == Ubisoft && game.Id.Length > 0 && game.Id.All(char.IsAsciiDigit)) return new($"uplay://launch/{game.Id}/0", "Ubisoft Connect");
        // Xbox games come with a small program that starts them the way Windows wants.
        if (game.Source == Xbox && Path.Combine(game.Folder, "Content", "gamelaunchhelper.exe") is var helper && exists(helper)) return new(helper, "Xbox");
        return game.Exe is { } exe && IsProgram(exe) && exists(exe) ? new(exe, FileName(exe)) : null;
    }

    /// The programs of each launcher. They stay open for its games.
    private static readonly Dictionary<string, string[]> Launchers = new()
    {
        [Steam] = ["steam", "steamwebhelper"],
        [Epic] = ["epicgameslauncher", "epicwebhelper"],
        [Gog] = ["galaxyclient", "galaxyclient helper"],
        [Xbox] = ["xboxapp", "xboxpcapp"],
        [Ea] = ["eadesktop", "ealauncher", "eabackgroundservice"],
        [Ubisoft] = ["upc", "ubisoftconnect", "uplaywebcore"],
        [BattleNet] = ["battle.net", "agent"],
        [Riot] = ["riotclientservices", "riotclientux", "riotclientuxrender", "riotclientcrashhandler"],
    };

    /// A game added by hand could need any launcher, so all of them stay.
    public static bool IsLauncherOf(string source, string program)
    {
        var name = FileName(program).ToLowerInvariant();
        if (name.EndsWith(".exe")) name = name[..^4];
        return Launchers.Any(l => (l.Key == source || !Launchers.ContainsKey(source)) && l.Value.Contains(name));
    }

    public static bool IsPartOf(LibraryGame game, string program) => IsPartOf(game.Folder, game.Exe, program);

    /// A program in the game's folder, or the game's own .exe.
    public static bool IsPartOf(string folder, string? exe, string program) =>
        Normal(program) == Normal(exe ?? "") || (Normal(folder).Length > 3 && Normal(program).StartsWith(Normal(folder) + "/", StringComparison.Ordinal));

    public static bool IsProgram(string path) =>
        path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && (path.StartsWith(@"\\") || path.StartsWith('/') || (path.Length > 3 && path[1] == ':'));

    private static string FileName(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    public static string KeyOf(string exe) => Added + ":" + exe.ToLowerInvariant();

    // MARK: Helpers

    /// Trademark signs out, spaces tidied.
    private static string Clean(string name) =>
        string.Join(' ', name.Replace("™", "").Replace("®", "").Replace("©", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Normal(string path) => path.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();

    /// A program inside the game's folder, if it's really there.
    private static string? Program(string folder, string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        var path = Try(() => Path.GetFullPath(Path.Combine(folder, exe.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar))));
        return path is not null && Normal(path).StartsWith(Normal(folder) + "/", StringComparison.Ordinal) && File.Exists(path) ? path : null;
    }

    private static string[] Files(string folder, string pattern) => Try(() => Directory.Exists(folder) ? Directory.GetFiles(folder, pattern) : null) ?? [];
    private static string[] Folders(string folder) => Try(() => Directory.Exists(folder) ? Directory.GetDirectories(folder) : null) ?? [];

    /// A launcher's broken or locked file leaves out that game, not the whole library.
    private static T? Try<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception ex) { Log.Quiet(ex); return null; }
    }
}

/// Valve's text format: "key" "value" and "key" { … }. Keys aren't case sensitive.
public sealed class Vdf : Dictionary<string, object>
{
    private const int MaxDepth = 64;

    private Vdf() : base(StringComparer.OrdinalIgnoreCase) { }

    public string? Text(string key) => TryGetValue(key, out var v) ? v as string : null;
    public Vdf? Section(string key) => TryGetValue(key, out var v) ? v as Vdf : null;

    public static Vdf Parse(string text)
    {
        var at = 0;
        return Read(text, ref at, 0);
    }

    private static Vdf Read(string text, ref int at, int depth)
    {
        if (depth > MaxDepth) throw new FormatException("Too many levels");
        var section = new Vdf();
        while (Token(text, ref at) is { } key)
        {
            if (key.Brace) { if (key.Text == "}") return section; throw new FormatException("A name was expected"); }
            if (Token(text, ref at) is not { } value) throw new FormatException("The file ends early");
            if (!value.Brace) section[key.Text] = value.Text;
            else if (value.Text == "{") section[key.Text] = Read(text, ref at, depth + 1);
            else throw new FormatException("A value was expected");
        }
        return depth == 0 ? section : throw new FormatException("The file ends early");
    }

    private static (string Text, bool Brace)? Token(string text, ref int at)
    {
        while (at < text.Length)
        {
            if (char.IsWhiteSpace(text[at]) || text[at] == '\uFEFF') at++;
            else if (text[at] == '/' && at + 1 < text.Length && text[at + 1] == '/') { while (at < text.Length && text[at] != '\n') at++; }
            else break;
        }
        if (at >= text.Length) return null;
        if (text[at] is '{' or '}') return (text[at++].ToString(), true);
        var result = new StringBuilder();
        if (text[at] != '"')
        {
            while (at < text.Length && !char.IsWhiteSpace(text[at]) && text[at] is not ('{' or '}' or '"')) result.Append(text[at++]);
            return (result.ToString(), false);
        }
        for (at++; at < text.Length; at++)
        {
            if (text[at] == '"') { at++; return (result.ToString(), false); }
            if (text[at] == '\\' && at + 1 < text.Length)
            {
                at++;
                result.Append(text[at] switch { 'n' => '\n', 't' => '\t', var c => c });
            }
            else result.Append(text[at]);
        }
        throw new FormatException("A quote isn't closed");
    }
}
