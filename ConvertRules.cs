using System.Globalization;
using System.Text.RegularExpressions;

namespace Drop;

/// What a file is for the converter. A GIF counts as a video: it moves.
public enum ConvertKind { Picture, Video, Audio, Pdf, Office }

/// What to make of a kind of file. `Quality` is "best", "balanced" or "small"; `Size` is 0 (as it is) or the most pixels:
/// the longest side of a picture, the shorter side of a video (1080 = 1080p).
public sealed record ConvertChoice(string Format, string Quality = "best", int Size = 0, bool OneFile = false);

/// Which files become what, and how FFmpeg is asked for it. Knows nothing about Windows.
public static partial class ConvertRules
{
    public const int MostFiles = 500;

    private static readonly Dictionary<ConvertKind, string> Takes = new()
    {
        [ConvertKind.Picture] = "jpg jpeg jfif png bmp webp heic heif avif tif tiff ico dng cr2 cr3 nef arw orf rw2 psd jxl",
        [ConvertKind.Video] = "mp4 m4v mov mkv avi wmv webm flv mpg mpeg m2ts mts ts 3gp ogv vob gif",
        [ConvertKind.Audio] = "mp3 m4a m4b aac flac wav ogg opus wma aiff aif alac amr",
        [ConvertKind.Pdf] = "pdf",
        [ConvertKind.Office] = "doc docx docm rtf odt xls xlsx xlsm ods ppt pptx ppsx odp",
    };
    private static readonly Dictionary<string, ConvertKind> ByExtension =
        Takes.SelectMany(t => t.Value.Split(' ').Select(e => ("." + e, t.Key))).ToDictionary(x => x.Item1, x => x.Key, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<ConvertKind, string[]> Makes = new()
    {
        [ConvertKind.Picture] = ["jpg", "png", "webp", "pdf", "ico", "tiff", "bmp"],
        [ConvertKind.Video] = ["mp4", "hevc", "mkv", "webm", "gif", "mp3", "m4a", "wav"],
        [ConvertKind.Audio] = ["mp3", "m4a", "wav", "flac", "opus"],
        [ConvertKind.Pdf] = ["jpg", "png"],
        [ConvertKind.Office] = ["pdf"],
    };

    public static ConvertKind? KindOf(string path) => ByExtension.TryGetValue(Path.GetExtension(path), out var kind) ? kind : null;
    public static IReadOnlyList<string> Formats(ConvertKind kind) => Makes[kind];
    public static string Extension(string format) => format == "hevc" ? ".mp4" : "." + format;

    /// The choice with anything that can't be meant replaced: it may come from an edited settings file.
    public static ConvertChoice Clean(ConvertKind kind, ConvertChoice? c) => new(
        c is not null && Makes[kind].Contains(c.Format) ? c.Format : Makes[kind][0],
        c?.Quality is "best" or "balanced" or "small" ? c.Quality : "best",
        c?.Size is > 0 and <= 8000 ? c.Size : 0,
        c?.OneFile ?? false);

    /// Needs FFmpeg for certain. A picture may still need it when Windows can't open it.
    public static bool NeedsFfmpeg(ConvertKind kind, string format) => kind is ConvertKind.Video or ConvertKind.Audio || format == "webp";

    /// A name nothing has yet: "Clip.mp4", then "Clip (2).mp4".
    public static string FreeName(string folder, string name, string extension)
    {
        for (var n = 1; ; n++)
        {
            var path = Path.Combine(folder, (n == 1 ? name : $"{name} ({n})") + extension);
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
        }
    }

    // MARK: What FFmpeg says about a file

    public sealed record Track(int Index, string Type, string Codec, string Rest);
    public sealed record Media(double Seconds, List<Track> Tracks)
    {
        /// The picture that moves: not an album cover.
        public Track? Video => Tracks.FirstOrDefault(t => t.Type == "Video" && !IsCover(t));
        public Track? Cover => Tracks.FirstOrDefault(t => t.Type == "Video" && IsCover(t));
        /// Sound FFmpeg can read. An iPhone may add a second, spatial track that it can't.
        public List<Track> Audio => [.. Tracks.Where(t => t.Type == "Audio" && t.Codec is not ("none" or "unknown" or "apac"))];
        private static bool IsCover(Track t) => t.Rest.Contains("(attached pic)");
    }

    [GeneratedRegex(@"Duration: (\d+):(\d\d):(\d\d(?:\.\d+)?)")] private static partial Regex DurationLine();
    [GeneratedRegex(@"^\s*Stream #0:(\d+)(?:\[[^\]]*\])?(?:\([^)]*\))?: (Video|Audio|Subtitle): (\w+)(.*)$", RegexOptions.Multiline)] private static partial Regex StreamLine();

    /// Reads what "ffmpeg -i file" prints.
    public static Media Read(string said)
    {
        double seconds = 0;
        if (DurationLine().Match(said) is { Success: true } d)
            seconds = int.Parse(d.Groups[1].Value) * 3600 + int.Parse(d.Groups[2].Value) * 60 + double.Parse(d.Groups[3].Value, CultureInfo.InvariantCulture);
        return new(seconds, [.. StreamLine().Matches(said).Select(m => new Track(int.Parse(m.Groups[1].Value), m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value))]);
    }

    // MARK: What FFmpeg is asked for

    private static T By<T>(string quality, T best, T balanced, T small) => quality switch { "small" => small, "balanced" => balanced, _ => best };

    /// The arguments between "-i file" and the output's name, or a sentence that says why it can't be done.
    public static (List<string>? Args, string? Problem) Ask(Media media, ConvertChoice c)
    {
        var picture = c.Format is "mp4" or "hevc" or "mkv" or "webm" or "gif";
        if (picture && media.Video is null) return (null, "There is no picture in this file.");
        if (!picture && media.Audio.Count == 0) return (null, "There is no sound in this file.");
        return (picture ? Moving(media, c) : Sound(media, c), null);
    }

    private static List<string> Moving(Media media, ConvertChoice c)
    {
        var video = media.Video!;
        if (c.Format == "gif")
        {
            // Big by nature, so never above 480p.
            var filter = (IsHdr(video) ? ToSdr + "," : "") + $"fps={By(c.Quality, 20, 15, 10)}," + Shorter(c.Size is > 0 and < 480 ? c.Size : 480);
            return ["-filter_complex", $"[0:{video.Index}]{filter},split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4[o]", "-map", "[o]", "-f", "gif"];
        }
        List<string> a = ["-map", $"0:{video.Index}"];

        // A web page plays the first sound only, so .webm gets one; the others keep every track (a recording can have the voice apart).
        var sounds = c.Format == "webm" ? media.Audio.Take(1).ToList() : media.Audio;
        foreach (var s in sounds) a.AddRange(["-map", $"0:{s.Index}"]);

        // Nothing to change in the picture: it goes over as it is, in seconds and without any loss.
        var plain = video.Codec == "h264" && video.Rest.Contains("yuv420p") && !video.Rest.Contains("yuv420p10");
        var asIs = c is { Quality: "best", Size: 0 } && (plain && c.Format is "mp4" or "mkv" || c.Format == "hevc" && video.Codec == "hevc" && !IsHdr(video));
        if (asIs) a.AddRange(["-c:v", "copy"]);
        else
        {
            a.AddRange(["-vf", (IsHdr(video) ? ToSdr + "," : "") + Shorter(c.Size) + ",format=yuv420p"]);
            a.AddRange(c.Format switch
            {
                "hevc" => ["-c:v", "libx265", "-preset", "fast", "-crf", By(c.Quality, "21", "25", "29"), "-x265-params", "log-level=error"],
                "webm" => ["-c:v", "libvpx-vp9", "-crf", By(c.Quality, "24", "32", "38"), "-b:v", "0", "-deadline", "good", "-cpu-used", "4", "-row-mt", "1"],
                _ => ["-c:v", "libx264", "-preset", "veryfast", "-crf", By(c.Quality, "18", "23", "28")],
            });
        }
        if (c.Format == "hevc") a.AddRange(["-tag:v", "hvc1"]);                     // or Apple's players won't open it

        if (c.Format == "webm") a.AddRange(["-c:a", "libopus", "-ac", "2", "-b:a", By(c.Quality, "160k", "128k", "96k")]);
        else
            for (var i = 0; i < sounds.Count; i++)
                a.AddRange(c.Quality == "best" && sounds[i].Codec is "aac" or "mp3" ? [$"-c:a:{i}", "copy"] : [$"-c:a:{i}", "aac", $"-b:a:{i}", By(c.Quality, "256k", "160k", "128k")]);
        return [.. a, .. c.Format switch { "mkv" => new[] { "-f", "matroska" }, "webm" => ["-f", "webm"], _ => ["-movflags", "+faststart", "-f", "mp4"] }];
    }

    private static List<string> Sound(Media media, ConvertChoice c)
    {
        var sound = media.Audio[0];
        List<string> a = ["-map", $"0:{sound.Index}"];
        if (media.Cover is { Codec: "mjpeg" or "png" } cover && c.Format is "mp3" or "m4a" or "flac")
            a.AddRange(["-map", $"0:{cover.Index}", "-c:v", "copy", "-disposition:v", "attached_pic"]);
        a.AddRange(c.Format switch
        {
            "mp3" => ["-c:a", "libmp3lame", "-b:a", By(c.Quality, "320k", "192k", "128k"), "-f", "mp3"],
            // An .m4a from a video usually holds the very same sound.
            "m4a" => c.Quality == "best" && sound.Codec == "aac" ? ["-c:a", "copy", "-f", "ipod"] : ["-c:a", "aac", "-b:a", By(c.Quality, "256k", "160k", "96k"), "-f", "ipod"],
            "wav" => ["-c:a", sound.Rest.Contains("(24 bit)") || sound.Codec == "pcm_s24le" ? "pcm_s24le" : "pcm_s16le", "-f", "wav"],
            "flac" => ["-c:a", "flac", "-f", "flac"],
            _ => ["-c:a", "libopus", "-ac", "2", "-b:a", By(c.Quality, "160k", "112k", "64k"), "-f", "opus"],
        });
        return a;
    }

    /// Never larger than it is, and always even numbers, because most video formats need them.
    private static string Shorter(int most) => most <= 0 ? "scale=trunc(iw/2)*2:trunc(ih/2)*2"
        : $"scale=w='if(gt(iw,ih),-2,trunc(min(iw,{most})/2)*2)':h='if(gt(iw,ih),trunc(min(ih,{most})/2)*2,-2)'";

    /// iPhones film in HDR. Without this the colours come out grey and flat.
    private static bool IsHdr(Track v) => HdrColours().IsMatch(v.Rest);
    [GeneratedRegex(@"bt2020\w*/bt2020/(arib-std-b67|smpte2084)")] private static partial Regex HdrColours();
    private const string ToSdr = "zscale=t=linear:npl=203,format=gbrpf32le,zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p";

    /// The reason among FFmpeg's last words, in words for a person.
    public static string Why(string said)
    {
        bool Has(string s) => said.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("No space left")) return "The drive is full.";
        if (Has("Permission denied")) return "Windows doesn't let Grim read or write there.";
        if (Has("moov atom not found") || Has("Invalid data found") || Has("End of file")) return "The file is damaged, or isn't what its name says.";
        return "FFmpeg couldn't convert it.";
    }
}
