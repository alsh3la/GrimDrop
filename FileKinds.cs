using System.Text.RegularExpressions;

namespace Drop;

/// What a file is, by its extension. The numbers are saved in files.db: add new ones at the end.
public enum FileKind { Other = 0, Picture = 1, Video = 2, Audio = 3, Document = 4, Archive = 5, App = 6 }

/// Sorting files into kinds, and what the file index leaves out.
public static partial class FileKinds
{
    private static readonly Dictionary<string, FileKind> Known = Build(
        (FileKind.Picture, "jpg jpeg jfif png gif bmp webp heic heif avif tif tiff svg ico psd raw dng cr2 cr3 nef arw orf rw2 jxl"),
        (FileKind.Video, "mp4 m4v mov mkv avi wmv webm flv mpg mpeg m2ts mts 3gp ogv vob"),
        (FileKind.Audio, "mp3 m4a aac flac wav ogg opus wma aiff aif alac amr mid midi m4b"),
        (FileKind.Document, "pdf doc docx docm odt rtf txt md xls xlsx xlsm ods csv ppt pptx ppsx odp epub mobi azw3 pages numbers key one xps"),
        (FileKind.Archive, "zip rar 7z tar gz tgz bz2 xz zst iso img cab dmg"),
        (FileKind.App, "exe msi msix msixbundle appx appxbundle appinstaller apk ipa"));

    private static Dictionary<string, FileKind> Build(params (FileKind Kind, string Extensions)[] groups)
    {
        var known = new Dictionary<string, FileKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var (kind, extensions) in groups)
            foreach (var e in extensions.Split(' ')) known.Add("." + e, kind);
        return known;
    }

    public static FileKind Of(string name) => Known.GetValueOrDefault(Path.GetExtension(name));

    private static readonly string[] ShotNames = ["screenshot", "screen shot", "text grab ", "لقطة شاشة", "لقطة الشاشة"];
    private static readonly string[] ShotFolders = ["screenshots", "لقطات الشاشة", "لقطات شاشة"];

    /// A picture in a Screenshots folder (Windows, Steam, most games), or with the name Windows, macOS and Grim give them.
    /// Also what Game Bar and NVIDIA save, and an iPhone's IMG_1234.PNG (its photos are HEIC or JPG).
    public static bool IsScreenshot(string folder, string name) =>
        Of(name) == FileKind.Picture
        && (GameOf(folder, name) is not null || PhoneShot().IsMatch(name) || ShotNames.Any(s => name.StartsWith(s, StringComparison.OrdinalIgnoreCase))
            || folder.Split('\\', '/').Any(part => ShotFolders.Contains(part, StringComparer.OrdinalIgnoreCase)));

    [GeneratedRegex(@"^IMG_\d{4,}( ?\(\d+\))?\.PNG$", RegexOptions.IgnoreCase)] private static partial Regex PhoneShot();
    // "Hollow Knight Screenshot 2026.12.29 - 20.15.09.11.png" (NVIDIA), "Hollow Knight 2026-12-29 20-15-09.png" and "Hollow Knight 12_29_2026 8_15_09 PM.png" (Game Bar)
    [GeneratedRegex(@"^(?<game>.+?)[ _-]+(Screenshot |Recording )?(\d{4}[-_.]\d{1,2}[-_.]\d{1,2}|\d{1,2}[-_.]\d{1,2}[-_.]\d{4})[ _-]", RegexOptions.IgnoreCase)] private static partial Regex GameName();
    [GeneratedRegex(@"[\\/]760[\\/]remote[\\/](?<id>\d+)[\\/]screenshots", RegexOptions.IgnoreCase)] private static partial Regex SteamShots();

    private static readonly string[] CaptureFolders = ["Captures", "NVIDIA", "ShadowPlay"];

    /// The game a screenshot or clip was made in, from the name and folder Steam, Game Bar, NVIDIA and Grim give it.
    public static string? GameOf(string folder, string name, Func<string, string?>? steam = null)
    {
        if (Of(name) is not (FileKind.Picture or FileKind.Video)) return null;
        if (SteamShots().Match(folder) is { Success: true } s) return steam?.Invoke(s.Groups["id"].Value) ?? $"Steam game {s.Groups["id"].Value}";
        var parts = folder.Split('\\', '/');
        var captures = parts.Any(p => CaptureFolders.Contains(p, StringComparer.OrdinalIgnoreCase));
        if (GameName().Match(name) is not { Success: true } m || !(captures || name.Contains(" Screenshot ", StringComparison.OrdinalIgnoreCase)
            || (name.Contains(" Recording ", StringComparison.OrdinalIgnoreCase) && parts.Contains("Screen Recordings", StringComparer.OrdinalIgnoreCase)))) return null;
        var game = m.Groups["game"].Value.Trim();
        // NVIDIA's clips are named after the game too, and both name the desktop when no game is open.
        return ShotNames.Any(x => game.StartsWith(x.Trim(), StringComparison.OrdinalIgnoreCase)) || game.Equals("Desktop", StringComparison.OrdinalIgnoreCase) || game.Equals("Screen", StringComparison.OrdinalIgnoreCase) ? null : game;
    }

    // MARK: Left out

    /// Unfinished downloads, temporary files, shortcuts and what is locked in the vault.
    private static readonly HashSet<string> SkippedFiles = new(StringComparer.OrdinalIgnoreCase)
        { ".tmp", ".temp", ".crdownload", ".part", ".partial", ".download", ".opdownload", ".lnk", ".url", ".grimlock" };

    /// Developer folders and game libraries: thousands of files nobody looks for one by one.
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", "__pycache__", "$RECYCLE.BIN", "System Volume Information", "steamapps", "SteamLibrary", "XboxGames", "Epic Games", "Riot Games", "GOG Games", "WindowsApps", "WpSystem" };

    private static readonly string[] GameFolders = ["steamapps", "XboxGames", "Epic Games", "Riot Games", "GOG Games", "WindowsApps"];

    /// Part of an installed game: deleting it breaks the game, uninstalling is the way.
    public static bool OfGame(string path) => path.Split('\\', '/').Any(p => GameFolders.Contains(p, StringComparer.OrdinalIgnoreCase));

    private const FileAttributes Never = FileAttributes.Hidden | FileAttributes.System;

    public static bool SkipFile(string name, FileAttributes attributes) =>
        (attributes & Never) != 0 || name.StartsWith('.') || name.StartsWith("~$") || SkippedFiles.Contains(Path.GetExtension(name));

    /// `excluded`: full paths that are never scanned (Windows, Program Files…).
    public static bool SkipFolder(string path, FileAttributes attributes, IReadOnlyCollection<string> excluded)
    {
        var name = Path.GetFileName(path);
        if ((attributes & Never) != 0 || name.StartsWith('.') || SkippedFolders.Contains(name)) return true;
        if (name.Equals("thumbnails", StringComparison.OrdinalIgnoreCase) && SteamShots().IsMatch(path)) return true;      // Steam's own small copies
        if (excluded.Any(e => string.Equals(e, path, StringComparison.OrdinalIgnoreCase))) return true;
        // A link or junction leads somewhere else, maybe in a circle. OneDrive's folders are marked the same way but have no target.
        if (attributes.HasFlag(FileAttributes.ReparsePoint) && IsLink(path)) return true;
        // Build output, but only next to a project: "bin" can be anybody's folder.
        if (name.Equals("bin", StringComparison.OrdinalIgnoreCase) || name.Equals("obj", StringComparison.OrdinalIgnoreCase))
            try { return Path.GetDirectoryName(path) is { } parent && Directory.EnumerateFiles(parent, "*.*proj").Any(); } catch { return true; }
        return false;
    }

    public static bool IsLink(string path)
    {
        try { return new DirectoryInfo(path).LinkTarget is not null; } catch { return true; }
    }

    /// The file's contents are only in the cloud (OneDrive): reading it would download it.
    public static bool CloudOnly(FileAttributes attributes) =>
        ((int)attributes & 0x0040_0000) != 0 || attributes.HasFlag(FileAttributes.Offline);     // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS
}

/// What Windows knows about a video or a song. Words: the text in a screenshot.
public sealed record FileFacts(string? Title = null, string? Artist = null, string? Album = null, int Track = 0, double Seconds = 0, int Width = 0, int Height = 0, string? Words = null);
