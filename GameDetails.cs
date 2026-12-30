using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Drop;

/// The details of the games in the library: finds out which game each one is, keeps its details in %LOCALAPPDATA%\Grim\GameDetails (and small
/// screenshots in Artwork\details, where the page can show them), and remembers what was corrected by hand in gamedetails.json.
/// Used from one thread at a time (the window's). No Windows code: tests/games runs it.
public sealed class GameDetails
{
    /// What someone chose under "Wrong game?". No ids: this game has no details.
    public sealed record Fix(string? Steam, string? Igdb, string? Brain, string Name);

    private sealed class Saved
    {
        public Dictionary<string, Fix> Fixes { get; set; } = [];
    }

    /// One game's file.
    public sealed class Entry
    {
        /// Which game was asked for. When that changes, the details are of the wrong game.
        public string Asked { get; set; } = "";
        /// null: no source knows it, or more than one game has this name.
        public GameInfo? Info { get; set; }
        /// Its number on Steam, also for a game from another launcher.
        public string? Steam { get; set; }
        public DateTimeOffset At { get; set; }
        /// Whether IGDB could be asked. If not, it's worth looking again once it can.
        public bool Full { get; set; }
    }

    public const string NoGame = "none";
    private const string Pictures = "details", Large = "details-large";
    private static readonly TimeSpan Refresh = TimeSpan.FromDays(30), Soon = TimeSpan.FromDays(7), Retry = TimeSpan.FromDays(1);
    /// Steam allows about 200 questions in 5 minutes, and a game takes up to 4.
    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(6);

    private readonly string _file, _folder, _art;
    private readonly GameInfoSources _sources;
    private readonly Func<bool> _mayRun, _online;
    private readonly Saved _saved;
    private readonly Dictionary<string, Entry?> _entries = [];
    private readonly Dictionary<string, (string Asked, Task Work)> _working = [];
    private readonly Dictionary<string, string> _problems = [];
    private IReadOnlyList<LibraryGame> _games = [];
    private bool _running, _again, _force;
    private CancellationTokenSource? _finding;
    private List<GameChoice> _choices = [];

    /// `art` is the Artwork folder.
    public GameDetails(string data, string art, GameInfoSources sources, Func<bool> mayRun, Func<bool> online)
    {
        _file = Path.Combine(data, "gamedetails.json");
        _folder = Path.Combine(data, "GameDetails");
        _art = art;
        (_sources, _mayRun, _online) = (sources, mayRun, online);
        try { _saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_file)) ?? new(); }
        catch { _saved = new(); }
        _saved.Fixes ??= [];
        foreach (var (key, fix) in _saved.Fixes.ToList())                    // the file can come from a backup
            if (fix?.Name is null || new[] { fix.Steam, fix.Igdb, fix.Brain }.Any(id => id is not null && !GameInfoReader.IsNumber(id))) _saved.Fixes.Remove(key);
        ClearLarge();
    }

    /// The details of the game with this key changed, or whether they're being looked for.
    public event Action<string>? Changed;

    public bool IsFixed(string key) => _saved.Fixes.ContainsKey(key);
    public bool Busy(string key) => _working.ContainsKey(key);
    /// Why there's nothing new, for the page.
    public string? Problem(string key) => _problems.GetValueOrDefault(key);

    /// The details to show: never those of a game it turned out not to be.
    public Entry? Get(LibraryGame game) => !Skipped(game) && Load(game.Key) is { } entry && entry.Asked == Asked(game) ? entry : null;

    /// The same tile in the library, but the game someone said it is. The artwork is looked for with this too.
    public LibraryGame As(LibraryGame game)
    {
        if (!_saved.Fixes.TryGetValue(game.Key, out var fix)) return game;
        var ids = new GameIds(fix.Steam, fix.Igdb, fix.Brain);
        // Without details, a Steam game still is what Steam says. For the others the name was the only clue, and it was wrong.
        if (!ids.Any) return game.Source == InstalledGames.Steam ? game : game with { Fix = NoGame };
        return game with { Source = fix.Steam is null ? "fixed" : InstalledGames.Steam, Id = fix.Steam ?? "", Name = fix.Name, Fix = $"{fix.Steam}/{fix.Igdb}/{fix.Brain}" };
    }

    private string Asked(LibraryGame game) => As(game) is { Fix: { } fix } ? "fix " + fix : game.Source == InstalledGames.Steam ? "steam " + game.Id : "name " + game.Name;
    /// Someone said that this game has no details.
    public bool Skipped(LibraryGame game) => _saved.Fixes.TryGetValue(game.Key, out var fix) && fix is { Steam: null, Igdb: null, Brain: null };

    // MARK: By itself

    /// Looks for what's missing or old, one game after the other. `force` also asks again where something was missing.
    public async Task UpdateAsync(IReadOnlyList<LibraryGame> games, bool force = false)
    {
        _games = games;
        _force |= force;
        if (_running) { _again = true; return; }
        _running = true;
        try
        {
            var failed = 0;
            do
            {
                (_again, var all, _force) = (false, _force, false);
                foreach (var game in _games.Where(g => !g.Hidden && Due(g, all)).ToList())
                {
                    if (!_mayRun() || !_online()) return;
                    if (!Due(game, all) || _games.All(g => g.Key != game.Key)) continue;       // opened, or removed, in the meantime
                    // One game's page can be broken. Twice in a row is no connection, or asked too much: the next ones would fail too.
                    failed = await LookAsync(game) ? 0 : failed + 1;
                    if (failed == 2) return;
                    if (_again) break;
                    await Task.Delay(Pause);
                }
            } while (_again);
        }
        catch (Exception ex) { Log.Error("games", "Looking for game details failed", ex); }
        finally { _running = false; }
    }

    private bool Due(LibraryGame game, bool force)
    {
        if (Skipped(game)) return false;
        if (Get(game) is not { } entry) return true;
        var age = DateTimeOffset.Now - entry.At;
        if (age < TimeSpan.Zero || age > (entry.Info is null or { Coming: true } ? Soon : Refresh)) return true;
        var canBeFuller = !entry.Full && _sources.HasService();
        return force ? canBeFuller || entry.Info is null : canBeFuller && age > Retry;
    }

    /// Someone opened the game's page: it goes first.
    public async Task OpenAsync(LibraryGame game)
    {
        if (Due(game, false) && _mayRun() && _online()) await LookAsync(game);
        await LookForPriceAsync(game);
    }

    // MARK: Where to buy

    private static readonly TimeSpan PriceAge = TimeSpan.FromHours(3);
    private readonly Dictionary<string, (string Asked, GamePrice? Price, DateTimeOffset At)> _prices = [];

    /// Only a recent one: an old price is a wrong price, so they aren't saved.
    public GamePrice? Price(LibraryGame game) =>
        !Skipped(game) && _prices.TryGetValue(game.Key, out var known) && known.Asked == Asked(game) && DateTimeOffset.Now - known.At < PriceAge ? known.Price : null;

    /// Only for a page someone opens.
    private async Task LookForPriceAsync(LibraryGame game)
    {
        if (Get(game) is not { Info: { } info } entry || !_mayRun() || !_online() || !_sources.HasService()) return;
        if (entry.Steam is null && IsFixed(game.Key)) return;                                  // another game has its name, perhaps at GG.deals too
        var asked = Asked(game);
        if (_prices.TryGetValue(game.Key, out var known) && known.Asked == asked && DateTimeOffset.Now - known.At < PriceAge) return;
        try
        {
            _prices[game.Key] = (asked, await _sources.PriceAsync(entry.Steam, info.Name), DateTimeOffset.Now);
            Changed?.Invoke(game.Key);
        }
        catch (GameServiceException ex) { Log.Info("games", $"No prices: {ex.Message}"); }
    }

    /// Asks the sources about one game. False when they couldn't be reached.
    private async Task<bool> LookAsync(LibraryGame game)
    {
        var asked = Asked(game);
        while (_working.TryGetValue(game.Key, out var other))
        {
            await other.Work;
            if (other.Asked == asked) return true;
        }
        var done = new TaskCompletionSource();
        _working[game.Key] = (asked, done.Task);
        _problems.Remove(game.Key);
        Changed?.Invoke(game.Key);
        try
        {
            var entry = await AskAsync(game, asked);
            if (Asked(game) != asked) return true;                       // corrected meanwhile: these are the details of the wrong one
            // Found before, and now only missing because something was down: the old details stay.
            if (Get(game) is { Info: not null } old && (entry.Info is null || (old.Full && !entry.Full)))
            {
                old.At = DateTimeOffset.Now - Refresh + Retry;
                entry = old;
            }
            if (entry.Info is { } info)
                foreach (var some in info.Shots.Chunk(4))
                    await Task.WhenAll(some.Select(async s => s.File = await KeepPictureAsync(game.Key, s.Small)));
            if (Asked(game) != asked) return true;
            Keep(game.Key, entry);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            Log.Info("games", $"No details for {game.Source} {game.Id}: {ex.Message}");
            _problems[game.Key] = ex is HttpRequestException { StatusCode: { } code } ? $"Steam's store refused the question ({(int)code}). Grim tries again next time." : "Steam's store couldn't be reached. Grim tries again next time.";
            return false;
        }
        finally
        {
            _working.Remove(game.Key);
            done.SetResult();
            Changed?.Invoke(game.Key);
        }
    }

    private async Task<Entry> AskAsync(LibraryGame game, string asked)
    {
        var fix = _saved.Fixes.GetValueOrDefault(game.Key);
        var name = fix?.Name ?? game.Name;
        var certain = fix is not null || game.Source == InstalledGames.Steam;
        var steam = fix is not null ? fix.Steam : game.Source == InstalledGames.Steam ? game.Id : null;
        GameInfo? fromSteam = null, fromIgdb = null, fromBrain = null;
        bool full = true, mayAskBrain = true;
        Exception? steamFailed = null;
        try
        {
            if (fix is null) steam ??= await _sources.FindSteamAsync(name);
            fromSteam = steam is null ? null : await _sources.SteamAsync(steam, onlyGames: !certain);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException) { (steamFailed, full, mayAskBrain) = (ex, false, false); }
        if (fromSteam is null && !certain) steam = null;

        try
        {
            if (fix is null or { Igdb: not null } or { Steam: not null })
                fromIgdb = (await _sources.IgdbAsync(new(steam, fix?.Igdb), name))?.Info;
        }
        catch (GameServiceException ex) { (full, mayAskBrain) = (false, !ex.Ready); Log.Info("games", $"No details from IGDB: {ex.Message}"); }
        // GameBrain allows few questions a day, so only for games the others don't have.
        if (fix?.Brain is not null || (fix is null && fromSteam is null && fromIgdb is null && mayAskBrain))
            try { fromBrain = (await _sources.GameBrainAsync(new(Brain: fix?.Brain), name))?.Info; }
            catch (GameServiceException ex) { full = false; Log.Info("games", $"No details from GameBrain: {ex.Message}"); }
        // IGDB alone is better than nothing, and Steam is asked again tomorrow. Without either, it's a failure and not "no such game". Details from before stay.
        if (steamFailed is not null)
        {
            if ((fromIgdb is null && fromBrain is null) || Get(game)?.Info is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(steamFailed);
            Log.Info("games", $"Nothing from Steam for {game.Source} {game.Id}: {steamFailed.Message}");
        }
        return new() { Asked = asked, Steam = steam, Info = GameInfo.Merge(fromSteam, fromIgdb, fromBrain), At = DateTimeOffset.Now, Full = full };
    }

    // MARK: By hand

    /// Games to choose from, with a small cover in the Artwork folder. A newer search ends an older one.
    public async Task FindAsync(string name, Action<IReadOnlyList<(GameChoice Choice, string? File)>, bool, string?> show)
    {
        StopFinding();
        var finding = _finding = new CancellationTokenSource();
        var ct = finding.Token;
        name = name.Trim();
        if (name == "") { show([], false, "Type the name of the game."); return; }
        if (!_online()) { show([], false, "Looking online is off. Turn it on under Artwork settings."); return; }
        show([], true, null);
        try
        {
            var (choices, note) = await _sources.SearchAsync(name, ct);
            ct.ThrowIfCancellationRequested();
            _choices = choices;
            if (choices.Count == 0) note = "Nothing found. Try another name." + (note is null ? "" : " " + note);
            show([.. choices.Select(c => (c, (string?)null))], choices.Count > 0, note);
            var files = await Task.WhenAll(choices.Select(c => c.Cover is null ? Task.FromResult<string?>(null) : KeepAsync(Large, c.Cover, ct)));
            if (!ct.IsCancellationRequested && choices.Count > 0) show([.. choices.Zip(files)], false, note);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            Log.Quiet(ex);
            if (!ct.IsCancellationRequested) show([], false, "The search didn't work. Check the connection and try again.");
        }
    }

    public void StopFinding()
    {
        _finding?.Cancel();
        _finding = null;
        _choices = [];
    }

    /// One of the games found, by its place in the list.
    public GameChoice? Found(int index) => _choices.ElementAtOrDefault(index);

    /// Uses one of the games found, by its place in the list. False when the list is another one by now.
    public bool Choose(string key, int index)
    {
        if (index < 0 || index >= _choices.Count) return false;
        var (ids, name) = (_choices[index].Ids, _choices[index].Name);
        Set(key, new(ids.Steam, ids.Igdb, ids.Brain, name));
        return true;
    }

    /// No details for this game.
    public void Skip(string key) => Set(key, new(null, null, null, ""));
    /// Back to what Grim finds by itself.
    public void Unfix(string key) => Set(key, null);

    private void Set(string key, Fix? fix)
    {
        if (fix is null) _saved.Fixes.Remove(key); else _saved.Fixes[key] = fix;
        _problems.Remove(key);
        try
        {
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_saved));
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch (Exception ex) { Log.Quiet(ex); }
        Changed?.Invoke(key);
    }

    // MARK: Files

    /// A screenshot in full size, fetched when someone looks at it. Returns its place in the Artwork folder, or null.
    public async Task<string?> LargeAsync(LibraryGame game, int index)
    {
        if (Get(game)?.Info?.Shots is not { } shots || index < 0 || index >= shots.Count || !_online() || !_mayRun()) return null;
        return await KeepAsync(Large, shots[index].Large, default);
    }

    private Task<string?> KeepPictureAsync(string key, string url) => KeepAsync($"{Pictures}/{Hash(key)}", url, default);

    /// null when it isn't there: one missing picture isn't worth stopping for.
    public async Task<string?> KeepAsync(string folder, string url, CancellationToken ct)
    {
        try
        {
            var name = $"{folder}/{Hash(url)}";
            foreach (var type in new[] { ".jpg", ".png", ".webp" }) if (File.Exists(Path.Combine(_art, name + type))) return name + type;
            if (await _sources.PictureAsync(url, ct) is not { } picture) return null;
            var path = Path.Combine(_art, name + picture.Type);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var part = $"{path}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllBytesAsync(part, picture.Data, ct);
            File.Move(part, path, overwrite: true);
            return name + picture.Type;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException) { Log.Quiet(ex); return null; }
    }

    private void ClearLarge()
    {
        try { if (Directory.Exists(Path.Combine(_art, Large))) Directory.Delete(Path.Combine(_art, Large), recursive: true); }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    private string PathOf(string key) => Path.Combine(_folder, Hash(key) + ".json");

    private Entry? Load(string key)
    {
        if (_entries.TryGetValue(key, out var known)) return known;
        Entry? entry = null;
        try { if (File.Exists(PathOf(key))) entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(PathOf(key))); }
        catch (Exception ex) { Log.Quiet(ex); }                          // broken: looked for again
        return _entries[key] = entry;
    }

    private void Keep(string key, Entry entry)
    {
        _entries[key] = entry;
        try
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(PathOf(key) + ".tmp", JsonSerializer.Serialize(entry));
            File.Move(PathOf(key) + ".tmp", PathOf(key), overwrite: true);
            // Pictures of an earlier look, or of the game it turned out not to be.
            var pictures = Path.Combine(_art, Pictures, Hash(key));
            if (!Directory.Exists(pictures)) return;
            var used = (entry.Info?.Shots ?? []).Select(s => Path.GetFileName(s.File)).ToHashSet();
            foreach (var file in Directory.EnumerateFiles(pictures).Where(f => !used.Contains(Path.GetFileName(f))).ToList()) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Quiet(ex); }
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
}
