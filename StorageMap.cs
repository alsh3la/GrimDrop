using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text.Json;

namespace Drop;

/// What fills a drive: every folder with its size, the largest files, and what grew since the last look. Only names and sizes are read.
public sealed class StorageMap
{
    /// Files of at least this size are shown one by one, the rest as "smaller files" of their folder.
    private const long OwnFile = 10_000_000, Noted = 100_000_000;
    private const int NotedDepth = 4;

    public sealed class Node(string name, bool folder)
    {
        public readonly string Name = name;
        public readonly bool Folder = folder;
        public long Size, Files;
        public List<Node>? Inside;
    }

    public sealed record Item(string Name, string Path, long Size, long Files, bool Folder);
    public sealed record Part(string Path, long Size, long Files, List<Item> Items, long RestSize, long RestFiles);
    public sealed record Growth(string Path, long By, long Size);
    public sealed class Look { public DateTime At { get; set; } public Dictionary<string, long> Folders { get; set; } = []; }

    public string Root { get; private init; } = "";
    public DateTime At { get; private init; }
    public int Closed { get; private set; }
    public List<Item> Largest { get; private set; } = [];
    private Node _top = new("", true);

    /// Looks through a whole drive or folder. `progress`: files and bytes so far.
    public static StorageMap Scan(string root, Action<long, long>? progress, CancellationToken stop)
    {
        var map = new StorageMap { Root = root, At = DateTime.Now };
        long files = 0, bytes = 0, told = Environment.TickCount64;
        var largest = new PriorityQueue<Item, long>();
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false };

        // Several folders at a time: the disk answers one question at a time slowly, but many together quickly.
        // Not by calling itself: folders can be nested deeper than the stack.
        var top = new Node(root, true);
        var order = new List<(Node Node, Node? Parent)> { (top, null) };
        var todo = new Stack<(Node Node, string Path)>([(top, root)]);
        var gate = new object();
        var busy = 0;
        Exception? failed = null;

        void Work()
        {
            while (true)
            {
                (Node Node, string Path) now;
                lock (gate)
                {
                    while (todo.Count == 0 && busy > 0 && failed is null) Monitor.Wait(gate);
                    if (todo.Count == 0 || failed is not null) return;
                    now = todo.Pop();
                    busy++;
                }
                var folders = new List<(Node Node, string Path)>();
                var large = new List<Item>();
                long size = 0;
                var closed = false;
                try
                {
                    stop.ThrowIfCancellationRequested();
                    foreach (var (name, folder, length, attributes) in new FileSystemEnumerable<(string, bool, long, FileAttributes)>(now.Path,
                                 (ref FileSystemEntry e) => (e.FileName.ToString(), e.IsDirectory, e.IsDirectory ? 0 : e.Length, e.Attributes), options))
                    {
                        stop.ThrowIfCancellationRequested();        // one folder alone can take a minute on a slow disk
                        if (folder)
                        {
                            var path = Path.Combine(now.Path, name);
                            if (attributes.HasFlag(FileAttributes.ReparsePoint) && FileKinds.IsLink(path)) continue;         // counted where it really is
                            var node = new Node(name, true);
                            (now.Node.Inside ??= []).Add(node);
                            folders.Add((node, path));
                            continue;
                        }
                        now.Node.Files++;
                        if (FileKinds.CloudOnly(attributes)) continue;                      // takes no room here
                        size += length;
                        if (length < OwnFile) continue;
                        (now.Node.Inside ??= []).Add(new Node(name, false) { Size = length, Files = 1 });
                        large.Add(new Item(name, Path.Combine(now.Path, name), length, 1, false));
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { closed = true; }
                catch (Exception ex) { lock (gate) failed ??= ex; }
                now.Node.Size = size;
                (long Files, long Bytes)? tell = null;
                lock (gate)
                {
                    busy--;
                    if (closed) map.Closed++;
                    files += now.Node.Files;
                    bytes += size;
                    foreach (var f in folders) { order.Add((f.Node, now.Node)); todo.Push(f); }
                    foreach (var item in large)
                        if (largest.Count < 200) largest.Enqueue(item, item.Size);
                        else largest.EnqueueDequeue(item, item.Size);
                    if (Environment.TickCount64 - told > 300) { told = Environment.TickCount64; tell = (files, bytes); }
                    Monitor.PulseAll(gate);
                }
                if (tell is { } t) progress?.Invoke(t.Files, t.Bytes);
            }
        }

        var workers = Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount, 2, 8)).Select(_ => Task.Factory.StartNew(Work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        Task.WaitAll(workers);
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed);
        // A folder always comes after the one it is in, so from the end every size is complete when it's added.
        for (var i = order.Count - 1; i > 0; i--) { order[i].Parent!.Size += order[i].Node.Size; order[i].Parent!.Files += order[i].Node.Files; }
        while (largest.TryDequeue(out var item, out _)) map.Largest.Add(item);
        map.Largest.Reverse();
        map._top = top;
        progress?.Invoke(files, bytes);
        return map;
    }

    /// One folder of it, the largest things first. Null when the scan didn't come across it.
    public Part? In(string path, int count = 48)
    {
        var node = _top;
        var under = Path.GetRelativePath(Root, path);
        if (under != ".")
            foreach (var name in under.Split(Path.DirectorySeparatorChar))
            {
                node = node.Inside?.FirstOrDefault(n => n.Folder && n.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (node is null) return null;
            }
        var items = (node.Inside ?? []).Where(n => n.Size > 0).OrderByDescending(n => n.Size).Take(count).Select(n => new Item(n.Name, Path.Combine(path, n.Name), n.Size, n.Files, n.Folder)).ToList();
        return new Part(path, node.Size, node.Files, items, node.Size - items.Sum(i => i.Size), node.Files - items.Sum(i => i.Files));
    }

    // MARK: What grew

    /// The sizes worth remembering until the next look.
    public Look Remember()
    {
        var look = new Look { At = At };
        void Add(Node n, string path, int depth)
        {
            if (n.Size < Noted) return;
            look.Folders[path] = n.Size;
            if (depth < NotedDepth) foreach (var sub in n.Inside ?? []) if (sub.Folder) Add(sub, Path.Combine(path, sub.Name), depth + 1);
        }
        Add(_top, Root, 0);
        return look;
    }

    /// Folders that grew by 100 MB or more, the most first. A folder that only grew because of one in it isn't named too.
    public static List<Growth> Grew(Look before, Look now)
    {
        var grew = now.Folders.Select(f => new Growth(f.Key, f.Value - before.Folders.GetValueOrDefault(f.Key), f.Value)).Where(g => g.By >= Noted).ToList();
        return grew.Where(g => !grew.Any(sub => sub.Path != g.Path && FileIndex.Inside(sub.Path, g.Path) && sub.By > g.By * 0.8)).OrderByDescending(g => g.By).Take(12).ToList();
    }

    /// The last two looks at each drive, in a file. Two scans on one day count as one, so the comparison stays with the day before.
    public sealed class Looks { public Look? Before { get; set; } public Look? Now { get; set; } }

    public static Dictionary<string, Looks> Load(string file) { try { return JsonSerializer.Deserialize<Dictionary<string, Looks>>(File.ReadAllText(file)) ?? []; } catch { return []; } }

    public Looks Save(string file)
    {
        var all = Load(file);
        var drive = all.GetValueOrDefault(Root) ?? new Looks();
        if (drive.Now is not null && (At - drive.Now.At).TotalHours > 20) drive.Before = drive.Now;
        drive.Now = Remember();
        all[Root] = drive;
        try { File.WriteAllText(file + ".new", JsonSerializer.Serialize(all)); File.Move(file + ".new", file, overwrite: true); } catch (Exception ex) { Log.Quiet(ex); }
        return drive;
    }
}

/// Files with exactly the same contents. Compared by size, then by their start and end, then completely.
public sealed class FileDuplicates
{
    public const long AtLeast = 1_000_000;
    private const int Edge = 64 * 1024;

    public sealed record Copy(string Path, long Modified);
    public sealed record Group(long Size, List<Copy> Copies) { public long Extra => Size * (Copies.Count - 1); }

    public List<Group> Groups { get; private init; } = [];
    public DateTime At { get; } = DateTime.Now;

    /// `same`: files that share their size with another one. `keyOf`: Windows' number for a file: two names of one file aren't two copies.
    public static FileDuplicates Find(IEnumerable<(string Path, long Size)> same, Func<string, string?> keyOf, Action<long, long>? progress, CancellationToken stop)
    {
        var bySize = same.GroupBy(f => f.Size).ToList();
        long total = bySize.Sum(g => g.Key * g.Count()), done = 0, told = Environment.TickCount64;
        void Tell() { if (Environment.TickCount64 - told > 300) { told = Environment.TickCount64; progress?.Invoke(done, total); } }
        var found = new List<Group>();
        foreach (var size in bySize)
        {
            var before = done;
            var files = new List<(Copy File, string Edges)>();
            var keys = new HashSet<string>();
            foreach (var (path, bytes) in size)
            {
                stop.ThrowIfCancellationRequested();
                Tell();
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length != bytes || FileKinds.CloudOnly(info.Attributes) || (keyOf(path) is { } key && !keys.Add(key))) continue;
                    files.Add((new Copy(path, info.LastWriteTimeUtc.Ticks), Edges(path, bytes)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }      // open in another program: it can't be judged
            }
            foreach (var alike in files.GroupBy(f => f.Edges).Where(g => g.Count() > 1))
            {
                var whole = new List<(Copy File, string Hash)>();
                foreach (var f in alike)
                    try { whole.Add((f.File, Whole(f.File.Path, n => { done += n; Tell(); }, stop))); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                foreach (var g in whole.GroupBy(w => w.Hash).Where(g => g.Count() > 1))
                    found.Add(new Group(size.Key, g.Select(w => w.File).OrderBy(f => f.Modified).ThenBy(f => f.Path.Length).ThenBy(f => f.Path, StringComparer.Ordinal).ToList()));
            }
            done = before + size.Key * size.Count();
        }
        progress?.Invoke(total, total);
        return new FileDuplicates { Groups = found.OrderByDescending(g => g.Extra).ToList() };
    }

    private static string Edges(string path, long size)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        var bytes = new byte[Edge * 2];
        var n = f.ReadAtLeast(bytes.AsSpan(0, Edge), Edge, throwOnEndOfStream: false);
        if (size > Edge * 2) f.Seek(-Edge, SeekOrigin.End);
        n += f.ReadAtLeast(bytes.AsSpan(n, Edge), Edge, throwOnEndOfStream: false);
        return Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, n)));
    }

    private static string Whole(string path, Action<int> read, CancellationToken stop)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        for (int n; (n = f.Read(buffer)) > 0;) { stop.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, n); read(n); }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool Unchanged(Copy c, long size) { try { var f = new FileInfo(c.Path); return f.Exists && f.Length == size && f.LastWriteTimeUtc.Ticks == c.Modified; } catch { return false; } }

    /// The files among these that may go: of every group at least one copy stays, and it must still be what was compared. Also why others stay.
    public (List<string> Go, string? Why) Allowed(IReadOnlyCollection<string> chosen)
    {
        var all = new HashSet<string>(chosen, StringComparer.OrdinalIgnoreCase);
        string? why = null;
        foreach (var g in Groups)
        {
            var going = g.Copies.Where(c => all.Contains(c.Path)).ToList();
            if (going.Count == 0) continue;
            if (g.Copies.Any(c => !all.Contains(c.Path) && Unchanged(c, g.Size)))
            {
                foreach (var c in going.Where(c => !Unchanged(c, g.Size))) { all.Remove(c.Path); why = $"“{Path.GetFileName(c.Path)}” was changed since it was compared, so it stays. Look for duplicates again."; }
                continue;
            }
            foreach (var c in going) all.Remove(c.Path);
            why = $"One copy of “{Path.GetFileName(going[0].Path)}” always stays. Untick one of them.";
        }
        return (chosen.Where(all.Contains).ToList(), why);
    }

    /// Without the ones that are gone.
    public FileDuplicates Left() => new() { Groups = Groups.Select(g => g with { Copies = g.Copies.Where(c => File.Exists(c.Path)).ToList() }).Where(g => g.Copies.Count > 1).ToList() };
}
