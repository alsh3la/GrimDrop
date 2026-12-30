using System.Text.Json;
using System.Text.Json.Nodes;

namespace Drop;

/// Which game it is, at each source. Any of them can be missing.
public sealed record GameIds(string? Steam = null, string? Igdb = null, string? Brain = null)
{
    public bool Any => Steam is not null || Igdb is not null || Brain is not null;
}

/// A game someone can choose under "Wrong game?".
public sealed record GameChoice(GameIds Ids, string Name, string? Year, string? Studio, string? Cover, string From);

/// What GG.deals knows about buying a game. Amounts are like "9.99", null when nobody sells it. Its rules: link only to GG.deals, and name it.
public sealed record GamePrice(string Url, string Currency, string? Stores, string? StoresLow, string? Keyshops, string? KeyshopsLow);

/// Why RS's account service gave no details. Ready = false: it isn't there or has no keys, so asking again soon is pointless.
public sealed class GameServiceException(bool ready, string message) : Exception(message) { public bool Ready => ready; }

/// Asks for the details of games: Steam's store without a key, IGDB and GameBrain through RS's account service (Account\cloud\src\games.js),
/// which has the keys. No Windows code, so tests/games runs it against a stand-in.
public sealed class GameInfoSources(ArtworkSources web)
{
    /// Asks the account service for games/…; null while nobody is signed in.
    public Func<string, CancellationToken, Task<JsonObject>>? Service { get; set; }
    /// Whether someone is signed in to it.
    public Func<bool> HasService { get; set; } = () => false;

    public Task<(byte[] Data, string Type)?> PictureAsync(string url, CancellationToken ct = default) => web.DownloadAsync(url, ct);

    // MARK: One game

    /// null: Steam doesn't sell it (any more), or it's something else than a game.
    public async Task<GameInfo?> SteamAsync(string id, bool onlyGames, CancellationToken ct = default)
    {
        using var answer = await web.GetJsonAsync($"https://store.steampowered.com/api/appdetails?appids={id}&l=english&cc=US", null, ct);
        if (answer is null) return null;
        if (answer.RootElement.ValueKind == JsonValueKind.Null) throw new HttpRequestException("Steam's store had no answer.");          // asked too often
        var entry = GameInfoReader.Get(answer.RootElement, id);
        if (GameInfoReader.Get(entry, "success").ValueKind != JsonValueKind.True || GameInfoReader.Get(entry, "data") is not { ValueKind: JsonValueKind.Object } data) return null;
        if (onlyGames && GameInfoReader.Text(data, "type") != "game") return null;
        using var reviews = await ReviewsAsync(id, ct);
        return GameInfoReader.Steam(id, data, reviews is null ? default : GameInfoReader.Get(reviews.RootElement, "query_summary"));
    }

    /// The rating is only an extra: without it, the rest still counts.
    private async Task<JsonDocument?> ReviewsAsync(string id, CancellationToken ct)
    {
        try { return await web.GetJsonAsync($"https://store.steampowered.com/ajaxappreviews/{id}?json=1&language=all&purchase_type=all&num_per_page=0", null, ct); }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is TaskCanceledException && !ct.IsCancellationRequested)) { Log.Info("games", $"No rating from Steam: {ex.Message}"); return null; }
    }

    public async Task<string?> FindSteamAsync(string name, CancellationToken ct = default) => ArtworkSources.Match(name, await web.SearchStoreAsync(name, ct));

    public async Task<(string Id, GameInfo Info)?> IgdbAsync(GameIds ids, string name, CancellationToken ct = default)
    {
        var games = await AskAsync(ids.Igdb is { } id ? "igdb?id=" + id : ids.Steam is { } steam ? "igdb?steam=" + steam : "igdb?name=" + Uri.EscapeDataString(name), ct);
        // By number there is one. Steam's can have a second entry, such as an edition: the name decides, else the first.
        var found = ids is { Igdb: null, Steam: null } ? Same(name, games) : games.Count == 1 ? games[0] : Same(name, games) ?? games.Cast<JsonElement?>().FirstOrDefault();
        return found is { } game && GameInfoReader.Id(game) is { } its ? (its, GameInfoReader.Igdb(game)) : null;
    }

    public async Task<(string Id, GameInfo Info)?> GameBrainAsync(GameIds ids, string name, CancellationToken ct = default)
    {
        var id = ids.Brain ?? (Same(name, await AskAsync("gamebrain?name=" + Uri.EscapeDataString(name), ct)) is { } found ? GameInfoReader.Id(found) : null);
        if (id is null) return null;
        var games = await AskAsync("gamebrain?id=" + id, ct);
        return games.Count > 0 ? (id, GameInfoReader.GameBrain(games[0])) : null;
    }

    /// By its number on Steam; without one by name, and only when GG.deals calls it the same.
    public async Task<GamePrice?> PriceAsync(string? steam, string name, CancellationToken ct = default)
    {
        var slug = ArtworkSources.Plain(name).Replace(' ', '-');
        if (steam is null && (slug.Length is 0 or > 100 || !slug.All(c => c == '-' || char.IsAsciiLetterOrDigit(c)))) return null;
        var games = await AskAsync(steam is not null ? "ggdeals?steam=" + steam : "ggdeals?slug=" + slug, ct);
        if (games.Count == 0 || (steam is null && ArtworkSources.Match(name, [("1", GameInfoReader.Text(games[0], "title") ?? "")]) is null)) return null;
        var prices = GameInfoReader.Get(games[0], "prices");
        if (GameInfoReader.Web(GameInfoReader.Text(games[0], "url")) is not { } url || new Uri(url) is not { Scheme: "https", Host: "gg.deals" or "www.gg.deals" }
            || GameInfoReader.Text(prices, "currency") is not { Length: 3 } currency) return null;
        string? Amount(string key) => decimal.TryParse(GameInfoReader.Text(prices, key), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var amount)
            ? amount.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        var price = new GamePrice(url, currency, Amount("currentRetail"), Amount("historicalRetail"), Amount("currentKeyshops"), Amount("historicalKeyshops"));
        return price is { Stores: null, Keyshops: null } ? null : price;
    }

    private static JsonElement? Same(string name, List<JsonElement> games)
    {
        var id = ArtworkSources.Match(name, [.. games.Select(g => (Id: GameInfoReader.Id(g) ?? "", Name: GameInfoReader.Text(g, "name") ?? "")).Where(g => g.Id != "")]);
        return id is null ? null : games.First(g => GameInfoReader.Id(g) == id);
    }

    private async Task<List<JsonElement>> AskAsync(string ask, CancellationToken ct)
    {
        if (Service is null || !HasService()) throw new GameServiceException(false, "Sign in to your Grim account to add details from IGDB and GameBrain.");
        var answer = await Service(ask, ct);
        return GameInfoReader.Items(JsonSerializer.SerializeToElement(answer), "games");
    }

    // MARK: Choosing

    /// Games with a name like this, from Steam and IGDB. GameBrain is only asked when they know none, because it allows few questions a day.
    public async Task<(List<GameChoice> Choices, string? Note)> SearchAsync(string name, CancellationToken ct = default)
    {
        var choices = new List<GameChoice>();
        string? note = null;
        var found = (await web.SearchStoreAsync(name, ct)).Take(10).ToList();
        if (found.Count > 0)
        {
            var items = (await web.StoreAsync(found.Select(f => f.Id), ct)).ToDictionary(i => i.Id);
            foreach (var (id, title) in found)
            {
                var item = items.GetValueOrDefault(id);
                if (item?.Software == true) continue;
                choices.Add(new(new(Steam: id), title, item?.Year, item?.Studio, item?.Images.FirstOrDefault(i => i.Kind == ArtKind.Cover)?.Thumb, "Steam"));
            }
        }
        try
        {
            foreach (var game in await AskAsync("igdb?name=" + Uri.EscapeDataString(name), ct))
            {
                if (GameInfoReader.Id(game) is not { } id || GameInfoReader.Text(game, "name") is not { } title) continue;
                var steam = GameInfoReader.IgdbSteamId(game);
                var info = GameInfoReader.Igdb(game);
                var choice = new GameChoice(new(steam, id), title, GameInfoReader.Unix(game, "first_release_date")?.Year.ToString(), info.Developers.FirstOrDefault() ?? info.Publishers.FirstOrDefault(),
                    GameInfoReader.IgdbPicture(GameInfoReader.Get(game, "cover"), "t_cover_big"), "IGDB");
                var same = steam is null ? -1 : choices.FindIndex(c => c.Ids.Steam == steam);
                if (same < 0) choices.Add(choice);
                else if (choices[same].Ids.Igdb is null)
                    choices[same] = choices[same] with { Ids = choice.Ids, Year = choices[same].Year ?? choice.Year, Studio = choices[same].Studio ?? choice.Studio, Cover = choices[same].Cover ?? choice.Cover };
            }
        }
        catch (GameServiceException ex) { note = ex.Message; }
        try
        {
            if (choices.Count == 0 && HasService())
                foreach (var game in await AskAsync("gamebrain?name=" + Uri.EscapeDataString(name), ct))
                    if (GameInfoReader.Id(game) is { } id && GameInfoReader.Text(game, "name") is { } title && GameInfoReader.Get(game, "adult_only").ValueKind != JsonValueKind.True)
                        choices.Add(new(new(Brain: id), title, GameInfoReader.Number(game, "year")?.ToString("0"), null, GameInfoReader.Text(game, "image"), "GameBrain"));
        }
        catch (GameServiceException ex) { note = ex.Message; }
        return (choices, note);
    }
}
