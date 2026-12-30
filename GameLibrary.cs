using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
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
        /// The .exe picked for Play, by key.
        public Dictionary<string, string> Programs { get; set; } = [];
    }

    private readonly GameBoost _boost;
    private readonly string _file = AppPaths.File("games.json");
    private readonly Saved _saved;
    private readonly Dictionary<string, string?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private List<InstalledGame> _installed = [];
    private string _seen = "";
    private string? _playing;
    private bool _loadingIcons;
    private readonly string _keyFile = AppPaths.File("steamgriddb.bin");
    private readonly ArtworkSources _sources;
    private string? _key;

    public GameLibrary(GameBoost boost)
    {
        _boost = boost;
        _key = ReadKey();
        _sources = new(ArtworkSources.NewClient(), () => _key);
        Art = new(AppPaths.Data, _sources, SteamFolder, () => _boost.ActiveGame is null);
        Art.Changed += Combine;
        DetailSources = new(_sources);
        Details = new(AppPaths.Data, Art.Folder, DetailSources, () => _boost.ActiveGame is null, () => Art.Online);
        Wishlist = new(AppPaths.Data, Details, DetailSources, () => _boost.ActiveGame is null, () => Art.Online);
        try { _saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_file)) ?? new(); }
        catch { _saved = new(); }
        _saved.Hidden ??= [];
        _saved.Played ??= [];
        _saved.Programs ??= [];
        _boost.Changed += OnBoostChanged;
        OnBoostChanged();
    }

    /// Raised on the UI thread.
    public event Action? Changed;

    /// Covers, banners, backgrounds and logos.
    public Artwork Art { get; }

    /// Descriptions, dates, scores, screenshots…
    public GameDetails Details { get; }
    public GameInfoSources DetailSources { get; }

    /// Games to buy one day.
    public GameWishlist Wishlist { get; }

    public IReadOnlyList<LibraryGame> Games { get; private set; } = [];
    public bool Busy { get; private set; }
    public DateTime? ScannedAt { get; private set; }
    /// Asked to look while a game runs: it happens when the game closes.
    public bool Waiting { get; private set; }

    public string? Icon(LibraryGame game) => game.Exe is { } exe ? _icons.GetValueOrDefault(exe) : null;
    public bool IsPlaying(LibraryGame game) =>
        _boost.ActiveGamePath is { } path && InstalledGames.Owner(Games, path)?.Key == game.Key;

    /// `again`: also look again for artwork that wasn't found lately.
    public async Task ScanAsync(bool again = false)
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
        await UpdateArtAsync(again);
    }

    /// Only once the Games page was opened, and never while a game runs.
    private Task UpdateArtAsync(bool force = false) =>
        ScannedAt is null || _boost.ActiveGame is not null ? Task.CompletedTask
            : Task.WhenAll(Art.UpdateAsync([.. Games.Select(Details.As)], force), Details.UpdateAsync(Games, force));

    /// Someone said which game it is, or took that back: its details and its artwork are looked for again.
    public async Task CorrectedAsync(LibraryGame game)
    {
        await Details.OpenAsync(game);
        await UpdateArtAsync();
    }


    public async Task SetArtOnlineAsync(bool on)
    {
        Art.SetOnline(on);
        if (on) await UpdateArtAsync(true);
    }

    // MARK: SteamGridDB key

    /// Each person's own. Encrypted for this Windows account, and never in a backup.
    public bool HasKey => _key is not null;

    private string? ReadKey()
    {
        try { return File.Exists(_keyFile) ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(_keyFile), null, DataProtectionScope.CurrentUser)) : null; }
        catch (Exception ex) { Log.Quiet(ex); return null; }
    }

    /// Tries the key before keeping it. Empty: forget it. Returns what went wrong, or null.
    public async Task<string?> SetKeyAsync(string key)
    {
        key = key.Trim();
        var before = _key;
        try
        {
            if (key == "")
            {
                File.Delete(_keyFile);
                _key = null;
                Changed?.Invoke();
                return null;
            }
            if (key.Length > 200 || !key.All(char.IsAsciiLetterOrDigit)) return "That isn't a SteamGridDB key. Copy it again from the API tab of your SteamGridDB preferences.";
            _key = key;
            await _sources.CheckKeyAsync();
            File.WriteAllBytes(_keyFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
        }
        catch (ArtKeyException ex) { _key = before; return ex.Message; }
        catch (Exception ex)
        {
            _key = before;
            Log.Warn("games", $"SteamGridDB key not saved: {ex.Message}");
            return "The key couldn't be checked or saved. Check the connection and try again.";
        }
        Changed?.Invoke();
        _ = UpdateArtAsync(true);
        return null;
    }

    public void Hide(string key, bool hidden)
    {
        if (Games.All(g => g.Key != key)) return;
        if (hidden ? _saved.Hidden.Add(key) : _saved.Hidden.Remove(key)) Save();
        Combine();
    }

    // MARK: Play

    public bool HasProgram(string key) => _saved.Programs.ContainsKey(key);
    public GameStart? Start(LibraryGame game) => InstalledGames.Start(game, _saved.Programs.GetValueOrDefault(game.Key), File.Exists);

    /// The .exe that Play starts from now on. null: back to what Grim would start.
    public void SetProgram(string key, string? exe)
    {
        if (Games.All(g => g.Key != key)) return;
        if (exe is null) _saved.Programs.Remove(key);
        else if (InstalledGames.IsProgram(exe)) _saved.Programs[key] = exe;
        else return;
        Save();
        Changed?.Invoke();
    }

    /// Starts the game. Returns what went wrong, or null.
    public string? Play(LibraryGame game)
    {
        if (Start(game) is not { } start) return $"Pick the .exe that starts {game.Name}.";
        try
        {
            var info = new ProcessStartInfo(start.Target) { UseShellExecute = true };
            if (InstalledGames.IsProgram(start.Target)) info.WorkingDirectory = Path.GetDirectoryName(start.Target)!;       // many games look for their files there
            Process.Start(info)?.Dispose();
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return null; }                  // "No" to Windows' permission question
        catch (Exception ex)
        {
            Log.Warn("games", $"Couldn't start a game with {start.Label}: {ex.Message}");
            return $"{game.Name} couldn't be started with {start.Label}. Pick another .exe for it.";
        }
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
        var apps = Apps();
        games.AddRange(InstalledGames.FromEa(apps));
        games.AddRange(InstalledGames.FromUbisoft(UbisoftInstalls(), apps));
        games.AddRange(InstalledGames.FromBattleNet(apps));
        games.AddRange(InstalledGames.FromRiot(apps));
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

    /// Windows' list of installed apps: for everyone (64 and 32 bit) and for this account.
    private static List<InstalledGames.AppEntry> Apps()
    {
        var apps = new List<InstalledGames.AppEntry>();
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var list = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                foreach (var name in list?.GetSubKeyNames() ?? [])
                {
                    using var app = list!.OpenSubKey(name);
                    string? Text(string value) => app?.GetValue(value) as string;
                    apps.Add(new(name, Text("DisplayName"), Text("InstallLocation")?.Trim().Trim('"'), Text("UninstallString"), Text("DisplayIcon")));
                }
            }
            catch (Exception ex) { Log.Quiet(ex); }
        return apps;
    }

    private static List<(string, string?)> UbisoftInstalls()
    {
        var installs = new List<(string, string?)>();
        try
        {
            using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
            foreach (var id in list?.GetSubKeyNames() ?? [])
            {
                using var game = list!.OpenSubKey(id);
                installs.Add((id, game?.GetValue("InstallDir") as string));
            }
        }
        catch (Exception ex) { Log.Quiet(ex); }
        return installs;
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
        else
        {
            _ = LoadIconsAsync();
            _ = UpdateArtAsync();
        }
    }

    private void Combine()
    {
        Games = InstalledGames.Combine(_installed, _boost.Games.Select(g => (g.Path, g.Name)), _saved.Hidden, _saved.Played, File.Exists)
                              .Where(g => g.BoostPath is not null || !Art.IsSoftware(g)).ToList();      // Steam sells programs too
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
