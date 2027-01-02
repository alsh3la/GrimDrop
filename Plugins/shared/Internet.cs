using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Drop;

/// The add-ons' way to the internet: a search without an account or a key (DuckDuckGo's plain page, Wikipedia when that doesn't answer), and reading pages as text.
/// Only the search words and the addresses of the pages leave this PC. It never opens an address inside the home network, whatever a page says.
public sealed partial class Internet : IDisposable
{
    public sealed record Hit(string Title, string Url, string About);

    private const int MostBytes = 2_000_000;
    private readonly HttpClient _http;

    /// For tests: where the search is, and whether addresses of this PC count as the internet.
    public string Search { get; init; } = "https://html.duckduckgo.com/html/";
    public string Wikipedia { get; init; } = "https://{0}.wikipedia.org";
    public bool AllowPrivate { get; init; }

    public Internet()
    {
        _http = new HttpClient(Handler(5, () => AllowPrivate)) { Timeout = TimeSpan.FromSeconds(12) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Grim");
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en,ar;q=0.8");
    }

    public const string NotOutside = "That address isn't on the internet.";
    /// A way out that never leads into the home network.
    public static SocketsHttpHandler Handler(int redirects, Func<bool>? allowPrivate = null) => new()
    {
        AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = redirects > 0, MaxAutomaticRedirections = Math.Max(1, redirects), UseCookies = false, UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(6), ConnectCallback = (to, ct) => ConnectAsync(to, allowPrivate?.Invoke() ?? false, ct),
    };

    /// Looks at the address itself, after the name was looked up, so a name that points into the home network is refused too. Redirects come by here as well.
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext to, bool allowPrivate, CancellationToken ct)
    {
        var all = await Dns.GetHostAddressesAsync(to.DnsEndPoint.Host, ct);
        var good = all.Where(a => allowPrivate || IsPublic(a)).ToArray();
        if (good.Length == 0) throw new HttpRequestException(NotOutside);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { await socket.ConnectAsync(good, to.DnsEndPoint.Port, ct); return new NetworkStream(socket, ownsSocket: true); }
        catch { socket.Dispose(); throw; }
    }

    public static bool IsPublic(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a) || a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6UniqueLocal || a.IsIPv6Multicast || a.Equals(IPAddress.IPv6Any)) return false;
        var b = a.GetAddressBytes();
        if (b.Length == 16) return !(b[0] == 0 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b);      // IPv4 inside IPv6
        return !(b[0] is 0 or 10 or 127 or >= 224 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and < 128));
    }

    // MARK: Searching

    /// since: pages of the past month (m) or year (y) first, and older ones when there are none.
    public async Task<List<Hit>> SearchAsync(string words, CancellationToken ct, string since = "")
    {
        try
        {
            using var answer = await _http.PostAsync(Search, new FormUrlEncodedContent(since != "" ? [new("q", words), new("df", since)] : [new("q", words)]), ct);
            if (answer.StatusCode == HttpStatusCode.OK && Hits(await TextAsync(answer, ct)) is var hits)
            {
                if (hits.Count > 0) return hits;
                if (since != "") return await SearchAsync(words, ct, since == "m" ? "y" : "");
            }
            Log.Warn("ask", $"The search didn't answer ({(int)answer.StatusCode}), so Wikipedia is asked");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { Log.Warn("ask", $"The search failed ({ex.GetType().Name}), so Wikipedia is asked"); }
        return await WikipediaAsync(words, ct);
    }

    /// The number a page answers with, such as 200 or 404. Only its beginning is fetched.
    public async Task<int> StatusAsync(string url, CancellationToken ct)
    {
        using var answer = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        return (int)answer.StatusCode;
    }

    /// Articles inside one website, the best first: its own search (WordPress answers that plainly), its results page, and then the search engine for that site only.
    /// Without words: its newest articles.
    public async Task<List<Hit>> InsideAsync(string site, string words, CancellationToken ct)
    {
        var root = new Uri(site).GetLeftPart(UriPartial.Authority);
        var host = Bare(new Uri(site).Host);
        var want = Stems(words);
        bool Mine(Hit h) => Uri.TryCreate(h.Url, UriKind.Absolute, out var u) && Bare(u.Host) == host && u.PathAndQuery.Length > 1;
        List<Hit> Best(IEnumerable<Hit> all) => [.. all.Where(Mine).DistinctBy(h => h.Url).OrderByDescending(h => Stems(h.Title).Count(want.Contains)).Take(6)];
        async Task<string> Get(string path)
        {
            try
            {
                using var answer = await _http.GetAsync(root + path, HttpCompletionOption.ResponseHeadersRead, ct);
                return answer.IsSuccessStatusCode ? await TextAsync(answer, ct) : "";
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Log.Quiet(ex); return ""; }
        }
        async Task<List<Hit>> Plainly(string q)
        {
            var told = await Get(q == "" ? "/wp-json/wp/v2/posts?per_page=6&_fields=link,title" : $"/wp-json/wp/v2/search?per_page=10&search={Uri.EscapeDataString(q)}");
            try
            {
                return told.StartsWith('[') ? [.. JsonNode.Parse(told)!.AsArray().OfType<JsonObject>().Select(p =>
                    new Hit(Plain((p["title"] is JsonObject t ? t["rendered"] : p["title"])?.ToString() ?? ""), (p["url"] ?? p["link"])?.ToString() ?? "", "")).Where(h => h.Title.Length > 0)] : [];
            }
            catch (System.Text.Json.JsonException) { return []; }
        }
        if (await Plainly(words) is { Count: > 0 } plain) return Best(plain);
        if (words == "") return [];
        if (Links(await Get($"/?s={Uri.EscapeDataString(words)}"), new Uri(root + "/?s=")).Where(h => Stems(h.Title).Overlaps(want)).ToList() is { Count: > 0 } shown && Best(shown) is { Count: > 0 } best) return best;
        try { if (Best(await SearchAsync($"site:{host} {words}", ct)) is { Count: > 0 } found) return found; }
        catch (Exception ex) when (!ct.IsCancellationRequested) { Log.Quiet(ex); }
        // All the words together were too much for it.
        return words.Split(' ').MaxBy(w => w.Length) is { Length: > 2 } one && one != words ? Best(await Plainly(one)) : [];
    }
    private static string Bare(string host) => host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..].ToLowerInvariant() : host.ToLowerInvariant();
    /// The beginnings of words, so "phone" finds "phones".
    private static HashSet<string> Stems(string text) => [.. Text.Words(text).Select(w => w.Length > 4 ? w[..4] : w)];

    private async Task<List<Hit>> WikipediaAsync(string words, CancellationToken ct)
    {
        var site = string.Format(Wikipedia, ArabicLetters().IsMatch(words) ? "ar" : "en");
        using var answer = await _http.GetAsync($"{site}/w/api.php?action=query&list=search&format=json&srlimit=5&srsearch={Uri.EscapeDataString(words)}", ct);
        answer.EnsureSuccessStatusCode();
        return [.. (JsonNode.Parse(await TextAsync(answer, ct))?["query"]?["search"] as JsonArray ?? []).OfType<JsonObject>().Select(p =>
            new Hit($"{p["title"]} (Wikipedia)", $"{site}/wiki/{Uri.EscapeDataString(p["title"]!.ToString().Replace(' ', '_'))}", Plain(p["snippet"]?.ToString() ?? "")))];
    }

    public static List<Hit> Hits(string html)
    {
        var hits = new List<Hit>();
        var links = ResultLink().Matches(html);
        for (var i = 0; i < links.Count && hits.Count < 6; i++)
        {
            var url = WebUtility.HtmlDecode(links[i].Groups["url"].Value);
            if (url.StartsWith("//")) url = "https:" + url;
            if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.AbsolutePath == "/l/" && Regex.Match(u.Query, @"[?&]uddg=([^&]+)") is { Success: true } inside) url = Uri.UnescapeDataString(inside.Groups[1].Value);
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Scheme is not ("http" or "https") || u.AbsolutePath.EndsWith("/y.js") || hits.Any(h => h.Url == url)) continue;      // y.js: an advertisement
            var until = i + 1 < links.Count ? links[i + 1].Index : html.Length;
            var about = ResultAbout().Match(html, links[i].Index, until - links[i].Index);
            hits.Add(new(Plain(links[i].Groups["title"].Value), url, about.Success ? Plain(about.Groups[1].Value) : ""));
        }
        return hits;
    }

    // MARK: Reading

    /// What a page says, as plain text: the parts that have to do with `about` when it's longer than `most`.
    public async Task<(string Title, string Text)> ReadAsync(string url, string about, int most, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) throw new HttpRequestException("That isn't a web address.");
        using var answer = await _http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, ct);
        answer.EnsureSuccessStatusCode();
        var kind = answer.Content.Headers.ContentType?.MediaType ?? "text/html";
        if (!kind.StartsWith("text/") && !kind.Contains("json") && !kind.Contains("xml")) throw new HttpRequestException("That page isn't text.");
        var page = await TextAsync(answer, ct);
        var title = Regex.Match(page, "<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(1)) is { Success: true } t ? Plain(t.Groups[1].Value) : u.Host;
        return (title, (Dated(page) is { } day ? $"(This page is from {day})\n" : "") + Best(kind.Contains("html") ? Article(page) : page, about, most));
    }

    /// The links of a page with their words, in its order: an address once, with the longest words it has. Not menus that only jump inside the page.
    public async Task<List<Hit>> LinksAsync(string url, CancellationToken ct)
    {
        using var answer = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        answer.EnsureSuccessStatusCode();
        return Links(await TextAsync(answer, ct), answer.RequestMessage?.RequestUri ?? new Uri(url));
    }

    public static List<Hit> Links(string html, Uri page)
    {
        if (PageBase().Match(html) is { Success: true } b && Uri.TryCreate(page, WebUtility.HtmlDecode(b.Groups[1].Value), out var other)) page = other;
        var (all, at) = (new List<Hit>(), new Dictionary<string, int>());
        foreach (Match m in PageLink().Matches(Hidden().Replace(html, " ")))
        {
            var (head, inside) = (m.Groups["head"].Value, m.Groups["in"].Value);
            if (LinkTo().Match(head) is not { Success: true } to || !Uri.TryCreate(page, WebUtility.HtmlDecode(to.Groups[1].Value.Trim('"', '\'', ' ')), out var u) || u.Scheme is not ("http" or "https")) continue;
            var words = Plain(inside);
            if (words.Length < 2 && LinkTitle().Match(head) is { Success: true } t) words = Plain(t.Groups[1].Value);
            if (words.Length < 2 && LinkTitle().Match(inside) is { Success: true } alt) words = Plain(alt.Groups[1].Value);
            if (words.Length < 2) continue;
            if (words.Length > 140) words = words[..140] + "…";
            var key = u.GetLeftPart(UriPartial.Query);
            if (key == page.GetLeftPart(UriPartial.Query)) continue;
            if (!at.TryGetValue(key, out var i)) { at[key] = all.Count; all.Add(new(words, key, "")); }
            else if (words.Length > all[i].Title.Length) all[i] = all[i] with { Title = words };
        }
        return all;
    }
    [GeneratedRegex(@"<a\s(?<head>[^>]{1,4000})>(?<in>.{0,6000}?)</a\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 4000)] private static partial Regex PageLink();
    [GeneratedRegex(@"(?:^|\s)href\s*=\s*(""[^""]*""|'[^']*'|[^\s""'>]+)", RegexOptions.IgnoreCase)] private static partial Regex LinkTo();
    [GeneratedRegex(@"(?:^|\s)(?:title|aria-label|alt)\s*=\s*[""']([^""'>]{2,300})[""']", RegexOptions.IgnoreCase)] private static partial Regex LinkTitle();
    [GeneratedRegex(@"<base\s[^>]*?href\s*=\s*[""']([^""'>]+)", RegexOptions.IgnoreCase)] private static partial Regex PageBase();
    [GeneratedRegex(@"<(script|style|noscript)\b.*?</\1\s*>|<!--.*?-->", RegexOptions.IgnoreCase | RegexOptions.Singleline, 4000)] private static partial Regex Hidden();

    /// The newest day that a page gives for itself, where search engines look for it.
    public static string? Dated(string html) => PageDay().Matches(html).Select(m => m.Groups[1].Value).Where(d => DateTime.TryParseExact(d, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var at) && at < DateTime.Now.AddDays(2)).Max();

    private static async Task<string> TextAsync(HttpResponseMessage answer, CancellationToken ct)
    {
        await using var from = await answer.Content.ReadAsStreamAsync(ct);
        var all = new MemoryStream();
        var buffer = new byte[1 << 16];
        for (int n; all.Length < MostBytes && (n = await from.ReadAsync(buffer, ct)) > 0;) all.Write(buffer, 0, n);
        var encoding = Encoding.UTF8;
        try { if (answer.Content.Headers.ContentType?.CharSet is { Length: > 0 } set) encoding = Encoding.GetEncoding(set.Trim('"')); } catch (ArgumentException) { }
        return encoding.GetString(all.GetBuffer(), 0, (int)all.Length);
    }

    /// The words of a page, a paragraph on each line, without menus and scripts.
    public static string Article(string html)
    {
        var s = Left().Replace(html, " ");
        s = Breaks().Replace(s, "\n");
        s = WebUtility.HtmlDecode(Tags().Replace(s, ""));
        return string.Join('\n', s.Split('\n').Select(l => Spaces().Replace(l, " ").Trim()).Where(l => l.Length > 1));
    }

    /// The paragraphs that share the most words with the question, in the order they were.
    public static string Best(string text, string about, int most)
    {
        if (text.Length <= most) return text;
        var words = Text.Words(about).ToHashSet();
        var parts = text.Split('\n').Select((p, i) => (Text: p.Length > 900 ? p[..900] + "…" : p, At: i)).ToList();
        var scored = parts.Select(p => (p.Text, p.At, Score: Text.Words(p.Text).Distinct().Count(words.Contains) * 10 + (p.Text.Length > 80 ? 4 : 0) + (p.At < 12 ? 2 : 0))).OrderByDescending(p => p.Score).ThenBy(p => p.At);
        var (kept, size) = (new List<(string Text, int At)>(), 0);
        foreach (var p in scored)
        {
            if (size + p.Text.Length + 1 > most) continue;
            kept.Add((p.Text, p.At));
            size += p.Text.Length + 1;
        }
        return string.Join('\n', kept.OrderBy(p => p.At).Select(p => p.Text));
    }

    private static string Plain(string html) => Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(html, "")), " ").Trim();

    [GeneratedRegex("""<a\b[^>]*class="result__a"[^>]*href="(?<url>[^"]+)"[^>]*>(?<title>.*?)</a>""", RegexOptions.Singleline)] private static partial Regex ResultLink();
    [GeneratedRegex("""class="result__snippet"[^>]*>(.*?)</(?:a|div|td)>""", RegexOptions.Singleline)] private static partial Regex ResultAbout();
    [GeneratedRegex(@"<!--.*?-->|<(script|style|noscript|svg|nav|header|footer|aside|form|iframe|template|title)\b.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)] private static partial Regex Left();
    [GeneratedRegex(@"</?(p|div|br|li|ul|ol|h[1-6]|tr|table|section|article|pre|blockquote|dd|dt)\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Breaks();
    [GeneratedRegex("""(?:article:(?:published|modified)_time|date(?:Published|Modified))["'][^>{}]{0,40}?["'](20\d\d-\d\d-\d\d)""")] private static partial Regex PageDay();
    [GeneratedRegex(@"<[^>]*>")] private static partial Regex Tags();
    [GeneratedRegex(@"[^\S\n]+|\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"[؀-ۿ]")] private static partial Regex ArabicLetters();

    public void Dispose() => _http.Dispose();
}
