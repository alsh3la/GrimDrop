namespace Drop;

/// What a file is, by its extension. The numbers are saved in files.db: add new ones at the end.
public enum FileKind { Other = 0, Picture = 1, Video = 2, Audio = 3, Document = 4, Archive = 5, App = 6 }

/// Sorting files into kinds, and what the file index leaves out.
public static class FileKinds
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
    public static bool IsScreenshot(string folder, string name) =>
        Of(name) == FileKind.Picture
        && (ShotNames.Any(s => name.StartsWith(s, StringComparison.OrdinalIgnoreCase))
            || folder.Split('\\', '/').Any(part => ShotFolders.Contains(part, StringComparer.OrdinalIgnoreCase)));

    // MARK: Left out

    /// Unfinished downloads, temporary files and shortcuts.
    private static readonly HashSet<string> SkippedFiles = new(StringComparer.OrdinalIgnoreCase)
        { ".tmp", ".temp", ".crdownload", ".part", ".partial", ".download", ".opdownload", ".lnk", ".url" };

    /// Developer folders and game libraries: thousands of files nobody looks for one by one.
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", "__pycache__", "$RECYCLE.BIN", "System Volume Information", "steamapps", "SteamLibrary", "XboxGames", "Epic Games", "Riot Games", "GOG Games", "WindowsApps", "WpSystem" };

    private const FileAttributes Never = FileAttributes.Hidden | FileAttributes.System;

    public static bool SkipFile(string name, FileAttributes attributes) =>
        (attributes & Never) != 0 || name.StartsWith('.') || name.StartsWith("~$") || SkippedFiles.Contains(Path.GetExtension(name));

    /// `excluded`: full paths that are never scanned (Windows, Program Files…).
    public static bool SkipFolder(string path, FileAttributes attributes, IReadOnlyCollection<string> excluded)
    {
        var name = Path.GetFileName(path);
        if ((attributes & Never) != 0 || name.StartsWith('.') || SkippedFolders.Contains(name)) return true;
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
