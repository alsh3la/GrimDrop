using System.Text;
using System.Text.Json.Serialization;

namespace Drop;

/// One row of a folder listing sent to a paired device.
public sealed class FsEntry
{
    [JsonPropertyName("n")] public required string Name { get; init; }
    [JsonPropertyName("d")] public bool IsFolder { get; init; }
    [JsonPropertyName("s")] public long? Size { get; init; }
    [JsonPropertyName("m")] public long? Modified { get; init; }      // ms since 1970
    [JsonPropertyName("p")] public string? Path { get; init; }        // full path, only for the top level (roots)
}

/// Browsing this PC's files from Grim on iPhone: listing folders and picking files to download.
/// Only inside the allowed places (your user folders, or every drive if chosen); hidden and system files,
/// and links/junctions, are never shown or followed.
public static class PcFiles
{
    private const int MaxJsonBytes = 240_000;                       // a record holds 256 KB + 64 KB

    /// The places a device may open: user folders (Desktop, Documents…) and, with `drives`, every ready drive.
    public static List<FsEntry> Roots(bool drives, string receiveDir)
    {
        var roots = new List<FsEntry>();
        void Add(string name, string? path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            if (roots.Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase))) return;
            roots.Add(new FsEntry { Name = name, IsFolder = true, Path = path });
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add("Downloads", System.IO.Path.Combine(profile, "Downloads"));
        Add("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Add("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        Add("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        Add("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        Add("Received (Grim)", receiveDir);
        if (drives)
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                    var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel;
                    Add($"{label} ({d.Name.TrimEnd('\\')})", d.RootDirectory.FullName);
                }
                catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
            }
        return roots;
    }

    /// Full, checked path inside one of the roots, or null. Refuses ".." tricks and any link along the way.
    public static string? Resolve(string? requested, List<FsEntry> roots)
    {
        if (string.IsNullOrWhiteSpace(requested)) return null;
        string full;
        try { full = System.IO.Path.GetFullPath(requested); } catch { return null; }
        foreach (var root in roots)
        {
            var r = System.IO.Path.TrimEndingDirectorySeparator(root.Path!);
            // A drive root keeps its separator ("C:\\"); other roots get one added.
            var prefix = r.EndsWith(System.IO.Path.DirectorySeparatorChar) ? r : r + System.IO.Path.DirectorySeparatorChar;
            var inside = string.Equals(full, r, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            if (!inside) continue;
            // Every folder between the root and the target must be a real folder, not a link.
            var current = full;
            while (current.Length > r.Length)
            {
                try
                {
                    var attrs = File.GetAttributes(current);
                    if (attrs.HasFlag(FileAttributes.ReparsePoint) || attrs.HasFlag(FileAttributes.System)) return null;
                }
                catch { return null; }
                current = System.IO.Path.GetDirectoryName(current) ?? "";
            }
            return full;
        }
        return null;
    }

    /// Folders first, then files, by name; cut short to fit in one record. Returns the entries and a note when cut.
    public static (List<FsEntry> Entries, string? Note) List(string folder)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };
        var dir = new DirectoryInfo(folder);
        var all = dir.EnumerateFileSystemInfos("*", options)
            .OrderBy(i => i is FileInfo)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var entries = new List<FsEntry>();
        var bytes = 0;
        foreach (var info in all)
        {
            FsEntry entry;
            try
            {
                entry = new FsEntry
                {
                    Name = info.Name,
                    IsFolder = info is DirectoryInfo,
                    Size = info is FileInfo f ? f.Length : null,
                    Modified = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                };
            }
            catch { continue; }
            bytes += Encoding.UTF8.GetByteCount(info.Name) + 60;
            if (bytes > MaxJsonBytes)
                return (entries, $"Showing the first {entries.Count} of {all.Count} items.");
            entries.Add(entry);
        }
        return (entries, null);
    }
}
