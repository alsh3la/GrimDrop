using System.Text;
using System.Text.RegularExpressions;

namespace Drop;

/// "/watch roses and sins 48": finds a show on the websites the person trusts, all at once, then on the rest of the internet, and lists what was found.
/// Nothing is opened before a number is chosen, and no AI is in it, so no step is left out and it takes seconds.
public sealed partial class AskShow(Internet web)
{
    public sealed record Site(string Name, string Url);
    public sealed record Found(string Site, string Title, string Url, bool Trusted);
    /// What was asked for: the name, and the episode and season, 0 when not said.
    public sealed record Wish(string Name, int Season, int Episode);

    public const int MostSites = 10;
    private const int MostOfOne = 6, MostOfWeb = 6;
    /// How long one website may take. A slow one doesn't hold up the others.
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(8);

    /// What the next message may answer: "" nothing, "name", "number" or "again" (none of them was right).
    public string Waits { get; private set; } = "";
    public IReadOnlyList<Found> List { get; private set; } = [];
    public const string Ask = "Which show are you looking for? Write its name, and the episode if you want one, such as *name 48*.";
    private const string Choose = "**Which number do you want to open?** Write the number, or “none”.";

    public void Forget() => (Waits, List) = ("", []);

    /// Is this message an answer to the list, or to what was asked? `right` says that nothing else was said in between.
    public bool Answers(string text, bool right)
    {
        if (Waits == "" || text.StartsWith('/')) return false;
        if (right && Waits is "name" or "again" && text.Length <= 80 && !text.Contains('\n') && !text.Contains('?') && !text.Contains('؟')) return right;
        return Waits == "number" && (Number(text) is not null ? right || Number(text) <= List.Count && !Bare().IsMatch(text.Trim()) : right && None().IsMatch(text.Trim()));
    }

    /// "2", "number 2", "open 2", "the second one".
    public static int? Number(string text)
    {
        var t = Digits(text).Trim().TrimEnd('.', '!', ' ');
        return Chosen().Match(t) is { Success: true } m ? int.Parse(m.Groups[1].Value) : AskQuick.Nth(t);
    }

    public static bool Stops(string text) => None().IsMatch(text.Trim());

    public string Nothing() { Waits = "again"; return "OK, nothing was opened. Write another name to search again, or “stop”."; }
    /// A list that came from somewhere else.
    public string Offer(IReadOnlyList<Found> all) { (List, Waits) = (all, "number"); return $"{Written(all)}\n\n{Choose}"; }
    public string AskName() { Waits = "name"; return Ask; }

    /// What is wrong with a page that was chosen, in words; null when it loads, or refuses only programs.
    public async Task<string?> ProblemAsync(Found f, CancellationToken ct)
    {
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
        soon.CancelAfter(TimeSpan.FromSeconds(5));
        try { return await web.StatusAsync(f.Url, soon.Token) is var code && code is (404 or 410 or 502 or 503 or 504) ? $"That page doesn't load now (error {code})." : null; }
        catch (HttpRequestException) { return "That website doesn't answer."; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }      // slow isn't broken: the browser may wait longer
    }

    // MARK: Searching

    /// Finds the show. `show` gets the list each time more is known.
    public async Task<string> FindAsync(string text, IReadOnlyList<Site> trusted, Action<string> show, CancellationToken ct)
    {
        var wish = Read(text);
        var all = await LookAsync(wish, trusted, show, ct);
        if (all.Count == 0 && Other(wish.Name) is { } other) all = await LookAsync(wish with { Name = other }, trusted, show, ct);
        List = all;
        Waits = all.Count > 0 ? "number" : "again";
        return all.Count > 0 ? $"{Written(all)}\n\n{Choose}" : $"Nothing was found for “{Said(wish)}”, also with another spelling. Write the name another way to search again, or “stop”.";
    }

    private async Task<List<Found>> LookAsync(Wish wish, IReadOnlyList<Site> trusted, Action<string> show, CancellationToken ct)
    {
        var words = wish.Episode > 0 ? $"{wish.Name} {wish.Episode}" : wish.Name;
        var parts = new List<Found>[trusted.Count + 1];
        var gate = new Lock();
        async Task Part(int at, Func<CancellationToken, Task<List<Found>>> look)
        {
            List<Found> some = [];
            using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
            soon.CancelAfter(Patience);
            try { some = await look(soon.Token); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Log.Quiet(ex); }
            lock (gate)
            {
                parts[at] = some;
                var far = Merge(parts.Select(p => p ?? []), trusted);
                // The order of the websites is the person's, so a number may still move until all are there.
                if (parts.Any(p => p is null)) show($"{(far.Count > 0 ? Written(far) + "\n\n" : "")}*Still searching: {string.Join(", ", parts.Select((p, i) => p is null ? i < trusted.Count ? trusted[i].Name : "the internet" : "").Where(n => n != ""))}…*");
            }
        }
        async Task<List<Found>> Inside(Site s, CancellationToken soon)
        {
            List<Found> Mine(List<Internet.Hit> hits) => [.. hits.Where(h => Fits(wish, h.Title)).Select(h => new Found(s.Name, h.Title, h.Url, true)).OrderByDescending(f => Episode(f.Title)).Take(MostOfOne)];
            var some = Mine(await web.InsideAsync(s.Url, words, soon));
            return some.Count > 0 || words == wish.Name ? some : Mine(await web.InsideAsync(s.Url, wish.Name, soon));
        }
        async Task<List<Found>> Web(CancellationToken soon)
        {
            var arabic = wish.Name.Any(c => c is >= '\u0600' and <= '\u06ff');
            var asked = $"{(arabic ? "مسلسل " : "")}{wish.Name}{(wish.Season > 0 ? arabic ? $" الموسم {wish.Season}" : $" season {wish.Season}" : "")}{(wish.Episode > 0 ? arabic ? $" الحلقة {wish.Episode}" : $" episode {wish.Episode}" : arabic ? "" : " series")}";
            return [.. (await web.SearchAsync(asked, soon)).Where(h => Fits(wish, h.Title)).Select(h => new Found(Host(h.Url), h.Title, h.Url, false)).Take(MostOfWeb)];
        }
        await Task.WhenAll([.. trusted.Select((s, i) => Part(i, c => Inside(s, c))), Part(trusted.Count, Web)]);
        return Merge(parts, trusted);
    }

    /// One list, the trusted ones first in their order, each page once.
    private static List<Found> Merge(IEnumerable<List<Found>> parts, IReadOnlyList<Site> trusted) =>
        [.. parts.SelectMany(p => p).Select(f => !f.Trusted && trusted.FirstOrDefault(s => Host(s.Url) == Host(f.Url)) is { } known ? f with { Trusted = true, Site = known.Name } : f)
            .DistinctBy(f => Uri.UnescapeDataString(Host(f.Url) + new Uri(f.Url).PathAndQuery).TrimEnd('/').ToLowerInvariant()).OrderByDescending(f => f.Trusted)];

    public static string Written(IReadOnlyList<Found> all) => string.Join("\n", all.Select((f, i) =>
        $"{i + 1}. {(f.Trusted ? "**[TRUSTED]** " : "")}{Clean(f.Site)} | [{Clean(f.Title)}]({Safe(f.Url)}) | {Short(f.Url)}"));

    private static string Safe(string url) => url.Replace("(", "%28").Replace(")", "%29");
    /// The one of the list that an address in it stands for.
    public Found? Of(string url) => List.FirstOrDefault(f => Safe(f.Url) == url);

    private static string Clean(string s) => Spaces().Replace(s.Replace('[', '(').Replace(']', ')').Replace('|', '-').Replace("*", "").Replace("`", ""), " ").Trim();
    private static string Short(string url)
    {
        var s = Clean(Uri.UnescapeDataString(Host(url) + new Uri(url).PathAndQuery).TrimEnd('/')).Replace("_", "\\_");
        return s.Length > 70 ? s[..70] + "…" : s;
    }
    private static string Host(string url) => new Uri(url).Host is var h && h.StartsWith("www.") ? h[4..] : new Uri(url).Host;
    private static string Said(Wish w) => w.Name + (w.Season > 0 ? $", season {w.Season}" : "") + (w.Episode > 0 ? $", episode {w.Episode}" : "");

    // MARK: Words

    /// "ورود وذنوب الحلقة 48", "Roses and Sins S1E48" or "roses and sins 48".
    public static Wish Read(string text)
    {
        var s = Spaces().Replace(Digits(text).Trim(' ', '"', '“', '”', '.', '،', ','), " ");
        var (season, episode) = (0, 0);
        string Take(Regex what, string from, Action<Match> with) { if (what.Match(from) is not { Success: true } m) return from; with(m); return from.Remove(m.Index, m.Length).Insert(m.Index, " "); }
        s = Take(Both(), s, m => (season, episode) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)));
        s = Take(Season(), s, m => season = int.Parse(m.Groups[1].Value));
        s = Take(Part(), s, m => episode = int.Parse(m.Groups[1].Value));
        // A number at the end is the episode, but "1899" alone is a name.
        if (episode == 0 && Last().Match(s.Trim()) is { Success: true } n) (s, episode) = (n.Groups[1].Value, int.Parse(n.Groups[2].Value));
        var name = Spaces().Replace(Kind().Replace(s, " "), " ").Trim(' ', ',', '،', '-');
        return new(name == "" ? Spaces().Replace(s, " ").Trim() : name, season, episode);
    }

    /// The episode in a title, or 0.
    public static int Episode(string title) => Both().Match(Digits(title)) is { Success: true } b ? int.Parse(b.Groups[2].Value) : Part().Match(Digits(title)) is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;

    /// Is a page about this show, and not about another episode?
    public static bool Fits(Wish wish, string title)
    {
        var has = Stems(title);
        var want = Stems(wish.Name);
        if (want.Count == 0 || want.Count(has.Contains) < (want.Count <= 3 ? want.Count : want.Count - 1)) return false;
        if (wish.Season > 0 && Season().Match(Digits(title)) is { Success: true } s && int.Parse(s.Groups[1].Value) != wish.Season) return false;
        return wish.Episode == 0 || Episode(title) is var e && (e == 0 || e == wish.Episode);
    }

    /// Words without what is written in different ways: "و ذنوب" and "وذنوب", "Gönül" and "Gonul".
    private static HashSet<string> Stems(string text) => [.. Text.Words(Kind().Replace(Latin(text), " ")).Select(w => w.Length > 3 && w[0] == 'و' ? w[1..] : w).Select(w => w.Length > 4 && w.StartsWith("ال") ? w[2..] : w)];

    private static string Latin(string s) => string.Concat(s.Normalize(NormalizationForm.FormD).Where(c => c is < '\u0300' or > '\u036f')).Normalize(NormalizationForm.FormC).Replace('ı', 'i').Replace('İ', 'I');

    /// The same name spelled another way, for one more try; null when there is none.
    public static string? Other(string name)
    {
        var s = Latin(name).Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace(" و ", " و");
        if (s == name) s = s.Any(c => c == 'ة') ? s.Replace('ة', 'ه') : TheHa().Replace(s, "ة");
        if (s == name) s = s.Contains('-') ? s.Replace('-', ' ') : s.Contains('\'') ? s.Replace("'", "") : s;
        return s == name ? null : s;
    }

    private static string Digits(string s) => string.Concat(s.Select(c => c is >= '٠' and <= '٩' ? (char)('0' + c - '٠') : c));

    // MARK: The person's websites

    /// One website on each line, with or without a name: "Name: Qrmzi URL: https://www.qrmzi.tv/", "qrmzi.tv". Empty lines and what isn't one are left out.
    public static List<Site> Sites(string text) =>
        [.. text.Split('\n').SelectMany(line =>
        {
            var at = AskChat.Addresses(line);
            var name = Clean(Labels().Replace(Address().Replace(line, " "), " ")).Trim(' ', ':', '-', ',', '|');
            return at.Select(u => new Site(at.Count == 1 && name.Length is > 0 and <= 40 ? name : Titled(u), new Uri(u).GetLeftPart(UriPartial.Authority) + "/"));
        }).DistinctBy(s => Host(s.Url)).Take(MostSites)];
    private static string Titled(string url) => Host(url).Split('.')[0] is { Length: > 0 } n ? char.ToUpperInvariant(n[0]) + n[1..] : url;
    public static string Lines(IEnumerable<Site> sites) => string.Join("\n", sites.Select(s => $"{s.Name} {s.Url}"));

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\bs(?:eason)?\s*(\d{1,2})\s*[,-]?\s*e(?:p(?:isode)?)?\s*(\d{1,4})\b", RegexOptions.IgnoreCase)] private static partial Regex Both();
    [GeneratedRegex(@"(?:\bseason|الموسم|موسم)\s*(\d{1,2})\b", RegexOptions.IgnoreCase)] private static partial Regex Season();
    [GeneratedRegex(@"(?:\bepisodes?|\bep\.?|الحلق[ةه]|حلق[ةه]|\bb[oö]l[uü]m)\s*(?:رقم |number |#)?\s*(\d{1,4})\b", RegexOptions.IgnoreCase)] private static partial Regex Part();
    [GeneratedRegex(@"^(.*\p{L}.*?)\s+(\d{1,3})$")] private static partial Regex Last();
    [GeneratedRegex(@"(?<!\p{L})(?:مسلسل|المسلسل|الحلق[ةه]|حلق[ةه]|مترجم[ةه]?|التركي|تركي|the turkish (?:show|series)|turkish (?:tv )?(?:show|series)|tv (?:show|series)|series|episode|bölüm|dizi)(?!\p{L})", RegexOptions.IgnoreCase)] private static partial Regex Kind();
    [GeneratedRegex(@"ه(?!\p{L})")] private static partial Regex TheHa();
    [GeneratedRegex(@"^(?:(?:open |choose |play )?(?:number |no\.? ?|# ?|link )?|(?:افتح |شغل )?(?:لي )?(?:رقم |الرابط )?)(\d{1,2})$", RegexOptions.IgnoreCase)] private static partial Regex Chosen();
    [GeneratedRegex(@"^[\d٠-٩]+$")] private static partial Regex Bare();
    [GeneratedRegex(@"^(?:none|none of (?:them|these)|no|nope|nothing|stop|cancel|لا|ولا واحد|ولا شي|لا شيء|وقف|خلاص)[.!]?$", RegexOptions.IgnoreCase)] private static partial Regex None();
    [GeneratedRegex(@"https?://\S+|(?<!\S)[\w-]+(?:\.[\w-]+)+(?:/\S*)?")] private static partial Regex Address();
    [GeneratedRegex(@"\b(?:name|url|website|site)\s*:|^\s*(?:\d+[.)]|[-*•])", RegexOptions.IgnoreCase)] private static partial Regex Labels();
}
