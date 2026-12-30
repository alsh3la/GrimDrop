using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Drop;

/// What a game's page shows. Plain text only: the page never gets a source's HTML.
public sealed class GameInfo
{
    public sealed record Score(string From, string Value, string? About, string? Url);
    public sealed record Shot(string Small, string Large) { public string? File { get; set; } }
    public sealed record Link(string Name, string Url);
    /// "OS", "Windows 10". Name is empty for a line without one.
    public sealed record Need(string Name, string Value);

    public string Name { get; set; } = "";
    public string? Summary { get; set; }
    public string? About { get; set; }
    public string? Released { get; set; }
    /// Not out yet: looked at more often.
    public bool Coming { get; set; }
    public List<string> Developers { get; set; } = [];
    public List<string> Publishers { get; set; } = [];
    public List<string> Genres { get; set; } = [];
    public List<Score> Scores { get; set; } = [];
    public List<Shot> Shots { get; set; } = [];
    public List<Need> Minimum { get; set; } = [];
    public List<Need> Recommended { get; set; } = [];
    public List<Link> Links { get; set; } = [];
    /// Who the details are from. IGDB and GameBrain ask for this link.
    public List<Link> Sources { get; set; } = [];

    public const int MostShots = 10;

    /// Each part from the first source that has it, in the order given. Scores and links are from all of them.
    public static GameInfo? Merge(params GameInfo?[] from)
    {
        var all = from.OfType<GameInfo>().ToList();
        if (all.Count == 0) return null;
        T? First<T>(Func<GameInfo, T?> part) where T : class => all.Select(part).FirstOrDefault(p => p is not null);
        List<T> Filled<T>(Func<GameInfo, List<T>> part) => all.Select(part).FirstOrDefault(p => p.Count > 0) ?? [];
        var dated = all.FirstOrDefault(i => i.Released is not null);
        return new()
        {
            Name = all[0].Name, Summary = First(i => i.Summary), About = First(i => i.About), Released = dated?.Released, Coming = (dated ?? all[0]).Coming,
            Developers = Filled(i => i.Developers), Publishers = Filled(i => i.Publishers), Genres = Filled(i => i.Genres),
            Scores = [.. all.SelectMany(i => i.Scores)], Shots = [.. Filled(i => i.Shots).Take(MostShots)],
            Minimum = Filled(i => i.Minimum), Recommended = Filled(i => i.Recommended),
            Links = [.. all.SelectMany(i => i.Links).DistinctBy(l => l.Name)], Sources = [.. all.SelectMany(i => i.Sources)],
        };
    }
}

/// Turns the sources' answers into a GameInfo. Every field can be missing or of another kind than expected.
public static partial class GameInfoReader
{
    // MARK: Steam

    /// `data` from the store's appdetails; `reviews` is query_summary from appreviews.
    public static GameInfo Steam(string id, JsonElement data, JsonElement reviews)
    {
        var page = $"https://store.steampowered.com/app/{id}/";
        var info = new GameInfo
        {
            Name = Clean(Text(data, "name")) ?? "", Summary = Plain(Text(data, "short_description")), About = Plain(Text(data, "about_the_game")),
            Developers = Strings(data, "developers"), Publishers = Strings(data, "publishers"),
            Genres = [.. Items(data, "genres").Select(g => Clean(Text(g, "description"))).OfType<string>()],
            Shots = [.. Items(data, "screenshots").Select(s => Shot(Text(s, "path_thumbnail"), Text(s, "path_full"))).OfType<GameInfo.Shot>()],
            Links = [new("Steam", page)], Sources = [new("Steam", page)],
        };
        if (Get(data, "release_date") is { ValueKind: JsonValueKind.Object } release)
        {
            info.Coming = Get(release, "coming_soon").ValueKind == JsonValueKind.True;
            info.Released = Clean(Text(release, "date")) is { } date ? Day(date) : null;
        }
        if (Get(data, "pc_requirements") is { ValueKind: JsonValueKind.Object } needs)          // an empty list when there are none
        {
            info.Minimum = Needs(Text(needs, "minimum"));
            info.Recommended = Needs(Text(needs, "recommended"));
        }
        if (Number(reviews, "total_reviews") is > 0 and { } total && Number(reviews, "total_positive") is { } good)
            info.Scores.Add(new("Steam players", $"{Math.Round(100 * good / total)}%", $"{Clean(Text(reviews, "review_score_desc")) ?? "Positive"}, {Many(total)} reviews", page + "#app_reviews_hash"));
        if (Get(data, "metacritic") is { ValueKind: JsonValueKind.Object } critics && Number(critics, "score") is { } score)
            info.Scores.Add(new("Metacritic", $"{score:0}", "out of 100", Web(Text(critics, "url"))));
        if (Web(Text(data, "website")) is { } site) info.Links.Insert(0, new("Official site", site));
        return info;
    }

    private static string Day(string date) =>
        DateTime.TryParseExact(date, ["d MMM, yyyy", "MMM d, yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? Day(day) : date;     // or "Q4 2027"
    private static string Day(DateTime day) => day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
    private static string Many(double n) => n.ToString("#,0", CultureInfo.InvariantCulture);

    /// Steam's list: <strong>Minimum:</strong><br><ul><li><strong>OS:</strong> Windows 10</li>…
    private static List<GameInfo.Need> Needs(string? html)
    {
        var needs = new List<GameInfo.Need>();
        foreach (var line in (Plain(html) ?? "").Split('\n').Select(l => l.TrimStart('•', ' ').Trim()))
        {
            if (line == "" || Heading().IsMatch(line)) continue;
            var colon = line.IndexOf(':');
            needs.Add(colon is > 0 and < 30 && line.Length > colon + 1 ? new(line[..colon].TrimEnd('*', ' '), line[(colon + 1)..].Trim()) : new("", line));
        }
        return needs;
    }

    // MARK: IGDB

    public static GameInfo Igdb(JsonElement game)
    {
        var info = new GameInfo { Name = Clean(Text(game, "name")) ?? "", Summary = Clean(Text(game, "summary")) };
        foreach (var part in Items(game, "involved_companies"))
            if (Get(part, "company") is { ValueKind: JsonValueKind.Object } company && Clean(Text(company, "name")) is { } name)
            {
                if (Get(part, "developer").ValueKind == JsonValueKind.True) info.Developers.Add(name);
                if (Get(part, "publisher").ValueKind == JsonValueKind.True) info.Publishers.Add(name);
            }
        info.Publishers = [.. info.Publishers.Distinct().Take(4)];                                  // IGDB lists one for every country
        info.Genres = [.. Items(game, "genres").Select(g => Clean(Text(g, "name"))).OfType<string>()];
        if (Unix(game, "first_release_date") is { } day) (info.Released, info.Coming) = (Day(day), day > DateTime.UtcNow);
        info.Shots = [.. Items(game, "screenshots").Select(s => Shot(IgdbPicture(s, "t_screenshot_med"), IgdbPicture(s, "t_1080p"))).OfType<GameInfo.Shot>()];
        var page = Web(Text(game, "url"));
        void Score(string from, string key)
        {
            if (Number(game, key) is { } value && Number(game, key + "_count") is > 0 and { } count)
                info.Scores.Add(new(from, $"{value:0}", $"out of 100, {Many(count)} rating{(count == 1 ? "" : "s")}", page));
        }
        Score("IGDB players", "rating");
        Score("IGDB critics", "aggregated_rating");
        foreach (var site in Items(game, "websites"))
            if (Web(Text(site, "url")) is { } url)
            {
                var name = (Number(site, "type") ?? Number(site, "category")) == 1 ? "Official site" : SiteName(url);
                if (name is not null && info.Links.All(l => l.Name != name)) info.Links.Add(new(name, url));
            }
        info.Links = [.. info.Links.OrderBy(l => l.Name == "Official site" ? 0 : 1)];
        if (page is not null) info.Sources.Add(new("IGDB", page));
        return info;
    }

    private static readonly (string Host, string Name)[] Sites =
    [
        ("store.steampowered.com", "Steam"), ("epicgames.com", "Epic Games Store"), ("gog.com", "GOG"), ("wikipedia.org", "Wikipedia"), ("youtube.com", "YouTube"),
        ("reddit.com", "Reddit"), ("discord.gg", "Discord"), ("discord.com", "Discord"), ("twitch.tv", "Twitch"), ("fandom.com", "Wiki"),
    ];

    private static string? SiteName(string url) =>
        Sites.FirstOrDefault(s => new Uri(url).Host is var host && (host == s.Host || host.EndsWith("." + s.Host, StringComparison.OrdinalIgnoreCase))).Name;

    public static string? IgdbPicture(JsonElement picture, string size) =>
        Text(picture, "image_id") is { } id && id.All(char.IsAsciiLetterOrDigit) ? $"https://images.igdb.com/igdb/image/upload/{size}/{id}.jpg" : null;

    /// Its number on Steam, so the same game found in both places is shown once.
    public static string? IgdbSteamId(JsonElement game) =>
        Items(game, "external_games").Where(e => (Number(e, "external_game_source") ?? Number(e, "category")) == 1).Select(e => Text(e, "uid")).FirstOrDefault(IsNumber);

    // MARK: GameBrain

    public static GameInfo GameBrain(JsonElement game)
    {
        var page = Web(Text(game, "link")) ?? "https://gamebrain.co/api";
        var info = new GameInfo
        {
            Name = Clean(Text(game, "name")) ?? "", Summary = Plain(Text(game, "short_description")), About = Plain(Text(game, "description")),
            Developers = Clean(Text(game, "developer")) is { } developer ? [developer] : [],
            Genres = [.. Items(game, "genres").Select(g => Clean(Text(g, "name"))).OfType<string>()],
            Shots = [.. Strings(game, "screenshots").Select(s => Shot(s, s)).OfType<GameInfo.Shot>()],
            Sources = [new("GameBrain", page)],
        };
        if (DateTime.TryParse(Text(game, "release_date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) (info.Released, info.Coming) = (Day(day), day > DateTime.UtcNow);
        // The scale isn't documented: a share of 1 is shown out of 100, like the others.
        if (Get(game, "rating") is { ValueKind: JsonValueKind.Object } rating && Number(rating, "mean") is > 0 and <= 100 and { } mean && Number(rating, "count") is > 0 and { } count)
            info.Scores.Add(mean <= 1 ? new("GameBrain", $"{mean * 100:0}", $"out of 100, {Many(count)} rating{(count == 1 ? "" : "s")}", page)
                                      : new("GameBrain", mean.ToString("0.#", CultureInfo.InvariantCulture), $"average of {Many(count)} rating{(count == 1 ? "" : "s")}", page));
        foreach (var store in Items(game, "official_stores"))
            if (Web(Text(store, "url")) is { } url && SiteName(url) is { } name && info.Links.All(l => l.Name != name)) info.Links.Add(new(name, url));
        return info;
    }

    // MARK: Text

    /// HTML as plain text: paragraphs and list items on their own lines, everything else gone.
    public static string? Plain(string? html)
    {
        if (html is null) return null;
        var text = Invisible().Replace(html, "");
        text = White().Replace(text, " ");
        text = Item().Replace(text, "\n• ");
        text = Paragraph().Replace(text, "\n\n");
        text = Break().Replace(text, "\n");
        text = WebUtility.HtmlDecode(Tag().Replace(text, "")).Replace('\u00a0', ' ');
        text = string.Join('\n', text.Split('\n').Select(l => Spaces().Replace(l, " ").Trim()).Where(l => l != "•"));
        text = Points().Replace(Blank().Replace(text, "\n\n"), "$1\n").Trim();
        return text == "" ? null : text;
    }

    private static string? Clean(string? text) => text?.Trim() is { Length: > 0 } clean ? clean : null;

    [GeneratedRegex(@"<(script|style)\b.*?</\1\s*>|<!--.*?-->", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)] private static partial Regex Invisible();
    [GeneratedRegex(@"\s+")] private static partial Regex White();
    [GeneratedRegex(@"<li\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Item();
    [GeneratedRegex(@"</?(p|h[1-6]|ul|ol|div)\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Paragraph();
    [GeneratedRegex(@"<br\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Break();
    [GeneratedRegex(@"<[^>]*>")] private static partial Regex Tag();
    [GeneratedRegex(@"[ \t]+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex Blank();
    /// No empty lines between the points of a list.
    [GeneratedRegex(@"(?m)^(• .*)\n{2,}(?=• )")] private static partial Regex Points();
    [GeneratedRegex(@"^(minimum|recommended)\s*:?$", RegexOptions.IgnoreCase)] private static partial Regex Heading();

    // MARK: JSON

    /// Only addresses a browser opens.
    public static string? Web(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.UserInfo == "" ? uri.AbsoluteUri : null;

    private static GameInfo.Shot? Shot(string? small, string? large) =>
        small is not null && large is not null && ArtworkSources.Allowed(small) && ArtworkSources.Allowed(large) ? new(small, large) : null;

    public static bool IsNumber(string? id) => id is { Length: > 0 and <= 12 } && id.All(char.IsAsciiDigit);
    public static JsonElement Get(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var value) ? value : default;
    public static string? Text(JsonElement e, string key) => Get(e, key) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } text ? text : null;
    public static double? Number(JsonElement e, string key) => Get(e, key) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var n) ? n : null;
    public static List<JsonElement> Items(JsonElement e, string key) => Get(e, key) is { ValueKind: JsonValueKind.Array } list ? [.. list.EnumerateArray()] : [];
    private static List<string> Strings(JsonElement e, string key) =>
        [.. Items(e, key).Where(i => i.ValueKind == JsonValueKind.String).Select(i => Clean(i.GetString())).OfType<string>()];
    public static string? Id(JsonElement e) => Number(e, "id") is > 0 and { } id ? id.ToString("0", CultureInfo.InvariantCulture) : null;
    public static DateTime? Unix(JsonElement e, string key) => Number(e, key) is > -2e9 and < 1e10 and { } s ? DateTime.UnixEpoch.AddSeconds(s) : null;
}
