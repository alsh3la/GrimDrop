using System.Globalization;
using System.IO.Enumeration;

namespace Drop;

/// Ids for files and folders that aren't in the index: negative, and good until Grim closes. The page names everything by id.
public sealed class PathIds
{
    private readonly Dictionary<string, long> _ids = new(StringComparer.Ordinal);
    private readonly List<string> _paths = [];

    public long For(string path)
    {
        lock (_ids)
        {
            if (_ids.TryGetValue(path, out var id)) return id;
            _paths.Add(path);
            return _ids[path] = -_paths.Count;
        }
    }

    public string? Path(long id) { lock (_ids) return id < 0 && -id <= _paths.Count ? _paths[(int)-id - 1] : null; }
}

/// One folder as it is on the disk right now, for the Folders tab. Only looks: nothing here changes a file.
public sealed class FolderView(PathIds ids) : IDisposable
{
    private sealed record Loaded(string Folder, bool Hidden, List<IndexedFile> Items, string? Error);

    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _turn = new(1);
    private Loaded? _now;
    private FileSystemWatcher? _watcher;
    private Timer? _soon;
    private CancellationTokenSource _reading = new();
    private (string Key, List<IndexedFile> Items)? _sorted;

    /// Something in the open folder changed. Not on the UI thread.
    public event Action? Changed;
    public long Revision { get; private set; }

    /// Names the way Explorer sorts them: "2" before "10".
    public static readonly StringComparer Names = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    public async Task<FileList> ListAsync(FileQuery q, bool hidden)
    {
        var items = await ItemsAsync(q, hidden);
        return new FileList(items.Items.Skip(q.Offset).Take(Math.Clamp(q.Limit, 1, 500)).ToList(), items.Items.Count, items.Items.Sum(i => i.Size), null, items.Error);
    }

    public async Task<List<long>> IdsAsync(FileQuery q, bool hidden, int from, int count) =>
        (await ItemsAsync(q, hidden)).Items.Skip(from).Take(count).Select(i => i.Id).ToList();

    /// Where the next name that starts with these letters is, from `after` on and then from the top; -1 when there is none.
    public async Task<int> FindAsync(FileQuery q, bool hidden, string start, int after)
    {
        var items = (await ItemsAsync(q, hidden)).Items;
        for (var i = 0; i < items.Count; i++)
        {
            var at = (Math.Max(0, after) + i) % items.Count;
            if (items[at].Name.StartsWith(start, StringComparison.CurrentCultureIgnoreCase)) return at;
        }
        return -1;
    }

    private async Task<(List<IndexedFile> Items, string? Error)> ItemsAsync(FileQuery q, bool hidden)
    {
        var folder = q.Folder ?? "";
        CancellationToken stop;
        lock (_lock)
        {
            // Another folder: whatever is still being read (a slow network drive) isn't needed any more.
            if (_now?.Folder != folder) { _reading.Cancel(); _reading = new(); }
            stop = _reading.Token;
        }
        Loaded now;
        await _turn.WaitAsync(stop);
        try
        {
            if (_now is { } n && n.Folder == folder && n.Hidden == hidden) now = n;
            else
            {
                Watch(folder);                                 // first, so nothing slips in between
                var reading = Task.Run(() => Read(folder, hidden, stop), stop);
                now = await reading.WaitAsync(stop);           // Windows can hang on a dead network drive: don't hang with it
                _now = now;
                _sorted = null;
            }
        }
        finally { _turn.Release(); }

        var key = $"{q.Sort}|{q.Descending}|{q.Text}";
        lock (_lock)
        {
            if (_sorted is { } s && s.Key == key && ReferenceEquals(_now, now)) return (s.Items, now.Error);
            var words = q.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var list = now.Items.Where(i => words.All(w => i.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase))).ToList();
            list.Sort((a, b) =>
            {
                if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;          // folders first, whichever way it's sorted
                var by = q.Sort switch { "size" => a.Size.CompareTo(b.Size), "date" => a.Date.CompareTo(b.Date), _ => 0 };
                if (by == 0) return Names.Compare(a.Name, b.Name) * (q.Sort == "name" && q.Descending ? -1 : 1);
                return q.Descending ? -by : by;
            });
            if (ReferenceEquals(_now, now)) _sorted = (key, list);
            return (list, now.Error);
        }
    }

    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false };

    private Loaded Read(string folder, bool hidden, CancellationToken stop)
    {
        var items = new List<IndexedFile>();
        try
        {
            foreach (var item in new FileSystemEnumerable<IndexedFile>(folder, (ref FileSystemEntry e) => Item(folder, e.FileName.ToString(), e.IsDirectory, e.IsDirectory ? 0 : e.Length, e.LastWriteTimeUtc, e.Attributes), Everything))
            {
                stop.ThrowIfCancellationRequested();
                // Windows' own hidden system files (desktop.ini, pagefile.sys) stay out even then, like in Explorer.
                if (item.Hidden && !hidden || item.Size < 0) continue;
                items.Add(item with { Id = ids.For(item.Path) });
            }
            return new Loaded(folder, hidden, items, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (DirectoryNotFoundException) { return new Loaded(folder, hidden, [], "This folder isn't there any more."); }
        catch (UnauthorizedAccessException) { return new Loaded(folder, hidden, [], "Windows doesn't let you open this folder."); }
        catch (Exception ex) when (ex is IOException or System.Security.SecurityException or ArgumentException) { return new Loaded(folder, hidden, [], "This folder can't be opened right now."); }
    }

    private static IndexedFile Item(string folder, string name, bool isFolder, long size, DateTimeOffset modified, FileAttributes a)
    {
        const FileAttributes system = FileAttributes.Hidden | FileAttributes.System;
        return new IndexedFile(0, name, folder, (a & system) == system ? -1 : size, modified.ToUnixTimeMilliseconds(), isFolder ? FileKind.Other : FileKinds.Of(name), false, FileKinds.CloudOnly(a), null)
        { IsFolder = isFolder, Hidden = a.HasFlag(FileAttributes.Hidden) || name.StartsWith('.') };
    }

    /// One file or folder by its path, or null when it isn't there.
    public IndexedFile? Item(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            if (!info.Exists) return null;
            var item = Item(Path.GetDirectoryName(path) ?? "", info.Name, info is DirectoryInfo, info is FileInfo f ? f.Length : 0, info.LastWriteTimeUtc, info.Attributes);
            return item with { Id = ids.For(path), Size = Math.Max(0, item.Size) };
        }
        catch { return null; }
    }

    /// The folders in a folder, for the tree.
    public static List<string> Folders(string folder, bool hidden)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = FileAttributes.System | (hidden ? 0 : FileAttributes.Hidden), IgnoreInaccessible = true })
                .Where(d => hidden || !d.Name.StartsWith('.')).Select(d => d.FullName).Order(Names).Take(1000).ToList();
        }
        catch { return []; }
    }

    private void Watch(string folder)
    {
        _watcher?.Dispose();
        _watcher = null;
        try
        {
            var w = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite };
            w.Created += Old; w.Deleted += Old; w.Changed += Old; w.Renamed += Old;
            w.Error += (_, _) => Forget();
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch { }                                              // a folder that can't be watched can still be read again by hand
        void Old(object _, FileSystemEventArgs e)
        {
            lock (_lock) { _soon ??= new Timer(_ => Forget()); _soon.Change(250, Timeout.Infinite); }      // a copy sends many: once is enough
        }
    }

    /// The folder is read again when the page asks.
    public void Forget()
    {
        _now = null;
        Revision++;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _reading.Cancel();
        _watcher?.Dispose();
        _soon?.Dispose();
    }
}
