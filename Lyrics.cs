using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Drop;

/// One line of a song's words. At: when it is sung, in seconds; null when nobody wrote that down.
public sealed record LyricLine(double? At, string Text);

/// The words of a song. Timed: they can follow the music.
public sealed record SongWords(List<LyricLine> Lines)
{
    public bool Timed => Lines.Count > 0 && Lines[0].At is not null;
}

/// Reads the lyrics inside a song's own file: MP3, AAC and WAV (ID3: USLT, SYLT, TXXX), FLAC, OGG and Opus (comments), M4A (©lyr).
/// Nothing is written. No Windows code, so tests/lyrics runs it on made files.
public static partial class Lyrics
{
    private const int MaxTag = 64 << 20, MaxText = 1 << 20;

    /// The words in this file, timed ones first; null when it has none.
    public static SongWords? Embedded(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var found = new List<SongWords>();
        try { Read(file, found); }
        catch (Exception ex) when (ex is EndOfStreamException or ArgumentException or OverflowException or InvalidDataException) { Log.Quiet(ex); }       // a damaged tag
        return found.FirstOrDefault(w => w.Timed) ?? found.FirstOrDefault();
    }

    private static void Read(Stream file, List<SongWords> found)
    {
        var head = Bytes(file, 0, 12);
        long start = 0;
        if (head.AsSpan().StartsWith("ID3"u8)) start = Id3(file, 0, found);
        if (start > 0 && start + 4 <= file.Length) head = Bytes(file, start, (int)Math.Min(12, file.Length - start));
        if (head.AsSpan().StartsWith("fLaC"u8)) Flac(file, start + 4, found);
        else if (head.AsSpan().StartsWith("OggS"u8)) Ogg(file, start, found);
        else if (head.AsSpan().StartsWith("RIFF"u8)) Wav(file, found);
        else if (head.Length >= 8 && head.AsSpan(4, 4).SequenceEqual("ftyp"u8)) Mp4(file, 0, file.Length, 0, found);
    }

    private static byte[] Bytes(Stream file, long at, long count)
    {
        if (count is < 0 or > MaxTag || at < 0 || at + count > file.Length) throw new EndOfStreamException();
        var bytes = new byte[count];
        file.Position = at;
        file.ReadExactly(bytes);
        return bytes;
    }

    private static void Add(List<SongWords> found, string? text) { if (text is not null && Parse(text) is { } words) found.Add(words); }

    /// The names other programs use for lyrics in tags with free names.
    private static bool IsLyrics(string name) => name.Replace(" ", "").Replace("_", "").ToUpperInvariant() is "LYRICS" or "SYNCEDLYRICS" or "UNSYNCEDLYRICS" or "UNSYNCLYRICS" or "LRC";

    // MARK: ID3 (MP3)

    /// Returns where the tag ends.
    private static long Id3(Stream file, long at, List<SongWords> found)
    {
        var head = Bytes(file, at, 10);
        int version = head[3], flags = head[5], size = Safe(head.AsSpan(6));
        var end = at + 10 + size + (version == 4 && (flags & 0x10) != 0 ? 10 : 0);
        if (version is < 2 or > 4) return end;
        var tag = Bytes(file, at + 10, Math.Min(size, file.Length - at - 10));
        if ((flags & 0x80) != 0 && version < 4) tag = Synced(tag);
        var p = 0;
        if ((flags & 0x40) != 0 && version > 2 && tag.Length > 4) p = version == 4 ? Safe(tag) : 4 + (int)BinaryPrimitives.ReadUInt32BigEndian(tag);
        int name = version == 2 ? 3 : 4, header = version == 2 ? 6 : 10;
        while (p >= 0 && p + header < tag.Length && tag[p] != 0)
        {
            var id = Encoding.ASCII.GetString(tag, p, name);
            var length = version == 2 ? tag[p + 3] << 16 | tag[p + 4] << 8 | tag[p + 5] : version == 4 ? Safe(tag.AsSpan(p + 4)) : (int)BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(p + 4));
            // Some programs write 2.4 with 2.3's lengths: right is the one after which another frame (or the end) comes.
            if (version == 4 && length > 127 && !Follows(tag, p + 10 + (long)length) && (int)BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(p + 4)) is > 0 and var plain && Follows(tag, p + 10 + (long)plain)) length = plain;
            if (length < 0 || p + header + (long)length > tag.Length) break;
            var how = version == 2 ? 0 : tag[p + 9];
            var data = tag.AsSpan(p + header, length);
            p += header + length;
            if (id is not ("USLT" or "ULT" or "SYLT" or "SLT" or "TXXX" or "TXX")) continue;
            if (version == 3) { if ((how & 0xC0) != 0) continue; if ((how & 0x20) != 0) data = data[1..]; }         // packed or encrypted: nobody does that to lyrics
            if (version == 4)
            {
                if ((how & 0x0C) != 0) continue;
                if ((how & 0x40) != 0) data = data[1..];
                if ((how & 0x01) != 0) data = data[4..];
                if ((how & 0x02) != 0 || (flags & 0x80) != 0) data = Synced(data);
            }
            if (data.Length < 2) continue;
            var encoding = data[0];
            if (id[0] == 'T')
            {
                var (called, text) = Cut(data[1..], encoding);
                if (IsLyrics(Decode(called, encoding))) Add(found, Decode(text, encoding));
            }
            else if (id[0] == 'U' && data.Length > 4) Add(found, Decode(Cut(data[4..], encoding).After, encoding));
            else if (id[0] == 'S' && data.Length > 6 && data[4] == 2 && data[5] is 0 or 1 && Sylt(data[6..], encoding) is { } words) found.Add(words);
        }
        return end;
    }

    private static bool Follows(byte[] tag, long at) => at == tag.Length || at < tag.Length && (tag[at] == 0 || at + 4 <= tag.Length && tag.AsSpan((int)at, 4).IndexOfAnyExceptInRange((byte)'0', (byte)'Z') < 0);
    private static int Safe(ReadOnlySpan<byte> b) => (b[0] & 0x7F) << 21 | (b[1] & 0x7F) << 14 | (b[2] & 0x7F) << 7 | b[3] & 0x7F;

    /// Undoes ID3's "unsynchronisation": a 0 after every FF.
    private static byte[] Synced(ReadOnlySpan<byte> data)
    {
        var clean = new byte[data.Length];
        var n = 0;
        for (var i = 0; i < data.Length; i++) { clean[n++] = data[i]; if (data[i] == 0xFF && i + 1 < data.Length && data[i + 1] == 0) i++; }
        return clean[..n];
    }

    /// At the first end-of-text mark: one zero byte, or two for UTF-16.
    private static (byte[] Before, byte[] After) Cut(ReadOnlySpan<byte> data, byte encoding)
    {
        if (encoding is 1 or 2) { for (var i = 0; i + 1 < data.Length; i += 2) if (data[i] == 0 && data[i + 1] == 0) return (data[..i].ToArray(), data[(i + 2)..].ToArray()); }
        else if (data.IndexOf((byte)0) is >= 0 and var at) return (data[..at].ToArray(), data[(at + 1)..].ToArray());
        return (data.ToArray(), []);
    }

    private static readonly Encoding Strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private static readonly Lazy<Encoding> Arabic = new(() => CodePagesEncodingProvider.Instance.GetEncoding(1256)!);

    private static string Decode(byte[] text, byte encoding)
    {
        if (text.Length > MaxText) return "";
        if (encoding is 1 or 2)
        {
            var little = text is [0xFF, 0xFE, ..];
            return (little ? Encoding.Unicode : encoding == 1 && text is not [0xFE, 0xFF, ..] ? Encoding.Unicode : Encoding.BigEndianUnicode).GetString(text).TrimStart('\uFEFF').TrimEnd('\0');
        }
        if (encoding == 3) return Encoding.UTF8.GetString(text).TrimStart('\uFEFF').TrimEnd('\0');
        // "Latin" in the tag, but old programs put their own PC's letters there: UTF-8, or Windows' Arabic ones.
        try { return Strict.GetString(text).TrimEnd('\0'); } catch (DecoderFallbackException) { }
        int high = text.Count(b => b >= 0xC0), low = text.Count(b => b is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z');
        return (high > low ? Arabic.Value : Encoding.Latin1).GetString(text).TrimEnd('\0');
    }

    /// Text and time, text and time… Either whole lines, or syllables where a line break starts the next line.
    private static SongWords? Sylt(ReadOnlySpan<byte> data, byte encoding)
    {
        var parts = new List<(string Text, double At)>();
        data = Cut(data, encoding).After;
        while (data.Length > 4)
        {
            var (text, rest) = Cut(data, encoding);
            if (rest.Length < 4) break;
            parts.Add((Decode(text, encoding), BinaryPrimitives.ReadUInt32BigEndian(rest) / 1000.0));
            data = rest.AsSpan(4);
        }
        var syllables = parts.Skip(1).Any(p => p.Text.StartsWith('\n') || p.Text.StartsWith('\r')) && parts.Skip(1).Any(p => !p.Text.StartsWith('\n') && !p.Text.StartsWith('\r'));
        var lines = new List<LyricLine>();
        foreach (var (text, at) in parts)
            if (syllables && lines.Count > 0 && !text.StartsWith('\n') && !text.StartsWith('\r')) lines[^1] = lines[^1] with { Text = lines[^1].Text + text };
            else lines.Add(new(at, text));
        return Tidy(lines);
    }

    // MARK: Comments (FLAC, OGG, Opus)

    private static void Flac(Stream file, long at, List<SongWords> found)
    {
        for (var last = false; !last;)
        {
            var head = Bytes(file, at, 4);
            last = (head[0] & 0x80) != 0;
            var size = head[1] << 16 | head[2] << 8 | head[3];
            if ((head[0] & 0x7F) == 4) { Comments(Bytes(file, at + 4, size), found); return; }
            at += 4 + size;
        }
    }

    /// The second packet of the first stream has them. A packet can be spread over many pages, when a picture is in it too.
    private static void Ogg(Stream file, long at, List<SongWords> found)
    {
        uint? stream = null;
        var packet = new MemoryStream();
        var number = 0;
        while (packet.Length < MaxTag)
        {
            var head = Bytes(file, at, 27);
            if (!head.AsSpan().StartsWith("OggS"u8)) return;
            var its = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(14));
            stream ??= its;
            var sizes = Bytes(file, at + 27, head[26]);
            var body = Bytes(file, at + 27 + sizes.Length, sizes.Sum(s => s));
            at += 27 + sizes.Length + body.Length;
            if (its != stream) continue;
            var p = 0;
            foreach (var size in sizes)
            {
                packet.Write(body, p, size);
                p += size;
                if (size == 255) continue;
                if (number++ == 1)
                {
                    var data = packet.ToArray();
                    if (data.AsSpan().StartsWith("\u0003vorbis"u8)) Comments(data[7..], found);
                    else if (data.AsSpan().StartsWith("OpusTags"u8)) Comments(data[8..], found);
                    return;
                }
                packet.SetLength(0);
            }
        }
    }

    private static void Comments(byte[] data, List<SongWords> found)
    {
        var p = 0;
        int Number() { var n = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p)); p += 4; return n <= data.Length - p ? (int)n : throw new EndOfStreamException(); }
        var program = Number();                                               // the program that made it
        p += program;
        for (var count = Number(); count > 0; count--)
        {
            var size = Number();
            var entry = data.AsSpan(p, size);
            p += size;
            if (entry.IndexOf((byte)'=') is > 0 and < 40 and var at && size < MaxText && IsLyrics(Encoding.ASCII.GetString(entry[..at]))) Add(found, Encoding.UTF8.GetString(entry[(at + 1)..]));
        }
    }

    private static void Wav(Stream file, List<SongWords> found)
    {
        for (long at = 12; at + 8 <= file.Length;)
        {
            var head = Bytes(file, at, 8);
            if (head.AsSpan().StartsWith("id3 "u8) || head.AsSpan().StartsWith("ID3 "u8)) { Id3(file, at + 8, found); return; }
            var size = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4));
            at += 8 + size + (size & 1);
        }
    }

    // MARK: M4A

    private static readonly string[] Boxes = ["moov", "udta", "meta", "ilst"];

    private static void Mp4(Stream file, long at, long end, int level, List<SongWords> found)
    {
        while (at + 8 <= end)
        {
            var (kind, body, next) = Box(file, at, end);
            at = next;
            if (level < 4 && kind == Boxes[level])
            {
                // "meta" has 4 more bytes at its start, except in files from QuickTime.
                if (kind == "meta" && body + 8 <= next && !Bytes(file, body + 4, 4).AsSpan().SequenceEqual("hdlr"u8)) body += 4;
                Mp4(file, body, next, level + 1, found);
            }
            else if (level == 4 && kind == "\u00a9lyr") Add(found, Inside(file, body, next, "data", 8));
            else if (level == 4 && kind == "----" && Inside(file, body, next, "name", 4) is { } name && IsLyrics(name)) Add(found, Inside(file, body, next, "data", 8));
        }
    }

    private static (string Kind, long Body, long Next) Box(Stream file, long at, long end)
    {
        var head = Bytes(file, at, 8);
        long size = BinaryPrimitives.ReadUInt32BigEndian(head), body = at + 8;
        if (size == 1) { size = BinaryPrimitives.ReadInt64BigEndian(Bytes(file, body, 8)); body += 8; }
        else if (size == 0) size = end - at;
        if (size < body - at || size > end - at) throw new InvalidDataException();
        return (Encoding.Latin1.GetString(head, 4, 4), body, at + size);
    }

    private static string? Inside(Stream file, long at, long end, string wanted, int skip)
    {
        while (at + 8 <= end)
        {
            var (kind, body, next) = Box(file, at, end);
            if (kind == wanted && next - body >= skip && next - body < MaxText) return Encoding.UTF8.GetString(Bytes(file, body + skip, next - body - skip));
            at = next;
        }
        return null;
    }

    // MARK: Text to lines

    /// "[01:02.50] words" lines (LRC), or plain text; null when there is nothing to read.
    public static SongWords? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lines = new List<LyricLine>();
        var plain = new List<LyricLine>();
        double shift = 0;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            var times = new List<double>();
            for (Match m; (m = Time().Match(line)).Success; line = line[m.Length..].TrimStart())
                times.Add(int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture) * 60 + double.Parse(m.Groups[2].ValueSpan, CultureInfo.InvariantCulture)
                          + (m.Groups[3].Success ? double.Parse("0." + m.Groups[3].Value, CultureInfo.InvariantCulture) : 0));
            if (times.Count == 0 && About().Match(line) is { Success: true } about)
            {
                // A positive offset means the words come sooner.
                if (about.Groups[1].Value.Equals("offset", StringComparison.OrdinalIgnoreCase) && double.TryParse(about.Groups[2].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && Math.Abs(ms) < 60_000) shift = ms / 1000;
                continue;
            }
            line = Spaces().Replace(WordTime().Replace(line, ""), " ").Trim();
            foreach (var at in times) lines.Add(new(at, line));
            if (times.Count == 0) plain.Add(new(null, line));
        }
        // A few times in a long plain text are part of the text, such as "[02:10] guitar".
        if (lines.Count > 1 && lines.Count >= plain.Count(l => l.Text != "")) return Tidy([.. lines.Select(l => l with { At = Math.Max(0, l.At!.Value - shift) })]);
        foreach (var l in lines) plain.Add(new(null, l.Text));
        while (plain.Count > 0 && plain[0].Text == "") plain.RemoveAt(0);
        while (plain.Count > 0 && plain[^1].Text == "") plain.RemoveAt(plain.Count - 1);
        return plain.Count == 0 ? null : new([.. plain.Take(2000)]);
    }

    /// In order; a line and its translation at the same moment become one.
    private static SongWords? Tidy(List<LyricLine> lines)
    {
        var next = new List<LyricLine>();
        foreach (var l in lines.OrderBy(l => l.At).Take(4000))
        {
            var text = l.Text.Trim();
            if (next.Count > 0 && Math.Abs(next[^1].At!.Value - l.At!.Value) < 0.005) next[^1] = next[^1] with { Text = $"{next[^1].Text}\n{text}".Trim() };
            else next.Add(new(l.At, text));
        }
        return next.Any(l => l.Text != "") ? new(next) : null;
    }

    [GeneratedRegex(@"^\[(\d{1,3}):([0-5]?\d)(?:[.:](\d{1,3}))?\]")] private static partial Regex Time();
    [GeneratedRegex(@"<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>")] private static partial Regex WordTime();
    [GeneratedRegex(@"^\[([a-zA-Z#]{1,10}):(.*)\]$")] private static partial Regex About();
    [GeneratedRegex(@"[ \t]{2,}")] private static partial Regex Spaces();
}
