using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Drop;

/// One line of a transcript, in seconds.
public sealed record Line(double Start, double End, string Text);

/// Something that went wrong, in words for the page.
public sealed class TranscriptProblem(string text) : Exception(text);

/// Reading and writing subtitle files: SRT, VTT, SBV and plain text. Everything works on any system.
public static partial class CaptionFile
{
    public static readonly string[] Types = [".srt", ".vtt", ".sbv", ".txt"];
    public const int MostBytes = 10_000_000;

    /// The lines, and whether the file has times. A plain text has none, so none are made up.
    public static (List<Line> Lines, bool Timed) Read(string text)
    {
        var rows = text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        var lines = new List<Line>();
        for (var n = 0; n < rows.Length; n++)
        {
            if (Range().Match(rows[n]) is not { Success: true } range) continue;
            var words = new List<string>();
            while (n + 1 < rows.Length && rows[n + 1].Trim().Length > 0 && !Range().IsMatch(rows[n + 1])) words.Add(rows[++n]);
            if (Plain(string.Join(' ', words)) is { Length: > 0 } said) lines.Add(new(Seconds(range.Groups[1].Value), Seconds(range.Groups[2].Value), said));
        }
        if (lines.Count > 0) return (Neat(lines), true);

        // A text with a time before its lines, as YouTube's own transcript is when it's copied: the time beside the words, or above them.
        var plain = rows.Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        var timed = new List<(double At, string Text)>();
        foreach (var row in plain)
        {
            if (Stamped().Match(row) is { Success: true } m) timed.Add((Seconds(m.Groups[1].Value), m.Groups[2].Value.Trim()));
            else if (timed.Count > 0) timed[^1] = (timed[^1].At, $"{timed[^1].Text} {row}".Trim());
        }
        if (timed.Count >= 2 && timed.Count * 3 >= plain.Count && Stamped().IsMatch(plain[0]))
            return (Neat([.. timed.Where(t => t.Text.Length > 0).Select(t => new Line(t.At, t.At + 5, t.Text))]), true);
        return ([.. plain.Where(p => !p.Equals("WEBVTT", StringComparison.Ordinal)).Select(p => new Line(0, 0, p))], false);
    }

    /// In order, and a line ends before the next one begins.
    public static List<Line> Neat(IEnumerable<Line> lines)
    {
        var all = lines.OrderBy(l => l.Start).ToList();
        for (var n = 0; n < all.Count; n++)
        {
            var end = Math.Max(all[n].End, all[n].Start + .2);
            if (n + 1 < all.Count && all[n + 1].Start > all[n].Start) end = Math.Min(end, all[n + 1].Start);
            all[n] = all[n] with { End = end };
        }
        return all;
    }

    /// Without the marks for colours and places.
    public static string Plain(string text) => Spaces().Replace(WebUtility.HtmlDecode(Marks().Replace(text, "")), " ").Trim();

    /// The bytes as text: what the file says it is, or UTF-8, or else what older Arabic and Western files use.
    public static string Decode(byte[] data)
    {
        if (data is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data); }
        catch (DecoderFallbackException) { }
        // Arabic words are several of these letters in a row; in Western words they stand alone.
        int high = 0, together = 0;
        for (var n = 1; n < data.Length; n++) if (data[n] >= 0xC0) { high++; if (data[n - 1] >= 0xC0) together++; }
        return CodePagesEncodingProvider.Instance.GetEncoding(together * 2 > high ? 1256 : 1252)!.GetString(data);
    }

    // MARK: Writing

    public static string Write(string type, IReadOnlyList<Line> lines, bool times)
    {
        var made = new StringBuilder(type == "vtt" ? "WEBVTT\n\n" : "");
        for (var n = 0; n < lines.Count; n++)
        {
            var (start, end, text) = lines[n];
            if (type == "srt") made.Append(n + 1).Append('\n').Append(Stamp(start, ',')).Append(" --> ").Append(Stamp(end, ',')).Append('\n').Append(text).Append("\n\n");
            else if (type == "vtt") made.Append(Stamp(start, '.')).Append(" --> ").Append(Stamp(end, '.')).Append('\n').Append(text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")).Append("\n\n");
            else made.Append(times ? Clock(start) + "  " : "").Append(text).Append('\n');
        }
        return made.ToString().TrimEnd('\n') + "\n";
    }

    public static string Clock(double seconds)
    {
        var s = (long)Math.Max(0, seconds);
        return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }

    private static string Stamp(double seconds, char point)
    {
        var ms = (long)Math.Round(Math.Max(0, seconds) * 1000);
        return $"{ms / 3_600_000:00}:{ms / 60_000 % 60:00}:{ms / 1000 % 60:00}{point}{ms % 1000:000}";
    }

    private static double Seconds(string clock) => clock.Replace(',', '.').Split(':').Aggregate(0.0, (all, part) => all * 60 + double.Parse(part, CultureInfo.InvariantCulture));

    // 00:00:01,500 --> 00:00:03,000 (SRT, VTT) and 0:00:01.500,0:00:03.000 (SBV)
    [GeneratedRegex(@"^\s*((?:\d{1,3}:)?\d{1,2}:\d{1,2}(?:[.,]\d{1,3})?)\s*(?:-->|,(?=\d+:))\s*((?:\d{1,3}:)?\d{1,2}:\d{1,2}(?:[.,]\d{1,3})?)")] private static partial Regex Range();
    [GeneratedRegex(@"^[\[(]?((?:\d{1,2}:)?\d{1,2}:\d{2})[\])]?(?:\s+(.*))?$")] private static partial Regex Stamped();
    [GeneratedRegex(@"</?[A-Za-z][^<>]*>|<\d[\d:.]*>|\{\\[^}]*\}")] private static partial Regex Marks();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
