using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Drop;

/// The song lyrics are wanted for. A bot's song has only a title ("Artist - Song (Official Video)"), and so has a file without tags.
public sealed record SongAsk(string Title, string Artist = "", string Album = "", double Seconds = 0);

/// Lyrics from LRCLIB (lrclib.net), as it has them.
public sealed record LyricsHit(long Id, string Title, string Artist, string Album, double Seconds, bool Instrumental, string? Timed, string? Plain);

/// What is remembered of a song: what LRCLIB had, whether you chose it yourself, and how far you moved the times.
public sealed class LyricsNote
{
    public LyricsHit? Hit { get; set; }
    public DateTime? Asked { get; set; }
    public bool Chosen { get; set; }
    public double Shift { get; set; }
}

/// Asks LRCLIB: free, no key and no account. It gets the song's title, artist, album and length, nothing else.
/// Answers stay on this PC, so a song is asked for once. No Windows code, so tests/lyrics runs it against a stand-in.
public sealed partial class LyricsOnline(HttpClient http, string folder, string api = "https://lrclib.net/api")
{
    private const int MaxAnswer = 8 << 20;
    /// How long "nobody has it" counts, and how far a length may be off for the times to fit.
    private static readonly TimeSpan AskAgain = TimeSpan.FromDays(7);
    private const double Close = 3;

    public static HttpClient NewClient() => new(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };

    // MARK: Remembered

    private string PathOf(SongAsk song) =>
        Path.Combine(folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{Plain(song.Title)}|{Plain(song.Artist)}|{Math.Round(song.Seconds / 5)}")))[..32] + ".json");

    public LyricsNote Note(SongAsk song)
    {
        var path = PathOf(song);
        try { return File.Exists(path) ? JsonSerializer.Deserialize<LyricsNote>(File.ReadAllText(path)) ?? new() : new(); }
        catch (Exception ex) { Log.Quiet(ex); return new(); }
    }

    private void Keep(SongAsk song, LyricsNote note)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var path = PathOf(song);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(note));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    public void Shift(SongAsk song, double seconds)
    {
        var note = Note(song);
        note.Shift = Math.Clamp(Math.Round(seconds, 1), -30, 30);
        Keep(song, note);
    }

    public void Choose(SongAsk song, LyricsHit hit) => Keep(song, new() { Hit = hit, Chosen = true, Asked = DateTime.UtcNow });

    /// Back to what Grim finds by itself.
    public void Forget(SongAsk song)
    {
        try { File.Delete(PathOf(song)); } catch (Exception ex) { Log.Quiet(ex); }
    }

    // MARK: Asking

    /// The lyrics of this song, remembered or asked for; null when LRCLIB has none that surely fit. Throws when it can't be reached.
    public async Task<LyricsHit?> FindAsync(SongAsk song, CancellationToken ct = default)
    {
        var note = Note(song);
        if (note.Hit is not null || note.Asked is { } asked && DateTime.UtcNow - asked < AskAgain) return note.Hit;
        var hit = await AskAsync(song, ct);
        note = Note(song);                                                    // the times may have been moved meanwhile
        note.Hit = hit;
        note.Asked = DateTime.UtcNow;
        Keep(song, note);
        return hit;
    }

    private async Task<LyricsHit?> AskAsync(SongAsk song, CancellationToken ct)
    {
        var title = Clean(song.Title);
        if (Plain(title) == "") return null;
        LyricsHit? second = null;
        if (song.Artist != "")
        {
            if (song.Seconds is >= 1 and <= 3600)
            {
                var ask = $"get?track_name={Text(title)}&artist_name={Text(song.Artist)}{(song.Album == "" ? "" : $"&album_name={Text(song.Album)}")}&duration={Math.Round(song.Seconds).ToString(CultureInfo.InvariantCulture)}";
                using var one = await JsonAsync(ask, ct);
                if (one is not null && Hit(one.RootElement) is { } exact && Best(song, [exact]) is { } its) { if (its.Timed is not null || its.Instrumental) return its; second = its; }
            }
            if (Best(song, await ListAsync($"search?track_name={Text(title)}&artist_name={Text(song.Artist)}", ct)) is { } named) { if (named.Timed is not null || named.Instrumental) return named; second ??= named; }
        }
        return Best(song, await ListAsync($"search?q={Text($"{song.Artist} {title}".Trim())}", ct)) is { } any && (second is null || any.Timed is not null) ? any : second;
    }

    /// What someone typed, for choosing by hand.
    public async Task<List<LyricsHit>> SearchAsync(string text, CancellationToken ct = default) =>
        Plain(text) == "" ? [] : [.. (await ListAsync($"search?q={Text(text.Length > 200 ? text[..200] : text)}", ct)).Where(h => h.Timed is not null || h.Plain is not null).Take(20)];

    private static string Text(string s) => Uri.EscapeDataString(s);

    private async Task<List<LyricsHit>> ListAsync(string ask, CancellationToken ct)
    {
        using var json = await JsonAsync(ask, ct);
        return json is { RootElement.ValueKind: JsonValueKind.Array } ? [.. json.RootElement.EnumerateArray().Select(Hit).OfType<LyricsHit>()] : [];
    }

    private async Task<JsonDocument?> JsonAsync(string ask, CancellationToken ct)
    {
        for (var again = true; ; again = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{api}/{ask}");
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Grim", "1"));
            using var answer = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (answer.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest) return null;
            if (answer.StatusCode == HttpStatusCode.ServiceUnavailable && again) { await Task.Delay(1500, ct); continue; }          // it is busy: it asks to come back after a second
            if (!answer.IsSuccessStatusCode) throw new HttpRequestException($"LRCLIB answered {(int)answer.StatusCode}", null, answer.StatusCode);
            await answer.Content.LoadIntoBufferAsync(MaxAnswer, ct);
            try { return JsonDocument.Parse(await answer.Content.ReadAsByteArrayAsync(ct)); }
            catch (JsonException ex) { throw new HttpRequestException("LRCLIB's answer couldn't be read.", ex); }
        }
    }

    private static LyricsHit? Hit(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("id", out var n) || !n.TryGetInt64(out var id)) return null;
        string? Said(string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s && !string.IsNullOrWhiteSpace(s) ? s : null;
        var seconds = e.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0;
        return new(id, Said("trackName") ?? Said("name") ?? "", Said("artistName") ?? "", Said("albumName") ?? "", seconds, e.TryGetProperty("instrumental", out var i) && i.ValueKind == JsonValueKind.True, Said("syncedLyrics"), Said("plainLyrics"));
    }

    // MARK: Same song?

    /// The one that fits best, or null: wrong words are worse than none. Without the right length its times are left out.
    public static LyricsHit? Best(SongAsk song, IEnumerable<LyricsHit> hits)
    {
        (int Score, LyricsHit Hit)? best = null;
        foreach (var hit in hits)
        {
            if (hit is { Timed: null, Plain: null, Instrumental: false }) continue;
            var off = song.Seconds > 0 && hit.Seconds > 0 ? Math.Abs(song.Seconds - hit.Seconds) : (double?)null;
            var same = Same(song, hit, off);
            if (same == 0) continue;
            var fits = off is null or <= Close;
            if (hit.Instrumental && !fits) continue;
            var its = fits ? hit : hit with { Timed = null, Plain = hit.Plain ?? Untimed(hit.Timed) };
            if (its is { Timed: null, Plain: null, Instrumental: false }) continue;
            var score = same * 10 + (its.Timed is not null ? 100 : 0) + (off is { } o ? (int)Math.Max(0, 9 - o) : 0) - (its.Instrumental ? 50 : 0);
            if (best is null || score > best.Value.Score) best = (score, its);
        }
        return best?.Hit;
    }

    /// 0 = another song, 3 = surely this one.
    private static int Same(SongAsk song, LyricsHit hit, double? off)
    {
        string wanted = Plain(Clean(song.Title)), title = Plain(Clean(hit.Title)), artist = Plain(hit.Artist);
        if (wanted == "" || title == "") return 0;
        if (song.Artist == "")
        {
            // "Artist - Song": both must be in it. Only the song's name is enough when the length is the same too.
            if (artist != "" && Has(wanted, artist) && Has(wanted.Replace(artist, " "), title)) return 3;
            return wanted == title && off <= 2 ? 1 : 0;
        }
        var by = Plain(song.Artist);
        // The name in Arabic here and in English letters there ("تملي معاك", "Tamally Maak"): the same sounds, singer and length.
        if (IsArabic(title) != IsArabic(wanted)) return off <= Close && Sounds(title) is { Length: > 2 } sound && sound == Sounds(wanted) && (by == artist || Sounds(by) == Sounds(artist)) ? 2 : 0;
        if (title != wanted && !(Has(title, wanted) || Has(wanted, title))) return 0;
        if (by == artist || Has(by, artist) || Has(artist, by) || by.Split(' ').Intersect(artist.Split(' ')).Count(w => w.Length > 2) >= Math.Min(2, Math.Min(by.Split(' ').Length, artist.Split(' ').Length)))
            return title == wanted ? 3 : 2;
        // The same singer in Arabic here and in English letters there: the title and the length decide.
        return title == wanted && off <= 2 && IsArabic(by) != IsArabic(artist) ? 1 : 0;
    }

    private static bool Has(string text, string words) => words != "" && $" {Spaces().Replace(text, " ").Trim()} ".Contains($" {words} ", StringComparison.Ordinal);
    private static bool IsArabic(string text) => text.Any(c => c is >= '\u0600' and <= '\u06FF');

    /// Only the consonants, the same for Arabic and English letters. The ones people write in several ways, or not at all, are left out.
    public static string Sounds(string plain)
    {
        var sounds = new StringBuilder();
        foreach (var c in plain.Replace("gh", "").Replace("dh", "d"))
        {
            var one = c switch
            {
                'ب' or 'p' => 'b', 'ت' or 'ط' or 'ث' => 't', 'ج' or 'j' => 'g', 'خ' or 'ك' or 'ق' or 'q' or 'c' => 'k', 'د' or 'ض' or 'ذ' or 'ظ' => 'd', 'ر' => 'r', 'ز' => 'z',
                'س' or 'ص' or 'ش' => 's', 'ف' or 'v' => 'f', 'ل' => 'l', 'م' => 'm', 'ن' => 'n', >= 'a' and <= 'z' when !"aeiouhwy".Contains(c) => c, _ => ' ',
            };
            if (one != ' ' && (sounds.Length == 0 || sounds[^1] != one)) sounds.Append(one);
        }
        return sounds.ToString();
    }

    private static string? Untimed(string? lrc) => Lyrics.Parse(lrc) is { } words ? string.Join('\n', words.Lines.Select(l => l.Text)) : null;

    /// Without what only the file or the video says: "(Official Video)", "[Lyrics]", "feat. …", ".mp3".
    public static string Clean(string title)
    {
        title = title.Replace('_', ' ');
        title = Extra().Replace(title, " ");
        title = Guest().Replace(title, " ");
        return Spaces().Replace(title, " ").Trim(' ', '-', '|');
    }

    /// The same however it was typed: capitals, accents, Arabic vowel marks and the letters people mix up.
    public static string Plain(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in text.Replace("&", " and ").Normalize(NormalizationForm.FormKD))
        {
            if (c is '\'' or '’' or 'ـ' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            plain.Append(c switch { 'ة' => 'ه', 'ى' or 'ی' => 'ي', 'ک' => 'ك', _ => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ' });
        }
        return Spaces().Replace(plain.ToString(), " ").Trim();
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"[(\[][^)\]]*\b(official|video|audio|lyrics?|visuali[sz]er|hd|hq|4k|remaster(ed)?|explicit|clip|mv|m/v)\b[^)\]]*[)\]]|[(\[][^)\]]*(كلمات|الكليب|كليب|حصري|فيديو|رسمي)[^)\]]*[)\]]|\s-\s(\d{4}\s)?remaster(ed)?(\s\d{4})?$|\b(official (music )?(video|audio)|lyrics? video)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Extra();
    [GeneratedRegex(@"\s*[(\[](feat|ft|featuring)\b[^)\]]*[)\]]|\s+(feat|ft)\.\s[^()\[\]-]*", RegexOptions.IgnoreCase)] private static partial Regex Guest();
}
