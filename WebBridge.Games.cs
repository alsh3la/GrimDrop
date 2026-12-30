using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Drop;

/// The details on a game's page (Web\js\gameinfo.js, GameDetails.cs).
///   C# → JS: {type:"gameInfo"} for the open page, {type:"giFound"} while choosing, {type:"giShot"} a screenshot in full size
///   JS → C#: commands that begin with gi.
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
