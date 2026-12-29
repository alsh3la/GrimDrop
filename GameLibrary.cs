using System.Text.Json;
using Microsoft.Win32;

namespace Drop;

/// The Games page: what the launchers have installed (InstalledGames.cs) together with Game Boost's own list.
/// Looks only when the page asks, and never while a game runs.
public sealed class GameLibrary
{
    private sealed class Saved
    {
        /// Keys of the games hidden from the library.
        public HashSet<string> Hidden { get; set; } = [];
        /// When Game Boost last saw each game running, by key.
        public Dictionary<string, DateTimeOffset> Played { get; set; } = [];
    }

    private readonly GameBoost _boost;
    private readonly string _file = AppPaths.File("games.json");
    private readonly Saved _saved;
    private readonly Dictionary<string, string?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private List<InstalledGame> _installed = [];
    private string _seen = "";
    private string? _playing;
    private bool _loadingIcons;

    public GameLibrary(GameBoost boost)
    {
        _boost = boost;
        try { _saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_file)) ?? new(); }
        catch { _saved = new(); }
        _saved.Hidden ??= [];
        _saved.Played ??= [];
        _boost.Changed += OnBoostChanged;
        OnBoostChanged();
    }

    /// Raised on the UI thread.
    public event Action? Changed;

    public IReadOnlyList<LibraryGame> Games { get; private set; } = [];
    public bool Busy { get; private set; }
    public DateTime? ScannedAt { get; private set; }
    /// Asked to look while a game runs: it happens when the game closes.
    public bool Waiting { get; private set; }

    public string? Icon(LibraryGame game) => game.Exe is { } exe ? _icons.GetValueOrDefault(exe) : null;
    public bool IsPlaying(LibraryGame game) =>
        _boost.ActiveGamePath is { } path && InstalledGames.Owner(Games, path)?.Key == game.Key;

    public async Task ScanAsync()
    {
        if (Busy) return;
        if (_boost.ActiveGame is not null) { Waiting = true; Changed?.Invoke(); return; }
        Waiting = false;
        Busy = true;
        Changed?.Invoke();
        try
        {
            _installed = await Task.Run(Find);
            ScannedAt = DateTime.Now;
        }
        catch (Exception ex) { Log.Warn("games", $"Couldn't look for installed games: {ex.Message}"); }
        finally { Busy = false; }
        Combine();
        await LoadIconsAsync();
    }

    public void Hide(string key, bool hidden)
    {
        if (Games.All(g => g.Key != key)) return;
        if (hidden ? _saved.Hidden.Add(key) : _saved.Hidden.Remove(key)) Save();
        Combine();
    }

    public void OpenFolder(string key)
    {
        if (Games.FirstOrDefault(g => g.Key == key) is { } game) MainWindow.ShowInFolder(game.Exe ?? game.Folder + "\\");
    }

    // MARK: Launchers

    private static List<InstalledGame> Find()
    {
        var games = new List<InstalledGame>();
        if (SteamFolder() is { } steam) games.AddRange(InstalledGames.FromSteam(steam));
        games.AddRange(InstalledGames.FromEpic(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests")));
        games.AddRange(InstalledGames.FromGog(GogEntries()));
        games.AddRange(InstalledGames.FromXbox(DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName)));
        Log.Info("games", "Installed: " + string.Join(", ", games.GroupBy(g => g.Source).Select(g => $"{g.Key} {g.Count()}")));
        return games;
    }

    private static string? SteamFolder()
    {
        try
        {
            using var user = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (user?.GetValue("SteamPath") is string path && Directory.Exists(path)) return Path.GetFullPath(path);
            using var machine = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            if (machine?.GetValue("InstallPath") is string all && Directory.Exists(all)) return all;
        }
        catch (Exception ex) { Log.Quiet(ex); }
        return null;
    }

    private static List<InstalledGames.GogEntry> GogEntries()
    {
        var entries = new List<InstalledGames.GogEntry>();
        try
        {
            using var games = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
            foreach (var id in games?.GetSubKeyNames() ?? [])
            {
                using var game = games!.OpenSubKey(id);
                string? Text(string name) => game?.GetValue(name) as string;
                entries.Add(new(id, Text("gameName"), Text("path"), Text("exe"), Text("dependsOn")));
            }
        }
        catch (Exception ex) { Log.Quiet(ex); }
        return entries;
    }

    // MARK: Together with Game Boost

    /// Game Boost changes often (scans, memory…): only its games and the one running matter here.
    private void OnBoostChanged()
    {
        var playing = _boost.ActiveGamePath;
        var seen = string.Join('\n', _boost.Games.Select(g => g.Path + "\t" + g.Name)) + "\n\n" + playing;
        if (seen == _seen) return;
        _seen = seen;
        Combine();
        if (playing != _playing)
        {
            // Noted when it starts and again when it ends.
            if ((playing ?? _playing) is { } path && InstalledGames.Owner(Games, path) is { } game)
            {
                _saved.Played[game.Key] = DateTimeOffset.Now;
                Save();
                Combine();
            }
            _playing = playing;
        }
        if (playing is null && Waiting) _ = ScanAsync();
        else _ = LoadIconsAsync();
    }

    private void Combine()
    {
        Games = InstalledGames.Combine(_installed, _boost.Games.Select(g => (g.Path, g.Name)), _saved.Hidden, _saved.Played, File.Exists);
        Changed?.Invoke();
    }

    /// The program's icon for the tile. Files of games with kernel anti-cheat are left alone, and nothing is read while a game runs.
    private async Task LoadIconsAsync()
    {
        if (_loadingIcons) return;
        _loadingIcons = true;
        try
        {
            var loaded = false;
            while (_boost.ActiveGame is null && Games.FirstOrDefault(g => g.Exe is { } exe && !_icons.ContainsKey(exe)) is { Exe: { } next })
            {
                _icons[next] = null;
                if (GameGuard.IsProtectedFolder(next)) continue;
                _icons[next] = await Thumbnails.ForFileAsync(next, 64);
                loaded |= _icons[next] is not null;
            }
            if (loaded) Changed?.Invoke();
        }
        finally { _loadingIcons = false; }
    }

    private void Save()
    {
        try { File.WriteAllText(_file, JsonSerializer.Serialize(_saved)); }
        catch (Exception ex) { Log.Quiet(ex); }
    }
}
