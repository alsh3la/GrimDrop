using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Drop;

/// The details on a game's page (Web\js\gameinfo.js, GameDetails.cs).
///   C# → JS: {type:"gameInfo"} for the open page, {type:"giFound"} while choosing, {type:"giShot"} a screenshot in full size
///   JS → C#: commands that begin with gi.
/// And the wishlist (Web\js\wishlist.js, GameWishlist.cs):
///   C# → JS: {type:"wishlist"}, {type:"wlFound"} while searching
///   JS → C#: commands that begin with wl.
public sealed partial class WebBridge
{
    private string? _infoKey;                      // the game whose page is open

    private async Task OnGameInfoAsync(string cmd, JsonNode? msg)
    {
        var details = _window.Games.Details;
        if (cmd == "giClose") { _infoKey = null; return; }
        if (cmd == "giStop") { details.StopFinding(); return; }
        if (Game(msg) is not { } game) return;
        switch (cmd)
        {
            case "giOpen":
                _infoKey = game.Key;
                PushGameInfo(game.Key);
                await details.OpenAsync(game);
                break;
            case "giFind":
                await details.FindAsync(Str(msg, "text"), (choices, busy, note) => Post(new
                {
                    type = "giFound", key = game.Key, busy, note,
                    items = choices.Select(c => new { name = c.Choice.Name, year = c.Choice.Year, studio = c.Choice.Studio, from = c.Choice.From, cover = c.File is null ? null : ArtUrl(c.File) }),
                }));
                break;
            case "giChoose":
                if (details.Choose(game.Key, msg?["id"]?.GetValue<int>() ?? -1)) await _window.Games.CorrectedAsync(game);
                break;
            case "giSkip":
                details.Skip(game.Key);
                await _window.Games.CorrectedAsync(game);
                break;
            case "giAuto":
                details.Unfix(game.Key);
                await _window.Games.CorrectedAsync(game);
                break;
            case "giShot":
                var index = msg?["index"]?.GetValue<int>() ?? -1;
                var file = await details.LargeAsync(game, index);
                Post(new { type = "giShot", key = game.Key, index, url = file is null ? null : ArtUrl(file) });
                break;
            case "giLink":
                // Only an address that is part of these details.
                var url = Str(msg, "url");
                if (details.Get(game)?.Info is { } info && GameInfoReader.Web(url) is not null
                    && info.Links.Concat(info.Sources).Select(l => l.Url).Concat(info.Scores.Select(s => s.Url)).Append(details.Price(game)?.Url).Contains(url))
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
                break;
        }
    }

    private async Task OnWishlistAsync(string cmd, JsonNode? msg)
    {
        var (list, details) = (_window.Games.Wishlist, _window.Games.Details);
        switch (cmd)
        {
            case "wlOpen": await list.UpdateAsync(); break;
            case "wlFind":
                var text = Str(msg, "text");
                await details.FindAsync(text, (choices, busy, note) => Post(new
                {
                    type = "wlFound", text, busy, note,
                    items = choices.Select(c => new { name = c.Choice.Name, year = c.Choice.Year, studio = c.Choice.Studio, from = c.Choice.From, steam = c.Choice.Ids.Steam,
                        added = list.Has(c.Choice.Ids), cover = c.File is null ? null : ArtUrl(c.File) }),
                }));
                break;
            case "wlStop": details.StopFinding(); break;
            case "wlAdd":
                // The name too: the list can be a newer one by now.
                if (details.Found(msg?["id"]?.GetValue<int>() ?? -1) is not { } game || game.Name != Str(msg, "name")) break;
                if (list.Add(game) is { } full) Post(new { type = "gameError", text = full });
                await list.UpdateAsync();
                break;
            case "wlRemove": list.Remove(Str(msg, "key")); break;
            case "wlGo":
                if (list.Games.FirstOrDefault(w => w.Key == Str(msg, "key")) is { } wish && (msg?["price"]?.GetValue<bool>() == true ? list.Price(wish)?.Url : wish.Page) is { } url)
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
                break;
        }
    }

    private void PushWishlist()
    {
        if (!_ready) return;
        var list = _window.Games.Wishlist;
        Post(new
        {
            type = "wishlist", busy = list.Busy, problem = list.Problem, online = _window.Games.Art.Online, account = _window.Games.DetailSources.HasService(),
            games = list.Games.Select(w => new
            {
                key = w.Key, name = w.Name, studio = w.Studio, genres = w.Genres, released = w.Released, coming = w.Coming, page = w.Page is not null, added = w.Added.ToUnixTimeMilliseconds(),
                cover = list.Cover(w) is { } file ? ArtUrl(file) : null, priced = list.Priced(w),
                price = list.Price(w) is { } p ? new { currency = p.Currency, stores = p.Stores, storesLow = p.StoresLow, keyshops = p.Keyshops, keyshopsLow = p.KeyshopsLow } : null,
            }),
        });
    }

    private void PushGameInfo(string key)
    {
        if (!_ready || key != _infoKey || _window.Games.Games.FirstOrDefault(g => g.Key == key) is not { } game) return;
        var details = _window.Games.Details;
        var entry = details.Get(game);
        var info = entry?.Info;
        object Link(GameInfo.Link l) => new { name = l.Name, url = l.Url };
        object Need(GameInfo.Need n) => new { name = n.Name, value = n.Value };
        Post(new
        {
            type = "gameInfo", key,
            busy = details.Busy(key), problem = details.Problem(key), @fixed = details.IsFixed(key), skipped = details.Skipped(game),
            online = _window.Games.Art.Online, playing = _boost.ActiveGame is not null, looked = entry is not null, account = _window.Games.DetailSources.HasService(),
            at = entry?.At.ToUnixTimeMilliseconds(),
            price = details.Price(game) is { } p ? new { url = p.Url, currency = p.Currency, stores = p.Stores, storesLow = p.StoresLow, keyshops = p.Keyshops, keyshopsLow = p.KeyshopsLow } : null,
            info = info is null ? null : new
            {
                name = info.Name, summary = info.Summary, about = info.About, released = info.Released, coming = info.Coming,
                developers = info.Developers, publishers = info.Publishers, genres = info.Genres,
                scores = info.Scores.Select(s => new { from = s.From, value = s.Value, about = s.About, url = s.Url }),
                shots = info.Shots.Select((s, i) => new { index = i, url = s.File is null ? null : ArtUrl(s.File) }).Where(s => s.url is not null),
                minimum = info.Minimum.Select(Need), recommended = info.Recommended.Select(Need),
                links = info.Links.Select(Link), sources = info.Sources.Select(Link),
            },
        });
    }
}
