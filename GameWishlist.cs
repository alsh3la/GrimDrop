using System.Text.Json;

namespace Drop;

/// Games someone wants to have: found by name (GameInfoSources.cs), kept in wishlist.json, with their genre, date and price.
/// Used from one thread at a time (the window's). No Windows code: tests/games runs it.
public sealed class GameWishlist
{
    /// `Cover` and `Page` are web addresses; `Released` is as a person reads it.
    public sealed record Wish(string Key, string Name, string? Steam, string? Igdb, string? Brain, string? Studio, List<string> Genres, string? Released, bool Coming,
        string? Cover, string? Page, DateTimeOffset Added);

    private sealed class Saved
    {
        public List<Wish> Games { get; set; } = [];
        /// When each game's details were last looked up on this PC, by key.
        public Dictionary<string, DateTimeOffset> Looked { get; set; } = [];
    }

    public const int Most = 200;
    private const string Pictures = "wishlist";
    private static readonly TimeSpan Refresh = TimeSpan.FromDays(30), Soon = TimeSpan.FromDays(7), PriceAge = TimeSpan.FromHours(3);
    /// Between two games, so a long list doesn't ask Steam and GG.deals too much at once.
    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(2);

    private readonly string _file;
    private readonly GameDetails _details;
    private readonly GameInfoSources _sources;
    private readonly Func<bool> _mayRun, _online;
    private readonly Saved _saved;
    private readonly Dictionary<string, string?> _covers = [];
    private readonly Dictionary<string, (GamePrice? Price, DateTimeOffset At)> _prices = [];
    private bool _running, _again;

    public GameWishlist(string data, GameDetails details, GameInfoSources sources, Func<bool> mayRun, Func<bool> online)
    {
        _file = Path.Combine(data, "wishlist.json");
        (_details, _sources, _mayRun, _online) = (details, sources, mayRun, online);
        try { _saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_file)) ?? new(); }
        catch { _saved = new(); }
        _saved.Looked ??= [];
        // The file can come from a backup.
        _saved.Games = [.. (_saved.Games ?? []).Where(w => w?.Name is { Length: > 0 } && w.Key == KeyOf(new(w.Steam, w.Igdb, w.Brain)))
            .Select(w => w with { Genres = [.. (w.Genres ?? []).OfType<string>()], Page = GameInfoReader.Web(w.Page) }).DistinctBy(w => w.Key).Take(Most)];
    }

    public event Action? Changed;

    public IReadOnlyList<Wish> Games => _saved.Games;
    public bool Busy => _running;
    /// Why there are no prices or details, for the page.
    public string? Problem { get; private set; }
    public string? Cover(Wish wish) => _covers.GetValueOrDefault(wish.Key);
    public GamePrice? Price(Wish wish) => _prices.TryGetValue(wish.Key, out var known) && Fresh(known.At) ? known.Price : null;
    /// Whether its price was asked for: without one, nobody sells it.
    public bool Priced(Wish wish) => _prices.TryGetValue(wish.Key, out var known) && Fresh(known.At);

    private static bool Fresh(DateTimeOffset at) => DateTimeOffset.Now - at < PriceAge;

    /// null when an id isn't a number, or there is none.
    private static string? KeyOf(GameIds ids) =>
        new[] { ids.Steam, ids.Igdb, ids.Brain }.Any(id => id is not null && !GameInfoReader.IsNumber(id)) ? null
        : ids.Steam is { } steam ? "steam:" + steam : ids.Igdb is { } igdb ? "igdb:" + igdb : ids.Brain is { } brain ? "brain:" + brain : null;

    public bool Has(GameIds ids) => _saved.Games.Any(w => (ids.Steam is not null && w.Steam == ids.Steam) || (ids.Igdb is not null && w.Igdb == ids.Igdb) || (ids.Brain is not null && w.Brain == ids.Brain));

    /// Adds a game someone found. Returns what went wrong, or null.
    public string? Add(GameChoice game)
    {
        if (Has(game.Ids) || KeyOf(game.Ids) is not { } key) return null;
        if (_saved.Games.Count >= Most) return $"The wishlist is full ({Most} games). Remove one first.";
        _saved.Games.Add(new(key, game.Name, game.Ids.Steam, game.Ids.Igdb, game.Ids.Brain, game.Studio, [], game.Year, false, game.Cover, null, DateTimeOffset.Now));
        Save();
        Changed?.Invoke();
        return null;
    }

    public void Remove(string key)
    {
        if (_saved.Games.RemoveAll(w => w.Key == key) == 0) return;
        _saved.Looked.Remove(key);
        _prices.Remove(key);
        Save();
        Changed?.Invoke();
    }

    /// Covers, then what's missing or old of each game: its details and its price. Only when someone looks at the wishlist.
    public async Task UpdateAsync()
    {
        if (_running) { _again = true; return; }
        if (!_mayRun() || !_online()) return;
        _running = true;
        Problem = null;
        Changed?.Invoke();
        try
        {
            do
            {
                _again = false;
                foreach (var some in _saved.Games.Where(w => _covers.GetValueOrDefault(w.Key) is null && w.Cover is not null).ToList().Chunk(4))
                {
                    await Task.WhenAll(some.Select(async w => _covers[w.Key] = await _details.KeepAsync(Pictures, w.Cover!, default)));
                    Changed?.Invoke();
                }
                foreach (var key in _saved.Games.Select(w => w.Key).ToList())
                {
                    if (!_mayRun() || !_online()) return;
                    if (_saved.Games.Find(w => w.Key == key) is not { } wish) continue;                  // removed meanwhile
                    var asked = false;
                    if (Due(wish)) { await LookAsync(wish); asked = true; }
                    if (_sources.HasService() && !Priced(wish))
                    {
                        var price = await _sources.PriceAsync(wish.Steam, wish.Name);
                        _prices[key] = (price, DateTimeOffset.Now);
                        asked = true;
                    }
                    if (!asked) continue;
                    Changed?.Invoke();
                    if (_again) break;                                                                   // a new game shows its cover first
                    await Task.Delay(Pause);
                }
            } while (_again);
        }
        catch (GameServiceException ex) { Problem = "Prices couldn't be looked up. Grim tries again when you open the wishlist."; Log.Info("games", $"No prices for the wishlist: {ex.Message}"); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            Problem = "The stores couldn't be reached. Grim tries again when you open the wishlist.";
            Log.Info("games", $"Nothing new for the wishlist: {ex.Message}");
        }
        finally
        {
            _running = false;
            Changed?.Invoke();
        }
    }

    private bool Due(Wish wish) => !_saved.Looked.TryGetValue(wish.Key, out var at) || DateTimeOffset.Now - at is var age && (age < TimeSpan.Zero || age > (wish.Coming ? Soon : Refresh));

    private async Task LookAsync(Wish wish)
    {
        GameInfo? info = null;
        if (wish.Steam is { } steam) info = await _sources.SteamAsync(steam, onlyGames: false);
        try
        {
            if (info is null && wish.Igdb is not null) info = (await _sources.IgdbAsync(new(Igdb: wish.Igdb), wish.Name))?.Info;
            else if (info is null && wish.Brain is not null) info = (await _sources.GameBrainAsync(new(Brain: wish.Brain), wish.Name))?.Info;
        }
        catch (GameServiceException) when (!_sources.HasService()) { return; }                         // signed out: again once signed in
        _saved.Looked[wish.Key] = DateTimeOffset.Now;
        var at = _saved.Games.IndexOf(wish);
        if (at >= 0 && info is not null)
            _saved.Games[at] = wish with
            {
                Studio = info.Developers.FirstOrDefault() ?? wish.Studio, Genres = info.Genres.Count > 0 ? [.. info.Genres.Take(3)] : wish.Genres,
                Released = info.Released ?? wish.Released, Coming = info.Coming, Page = info.Sources.FirstOrDefault()?.Url ?? wish.Page,
            };
        if (at >= 0) Save();
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_saved));
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }
}
