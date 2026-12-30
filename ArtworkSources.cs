using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Drop;

/// The kinds of picture a game has.
public static class ArtKind
{
    public const string Cover = "cover", Banner = "banner", Background = "background", Logo = "logo";
    public static readonly string[] All = [Cover, Banner, Background, Logo];
}

/// A picture that can be used: where it's from (a web address, or a file Steam saved) and who made it.
public sealed record ArtImage(string Kind, string Source, string Url, string? Thumb = null, string? Title = null, string? Author = null);

/// What SteamGridDB answers to a wrong or withdrawn key.
public sealed class ArtKeyException() : Exception("SteamGridDB doesn't accept this key.");

/// Looks for game pictures: files Steam saved on this PC, Steam's store service (no key), and SteamGridDB (each person's own key).
/// Pictures are only fetched from those services' own addresses. No Windows code, so tests/games runs it against a stand-in.
public sealed partial class ArtworkSources(HttpClient http, Func<string?> gridKey)
{
    public const string Steam = "steam", Grid = "steamgriddb", Own = "own";
    private const string SteamFiles = "https://shared.fastly.steamstatic.com/store_item_assets/";
    private const string GridApi = "https://www.steamgriddb.com/api/v2/";
    private const int MaxPicture = 25 * 1024 * 1024, MaxAnswer = 8 * 1024 * 1024, Batch = 50;

    public static HttpClient NewClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(30) };

    public bool HasKey => gridKey() is { Length: > 0 };

    // MARK: Saved by Steam

    private static readonly (string Kind, string[] Names)[] SteamNames =
    [
        (ArtKind.Cover, ["library_600x900", "library_capsule"]),
        (ArtKind.Banner, ["library_header", "header"]),
        (ArtKind.Background, ["library_hero"]),
        (ArtKind.Logo, ["logo"]),
    ];

    /// Steam keeps them in appcache\librarycache\<app id>\, some one folder deeper, some with a language at the end.
    public static List<ArtImage> Saved(string steam, string appId)
    {
        var found = new List<ArtImage>();
        if (!appId.All(char.IsAsciiDigit)) return found;
        try
        {
            var folder = Path.Combine(steam, "appcache", "librarycache", appId);
            if (!Directory.Exists(folder)) return found;
            var files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1 })
                                 .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".jpg" or ".png").ToList();
            string? Newest(Func<string, bool> name) =>
                files.Where(f => name(Path.GetFileNameWithoutExtension(f).ToLowerInvariant())).MaxBy(File.GetLastWriteTimeUtc);
            foreach (var (kind, names) in SteamNames)
                foreach (var name in names)
                    if ((Newest(n => n == name) ?? Newest(n => n == name + "_english")
                         ?? Newest(n => n.StartsWith(name + "_") && !n.EndsWith("_blur") && !n.Contains("_blur_") && !n.EndsWith("_2x"))) is { } file)
                    {
                        found.Add(new(kind, Steam, file));
                        break;
                    }
        }
        catch (Exception ex) { Log.Quiet(ex); }
        return found;
    }

    // MARK: Steam's store

    public sealed record StoreItem(string Id, string Name, bool Software, List<ArtImage> Images, string? Year = null, string? Studio = null);

    /// Names and pictures by Steam app id. Ids Steam doesn't know are left out.
    public async Task<List<StoreItem>> StoreAsync(IEnumerable<string> appIds, CancellationToken ct = default)
    {
        var items = new List<StoreItem>();
        foreach (var ids in appIds.Where(id => uint.TryParse(id, out _)).Distinct().Chunk(Batch))
        {
            var input = JsonSerializer.Serialize(new
            {
                ids = ids.Select(id => new { appid = uint.Parse(id, CultureInfo.InvariantCulture) }),
                context = new { language = "english", country_code = "US" },
                data_request = new { include_assets = true, include_release = true, include_basic_info = true },
            });
            using var json = await GetJsonAsync("https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(input), null, ct);
            if (json is null || !Object(json.RootElement, "response", out var response) || !Array(response, "store_items", out var list)) continue;
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || Number(item, "success") != 1 || Number(item, "appid") is not { } id) continue;
                var name = Text(item, "name") ?? "";
                var year = Object(item, "release", out var release) && Number(release, "steam_release_date") is > 0 and < 32503680000 and { } day
                    ? DateTimeOffset.FromUnixTimeSeconds(day).Year.ToString(CultureInfo.InvariantCulture) : null;
                var studio = Object(item, "basic_info", out var basic) && Array(basic, "developers", out var makers) ? makers.EnumerateArray().Select(m => Text(m, "name")).FirstOrDefault(n => n is not null) : null;
                items.Add(new(id.ToString(CultureInfo.InvariantCulture), name, Number(item, "type") == 6, StoreImages(item, id, name), year, studio));
            }
        }
        return items;
    }

    private static List<ArtImage> StoreImages(JsonElement item, long id, string title)
    {
        var images = new List<ArtImage>();
        if (Object(item, "assets", out var assets) && Text(assets, "asset_url_format") is { } format && format.Contains("${FILENAME}"))
        {
            string? Url(string key) => Text(assets, key) is { } file ? SteamFiles + format.Replace("${FILENAME}", file) : null;
            void Add(string kind, string small, string? large)
            {
                if (((large is null ? null : Url(large)) ?? Url(small)) is { } url) images.Add(new(kind, Steam, url, Url(small), title));
            }
            Add(ArtKind.Cover, "library_capsule", "library_capsule_2x");
            Add(ArtKind.Banner, "header", "header_2x");
            Add(ArtKind.Background, "library_hero", null);
        }
        // The answer has no logo. Older games have one at this address; for the others it isn't there.
        if (images.Count > 0) images.Add(new(ArtKind.Logo, Steam, $"{SteamFiles}steam/apps/{id}/logo.png", null, title));
        return images;
    }

    public async Task<List<(string Id, string Name)>> SearchStoreAsync(string name, CancellationToken ct = default)
    {
        var found = new List<(string, string)>();
        using var json = await GetJsonAsync($"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(Short(name))}&l=english&cc=US", null, ct);
        if (json is not null && Array(json.RootElement, "items", out var items))
            foreach (var item in items.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object && Text(item, "type") == "app" && Number(item, "id") is { } id && Text(item, "name") is { } title)
                    found.Add((id.ToString(CultureInfo.InvariantCulture), title));
        return found;
    }

    // MARK: SteamGridDB

    /// Whether the key works.
    public async Task CheckKeyAsync(CancellationToken ct = default) => (await GetJsonAsync(GridApi + "search/autocomplete/portal", GridKey(), ct))?.Dispose();

    public async Task<List<(string Id, string Name)>> SearchGridAsync(string name, CancellationToken ct = default)
    {
        var found = new List<(string, string)>();
        using var json = await GetJsonAsync(GridApi + "search/autocomplete/" + Uri.EscapeDataString(Short(name)), GridKey(), ct);
        if (json is not null && Array(json.RootElement, "data", out var items))
            foreach (var item in items.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object && Number(item, "id") is { } id && Text(item, "name") is { } title)
                    found.Add((id.ToString(CultureInfo.InvariantCulture), title));
        return found;
    }

    /// `game` is "steam/620" or "game/1234". Best rated first, without adult, joke or flashing pictures.
    public async Task<List<ArtImage>> GridAsync(string game, string kind, string? title, CancellationToken ct = default)
    {
        var (path, filter) = kind switch
        {
            ArtKind.Cover => ("grids", "&dimensions=600x900,342x482,660x930&mimes=image/png,image/jpeg,image/webp"),
            ArtKind.Banner => ("grids", "&dimensions=920x430,460x215&mimes=image/png,image/jpeg,image/webp"),
            ArtKind.Background => ("heroes", "&dimensions=1920x620,3840x1240,1600x650&mimes=image/png,image/jpeg,image/webp"),
            _ => ("logos", "&mimes=image/png,image/webp"),
        };
        var images = new List<ArtImage>();
        using var json = await GetJsonAsync($"{GridApi}{path}/{game}?types=static&nsfw=false&humor=false&epilepsy=false{filter}", GridKey(), ct);
        if (json is not null && Array(json.RootElement, "data", out var items))
            foreach (var item in items.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object && Text(item, "url") is { } url && Allowed(url))
                    images.Add(new(kind, Grid, url, Text(item, "thumb"), title, Object(item, "author", out var author) ? Text(author, "name") : null));
        return images;
    }

    private string GridKey() => gridKey() ?? throw new ArtKeyException();

    // MARK: Fetching

    /// The picture and its file type, or null when it isn't there or isn't a picture.
    public async Task<(byte[] Data, string Type)?> DownloadAsync(string url, CancellationToken ct = default)
    {
        if (!Allowed(url)) return null;
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError) response.EnsureSuccessStatusCode();
        if (!response.IsSuccessStatusCode) return null;
        return await ReadAsync(response, MaxPicture, ct) is { } data && TypeOf(data) is { } type ? (data, type) : null;
    }

    /// Only the sources' own servers, whatever an answer says.
    public static bool Allowed(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort
        && (u.Host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".steamgriddb.com", StringComparison.OrdinalIgnoreCase)
            || u.Host.Equals("images.igdb.com", StringComparison.OrdinalIgnoreCase) || u.Host.Equals("gamebrain.co", StringComparison.OrdinalIgnoreCase)
            || u.Host.EndsWith(".gamebrain.co", StringComparison.OrdinalIgnoreCase));

    /// By what's in it, not by its name.
    public static string? TypeOf(ReadOnlySpan<byte> data) =>
        data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? ".jpg"
        : data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? ".png"
        : data.Length > 12 && data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8) ? ".webp"
        : null;

    /// `url` is one written in Grim's code, never one from an answer. null = the service has nothing there. Too many requests, server errors and no connection are thrown: asking again later may work.
    public async Task<JsonDocument?> GetJsonAsync(string url, string? key, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Grim", "1"));
        if (key is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (key is not null && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new ArtKeyException();
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest) return null;
        var place = new Uri(url) is var asked ? asked.Host + asked.AbsolutePath : "";              // for the log
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"{place} answered {(int)response.StatusCode}", null, response.StatusCode);
        if (await ReadAsync(response, MaxAnswer, ct) is not { } data) return null;
        try { return JsonDocument.Parse(data.AsMemory(data.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0)); }        // the parser doesn't take a byte order mark
        catch (JsonException ex) { throw new HttpRequestException($"The answer of {place} couldn't be read ({data.Length} bytes, {response.Content.Headers.ContentType?.MediaType})", ex); }
    }

    private static async Task<byte[]?> ReadAsync(HttpResponseMessage response, int max, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > max) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (memory.Length + n > max) return null;
            memory.Write(buffer, 0, n);
        }
        return memory.ToArray();
    }

    // MARK: Same game?

    /// The one result with the same name, or null: a wrong picture is worse than none. The edition may differ ("… Deluxe Edition").
    public static string? Match(string name, IReadOnlyList<(string Id, string Name)> results)
    {
        var full = Plain(name);
        if (full == "") return null;
        var bare = Bare(full);
        foreach (var same in new Func<string, bool>[] { n => Plain(n) == full, n => Plain(n) == bare, n => Bare(Plain(n)) == bare })
        {
            var ids = results.Where(r => same(r.Name)).Select(r => r.Id).Distinct().ToList();
            if (ids.Count > 0) return ids.Count == 1 ? ids[0] : null;
        }
        return null;
    }

    public static string Plain(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name.Replace("&", " and ").Normalize(NormalizationForm.FormD))
        {
            if (c is '\'' or '’' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            text.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }
        return Spaces().Replace(text.ToString(), " ").Trim();
    }

    private static string Bare(string plain) => Edition().Replace(plain, "") is { Length: > 0 } bare ? bare : plain;

    private static string Short(string name) => name.Length > 100 ? name[..100] : name;

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"( (((digital )?deluxe|gold|ultimate|premium|standard|complete|launch|game of the year|goty) edition|goty|for windows|windows|pc))+$")]
    private static partial Regex Edition();

    // MARK: JSON

    private static string? Text(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    private static long? Number(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;
    private static bool Object(JsonElement e, string key, out JsonElement value) =>
        Has(e, key, JsonValueKind.Object, out value);
    private static bool Array(JsonElement e, string key, out JsonElement value) =>
        Has(e, key, JsonValueKind.Array, out value);
    private static bool Has(JsonElement e, string key, JsonValueKind kind, out JsonElement value)
    {
        value = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out value) && value.ValueKind == kind;
    }
}
