using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Drop;

/// A file or folder the user starred or tagged.
public sealed class FileMark
{
    public string Path { get; set; } = "";
    /// Windows' own number for the file: stays the same when it's renamed or moved on its drive.
    public string? Key { get; set; }
    public long Size { get; set; }
    public long Date { get; set; }
    public bool Star { get; set; }
    public List<string> Tags { get; set; } = [];
    /// Since when it can't be found.
    public DateTime? Missing { get; set; }
}

public sealed class FileTag { public string Name { get; set; } = ""; public string Color { get; set; } = "violet"; }

/// Tags and favorites. They live in files.json, not in the files, and follow a file that is renamed or moved.
/// `keyOf`: path → Windows' number for it. `pathOf`: the other way round. `find`: files with this name and size.
public sealed class FileMarks(Func<string, string?> keyOf, Func<string, string, string?> pathOf, Func<string, long, IEnumerable<string>> find)
{
    public const int KeepDays = 90;

    private readonly Lock _lock = new();
    private Dictionary<string, FileMark> _marks = new(StringComparer.OrdinalIgnoreCase);

    /// Tags or places changed: save them.
    public event Action? Changed;

    public void Load(IEnumerable<FileMark>? marks)
    {
        lock (_lock)
        {
            _marks = new(StringComparer.OrdinalIgnoreCase);
            foreach (var m in marks ?? []) if (m.Path.Length > 0) _marks[m.Path] = m;
        }
    }

    public List<FileMark> All() { lock (_lock) return _marks.Values.OrderBy(m => m.Path, StringComparer.OrdinalIgnoreCase).ToList(); }

    public (bool Star, List<string> Tags) Of(string path) { lock (_lock) return _marks.TryGetValue(path, out var m) ? (m.Star, m.Tags.ToList()) : (false, []); }

    /// Files and folders with this tag; "" = the starred ones.
    public List<string> With(string tag)
    {
        lock (_lock) return _marks.Values.Where(m => m.Missing is null && (tag.Length == 0 ? m.Star : m.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))).Select(m => m.Path).ToList();
    }

    public int Missing { get { lock (_lock) return _marks.Values.Count(m => m.Missing is not null); } }

    /// A marked file isn't where it was, and nobody has looked for it yet.
    public bool AnyLost() => All().Any(m => m.Missing is null && !Exists(m.Path));

    public void Star(IEnumerable<string> paths, bool on) => Change(paths, m => m.Star = on);

    public void Tag(IEnumerable<string> paths, string tag, bool on) => Change(paths, m =>
    {
        m.Tags.RemoveAll(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase));
        if (on) m.Tags.Add(tag);
    });

    private void Change(IEnumerable<string> paths, Action<FileMark> change)
    {
        lock (_lock)
            foreach (var path in paths)
            {
                if (!_marks.TryGetValue(path, out var m)) { m = new FileMark { Path = path }; Note(m); }
                change(m);
                if (m.Star || m.Tags.Count > 0) _marks[path] = m; else _marks.Remove(path);
            }
        Changed?.Invoke();
    }

    public void RenameTag(string from, string? to)
    {
        lock (_lock)
            foreach (var m in _marks.Values.ToList())
            {
                if (m.Tags.RemoveAll(t => t.Equals(from, StringComparison.OrdinalIgnoreCase)) == 0) continue;
                if (to is not null && !m.Tags.Contains(to, StringComparer.OrdinalIgnoreCase)) m.Tags.Add(to);
                if (!m.Star && m.Tags.Count == 0) _marks.Remove(m.Path);
            }
        Changed?.Invoke();
    }

    /// Something was renamed or moved, with what is in it when it's a folder.
    public void Moved(string from, string to)
    {
        var any = false;
        lock (_lock)
            foreach (var m in _marks.Values.Where(m => FileIndex.Inside(m.Path, from, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                var path = to + m.Path[from.Length..];
                // Saving in many programs is "rename the old one away, put a new one there": the name keeps the tag.
                if (Exists(m.Path) || !Exists(path)) continue;
                Move(m, path);
                any = true;
            }
        if (any) Changed?.Invoke();
    }

    /// Looks for the ones that aren't where they were. Takes a moment: not for the UI thread.
    public void Check(DateTime now)
    {
        var any = false;
        foreach (var m in All())
        {
            if (Exists(m.Path))
            {
                var (key, size, date) = (m.Key, m.Size, m.Date);
                lock (_lock) { any |= m.Missing is not null; m.Missing = null; Note(m); }
                any |= key != m.Key || size != m.Size || date != m.Date;
                continue;
            }
            var found = m.Key is null ? null : pathOf(m.Path, m.Key);
            if (found is null && m.Size > 0)
            {
                // On another drive it has another number. The same name, size and date in one single place is it; two places could be anything.
                var same = find(System.IO.Path.GetFileName(m.Path), m.Size).Where(p => Exists(p) && Math.Abs(DateOf(p) - m.Date) < 3000).Take(2).ToList();
                if (same.Count == 1) found = same[0];
            }
            lock (_lock)
            {
                if (found is not null && !found.Equals(m.Path, StringComparison.OrdinalIgnoreCase)) { Move(m, found); any = true; }
                else if (m.Missing is null) { m.Missing = now; any = true; }
                else if ((now - m.Missing.Value).TotalDays > KeepDays) { _marks.Remove(m.Path); any = true; }
            }
        }
        if (any) Changed?.Invoke();
    }

    private void Move(FileMark m, string path)
    {
        _marks.Remove(m.Path);
        if (_marks.TryGetValue(path, out var there))           // both had tags
        {
            m.Star |= there.Star;
            m.Tags = m.Tags.Union(there.Tags, StringComparer.OrdinalIgnoreCase).ToList();
        }
        m.Path = path;
        m.Missing = null;
        Note(m);
        _marks[path] = m;
    }

    private void Note(FileMark m)
    {
        m.Key = keyOf(m.Path);
        if (!File.Exists(m.Path)) return;
        m.Size = new FileInfo(m.Path).Length;
        m.Date = DateOf(m.Path);
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    private static long DateOf(string path) => new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds();
}

/// Windows' number for a file on its drive.
public static class FileKeys
{
    // Windows packs these to 4 bytes: with .NET's usual 8 every field after the first would be read from the wrong place.
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct Info { public uint Attributes; public long Created, Used, Written; public uint Volume, SizeHigh, SizeLow, Links, High, Low; }
    [StructLayout(LayoutKind.Sequential)] private struct Descriptor { public uint Size; public uint Type; public long Id, Unused; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint how, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetFileInformationByHandle(SafeFileHandle file, out Info info);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeFileHandle OpenFileById(SafeFileHandle volume, ref Descriptor id, uint access, uint share, IntPtr security, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint size, uint flags);

    private const uint AnyShare = 7, Existing = 3, BackupSemantics = 0x0200_0000, NoRecall = 0x0010_0000;

    private static SafeFileHandle Open(string path) => CreateFile(path, 0, AnyShare, IntPtr.Zero, Existing, BackupSemantics | NoRecall, IntPtr.Zero);

    public static string? Of(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var file = Open(path);
        return !file.IsInvalid && GetFileInformationByHandle(file, out var i) ? $"{i.Volume:X8}-{((ulong)i.High << 32) | i.Low:X}" : null;
    }

    /// Where the file with this number is now, on the drive it was on.
    public static string? Find(string was, string key)
    {
        if (!OperatingSystem.IsWindows() || Path.GetPathRoot(was) is not { Length: > 0 } root || key.Split('-') is not [var volume, var number]) return null;
        try
        {
            using var drive = Open(root);
            if (drive.IsInvalid || !GetFileInformationByHandle(drive, out var i) || i.Volume.ToString("X8") != volume) return null;
            var id = new Descriptor { Size = 24, Type = 0, Id = Convert.ToInt64(number, 16) };
            using var file = OpenFileById(drive, ref id, 0, AnyShare, IntPtr.Zero, BackupSemantics | NoRecall);
            if (file.IsInvalid) return null;
            var path = new StringBuilder(33000);
            if (GetFinalPathNameByHandle(file, path, (uint)path.Capacity, 0) is 0 or > 32999) return null;
            var full = path.ToString();
            full = full.StartsWith(@"\\?\UNC\") ? @"\\" + full[8..] : full.StartsWith(@"\\?\") ? full[4..] : full;
            return full.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase) ? null : full;      // deleted, not moved
        }
        catch { return null; }
    }
}
