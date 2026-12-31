using System.IO.Compression;
using System.Text;

namespace Drop;

/// What can be shown of a file without opening it: the start of a text file, or the list of files in a .zip.
public static class FilePreview
{
    public sealed record TextPart(string Text, bool More);
    public sealed record ZipPart(List<(string Name, long Size)> Entries, int Count, long Bytes);

    private const int TextBytes = 256 * 1024, TextLines = 3000, ZipEntries = 500;

    /// Pictures the page draws by itself. SVG only ever as a picture: its scripts don't run that way.
    public static readonly Dictionary<string, string> Pictures = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".jfif"] = "image/jpeg", [".png"] = "image/png", [".gif"] = "image/gif", [".bmp"] = "image/bmp",
        [".webp"] = "image/webp", [".avif"] = "image/avif", [".svg"] = "image/svg+xml", [".ico"] = "image/x-icon",
    };

    /// Sound and video the page may be able to play; it says so if it can't.
    public static readonly Dictionary<string, string> Media = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = "video/mp4", [".m4v"] = "video/mp4", [".mov"] = "video/mp4", [".mkv"] = "video/x-matroska", [".webm"] = "video/webm", [".ogv"] = "video/ogg", [".3gp"] = "video/3gpp",
        [".mp3"] = "audio/mpeg", [".m4a"] = "audio/mp4", [".m4b"] = "audio/mp4", [".aac"] = "audio/aac", [".flac"] = "audio/flac", [".wav"] = "audio/wav", [".ogg"] = "audio/ogg", [".opus"] = "audio/ogg",
    };

    /// The start of a file as text, or null when it isn't text. Web pages come out as their source.
    public static TextPart? Text(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Text(file);
    }

    public static TextPart? Text(Stream file)
    {
        var bytes = new byte[TextBytes];
        var length = file.Length;
        var read = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        var part = bytes.AsSpan(0, read);
        string text;
        if (part.StartsWith(new byte[] { 0xFF, 0xFE })) text = Encoding.Unicode.GetString(part[2..(read - read % 2)]);
        else if (part.StartsWith(new byte[] { 0xFE, 0xFF })) text = Encoding.BigEndianUnicode.GetString(part[2..(read - read % 2)]);
        else
        {
            if (part.IndexOf((byte)0) >= 0) return null;
            if (part.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) part = part[3..];
            // The cut can be in the middle of a letter: leave the last few bytes out.
            if (length > read)
                for (var i = 0; i < 4 && part.Length > 0 && (part[^1] & 0x80) != 0; i++) { var lead = (part[^1] & 0xC0) == 0xC0; part = part[..^1]; if (lead) break; }
            try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(part); }
            catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(part); }
            // Control characters that text doesn't have: some program's data.
            if (text.Take(4000).Count(c => c < ' ' && c is not ('\n' or '\r' or '\t' or '\f' or '\u001b')) > 4) return null;
        }
        var end = 0;
        for (var line = 0; line < TextLines; line++)
        {
            var next = text.IndexOf('\n', end);
            if (next < 0) { end = text.Length; break; }
            end = next + 1;
        }
        return new TextPart(text[..end], end < text.Length || length > read);
    }

    /// The names in a .zip. Nothing is unpacked.
    public static ZipPart Zip(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        var files = zip.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
        return new ZipPart(files.Take(ZipEntries).Select(e => (e.FullName, e.Length)).ToList(), files.Count, files.Sum(e => e.Length));
    }

    /// "bytes=5-" → where to start and how much to send: at most `most`, the page asks again for what follows.
    /// Null: there is nothing at that place.
    public static (long From, long To)? Range(string? header, long length, long most)
    {
        if (length == 0) return null;
        long from = 0, to = length - 1;
        if (header is not null && header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var ends = header[6..].Split(',')[0].Split('-');
            if (ends.Length == 2 && long.TryParse(ends[0], out var a)) { from = a; if (long.TryParse(ends[1], out var b)) to = Math.Min(b, to); }
            else if (ends.Length == 2 && ends[0].Length == 0 && long.TryParse(ends[1], out var last)) from = Math.Max(0, length - last);
        }
        return from >= length || from > to ? null : (from, Math.Min(to, from + most - 1));
    }
}
