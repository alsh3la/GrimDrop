using System.Text.Json;

namespace Drop;

/// The Files page: which folders are in it, tags, favorites and collections (files.json), the index of the files, and the drives.
public sealed class FileLibrary : IDisposable
{
    private sealed class Config
    {
        public List<string> Folders { get; set; } = [];       // added by the user
        public List<string> Off { get; set; } = [];           // the usual places that were turned off
        public List<string> Pins { get; set; } = [];          // beside the Folders tab
        public Dictionary<string, bool> Shots { get; set; } = [];     // pictures the user said are, or aren't, screenshots
        public List<FileCollection>? Collections { get; set; }        // null: the ready-made ones
        public List<FileTag> Tags { get; set; } = [];
        public List<FileMark> Marks { get; set; } = [];
        public bool ReadShots { get; set; } = true;           // look for words in screenshots
        public string? ReadIn { get; set; }                   // the languages Windows could read when that was done
    }

    /// A usual place (Id: "downloads"…) or an added folder (Id = null).
    public sealed record Place(string? Id, string Name, string Path, bool On, bool Here);

    private readonly string _file = AppPaths.File("files.json");
    private readonly Func<string> _receiveFolder;
    private readonly FileIndex _index;
    private readonly Config _config;
    private readonly Timer _timer, _saveSoon, _findSoon;
    private string _drivesHere = "", _noted = "", _checked = "";

    public event Action? Changed;
    public FileIndex Index => _index;
    public PathIds Ids { get; } = new();
    public FolderView Folder { get; }
    /// The second folder, when two are open beside each other.
    public FolderView Beside { get; }
    public FileMarks Marks { get; }
    /// Moves, copies and deletes, with undo.
    public FileOps Ops { get; }
    /// Downloads that sort themselves.
    public FileSorter Sorter { get; }

    /// Never scanned, and never changed from Files.
    public static readonly IReadOnlyList<string> SystemFolders = new[]
    {
        Special(Environment.SpecialFolder.Windows), Special(Environment.SpecialFolder.ProgramFiles), Special(Environment.SpecialFolder.ProgramFilesX86),
        Special(Environment.SpecialFolder.CommonApplicationData), Path.Combine(Special(Environment.SpecialFolder.UserProfile), "AppData"), AppPaths.Data,
    }.Where(p => p.Length > 0).ToList();

    private static string Special(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    public FileLibrary(Func<string> receiveFolder)
    {
        _receiveFolder = receiveFolder;
        try { _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(_file)) ?? new(); }
        catch { _config = new(); }
        Folder = new FolderView(Ids);
        Beside = new FolderView(Ids);
        Ops = new FileOps(AppPaths.Data, RecycleBin.Windows, SystemFolders, () => Places().Where(p => p.Id is not null).Select(p => p.Path).Append(Special(Environment.SpecialFolder.UserProfile)));
        Ops.Finished += (_, _) => { if (Duplicates is not null) Duplicates = Duplicates.Left(); StorageChanged?.Invoke(); };
        Sorter = new FileSorter(AppPaths.File("downloads.json"), () => AppPaths.UserDownloads, Ops.Do, () => GameGuard.GameRunning, SystemFolders);
        Ops.Finished += (job, _) => { if (job.Do == "sort") Sorter.Finished(job, Ops.Steps(job.Id)); };
        _index = new FileIndex(AppPaths.Data, () => GameGuard.GameRunning, SystemFolders) { SteamName = SteamShots.Name };
        _index.Changed += () => Changed?.Invoke();
        Marks = new FileMarks(FileKeys.Of, FileKeys.Find, (name, size) => _index.Same(name, size));
        Marks.Load(_config.Marks);
        _index.Moved += Marks.Moved;
        Ops.Moved += _index.NoteMoved;
        _saveSoon = new Timer(_ => Write());
        Marks.Changed += () => { GiveMarks(); _saveSoon.Change(400, Timeout.Infinite); Changed?.Invoke(); };
        // Moved by another program, Windows only says that a file is gone: look for a tagged one right away.
        _findSoon = new Timer(_ =>
        {
            try { if (Marks.AnyLost()) Marks.Check(DateTime.Now); }
            catch (Exception ex) { Log.Quiet(ex); }
        });
        _index.Changed += FindSoon;
        Folder.Changed += FindSoon;
        _index.SetShots(_config.Shots);
        GiveMarks();
        _timer = new Timer(_ => CheckDrives());
    }

    /// A little after Grim itself, so starting stays quick.
    public void Start()
    {
        _ = Task.Delay(TimeSpan.FromSeconds(4)).ContinueWith(_ =>
        {
            _drivesHere = Ready();
            Apply();
            _index.Start();
            Sorter.Start();
            _timer.Change(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));
        });
    }

    public void Dispose()
    {
        _timer.Dispose();
        _saveSoon.Dispose();
        _findSoon.Dispose();
        Write();
        StopLooking();
        Sorter.Dispose();
        Ops.Dispose();
        Folder.Dispose();
        Beside.Dispose();
        _index.Dispose();
    }

    private void FindSoon() { try { _findSoon.Change(700, Timeout.Infinite); } catch (ObjectDisposedException) { } }

    // MARK: Folders

    public List<Place> Places()
    {
        var places = new List<Place>();
        void Add(string? id, string name, string path)
        {
            if (path.Length == 0 || places.Any(p => Same(p.Path, path))) return;
            places.Add(new Place(id, name, path, id is null || !_config.Off.Contains(id), Directory.Exists(path)));
        }
        Add("desktop", "Desktop", Special(Environment.SpecialFolder.DesktopDirectory));
        Add("downloads", "Downloads", AppPaths.UserDownloads);
        Add("documents", "Documents", Special(Environment.SpecialFolder.MyDocuments));
        Add("pictures", "Pictures", Special(Environment.SpecialFolder.MyPictures));
        Add("videos", "Videos", Special(Environment.SpecialFolder.MyVideos));
        Add("music", "Music", Special(Environment.SpecialFolder.MyMusic));
        Add("received", "Received files", _receiveFolder());
        foreach (var folder in SteamShots.Folders()) Add("steam", "Steam screenshots", folder);
        lock (_config)
            foreach (var f in _config.Folders)
                Add(null, NameOf(f), f);
        return places;
    }

    private static string NameOf(string folder) => Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name ? name : folder;

    private static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    /// Gives the index the folders that are on. Also when the received-files folder or the drives changed.
    public void Apply()
    {
        _index.SetRoots(Places().Where(p => p.On).Select(p => p.Path));
        Changed?.Invoke();
    }

    public void AddFolder(string path)
    {
        // One of the usual places: turn it on.
        if (Places().FirstOrDefault(p => Same(p.Path, path)) is { } known)
        {
            if (known.Id is not null) SetPlace(known.Id, true);
            return;
        }
        Edit(c => c.Folders.Add(path));
        Apply();
    }

    public void RemoveFolder(string path)
    {
        Edit(c => c.Folders.RemoveAll(f => Same(f, path)));
        Apply();
    }

    public void SetPlace(string id, bool on)
    {
        Edit(c =>
        {
            c.Off.Remove(id);
            if (!on) c.Off.Add(id);
        });
        Apply();
    }

    private void Edit(Action<Config> change)
    {
        lock (_config) change(_config);
        Write();
        Changed?.Invoke();
    }

    private void Write()
    {
        try
        {
            lock (_config)
            {
                _config.Marks = Marks.All();
                SetupBackup.Write(_file, JsonSerializer.Serialize(_config));
            }
        }
        catch (Exception ex) { Log.Error("files", "The choices in Files couldn't be saved", ex); }
    }

    /// The received-files folder, when it's one of its own. If it is Desktop or a whole drive, being in it says nothing.
    public string? ReceivedFolder()
    {
        var folder = Path.TrimEndingDirectorySeparator(_receiveFolder());
        return Places().Any(p => p.Id != "received" && FileIndex.Inside(p.Path, folder, StringComparison.OrdinalIgnoreCase)) ? null : folder;
    }

    public void NoteReceived(string path, string device) => _index.NoteReceived(path, device);

    public List<Place> Pins() { lock (_config) return _config.Pins.Select(p => new Place(null, NameOf(p), p, true, Directory.Exists(p))).ToList(); }

    public void Pin(string path, bool on) => Edit(c => { c.Pins.RemoveAll(p => Same(p, path)); if (on) c.Pins.Add(path); });

    // MARK: Lists

    public bool ReadShots { get { lock (_config) return _config.ReadShots; } set => Edit(c => c.ReadShots = value); }

    /// Another language was added in Windows: screenshots are read again, or its words would never be found.
    public void ReadingIn(string languages)
    {
        lock (_config) if (_config.ReadIn == languages) return;
        _index.ForgetWords();
        Edit(c => c.ReadIn = languages);
    }

    public void SetShot(IEnumerable<string> paths, bool on)
    {
        Dictionary<string, bool> now = null!;
        Edit(c => { foreach (var p in paths) c.Shots[p] = on; now = new(c.Shots); });
        _index.SetShots(now);
    }

    /// Any list the page can ask for. "dir": a folder from the disk; "tag:…" and "tag:" (favorites): what the user marked, anywhere;
    /// "c:…": a collection; the rest comes from the index.
    public async Task<FileList> ListAsync(FileQuery q, bool hidden)
    {
        if (q.View == "dir") return await Folder.ListAsync(q, hidden);
        if (q.View == "beside") return await Beside.ListAsync(q, hidden);
        if (Marked(q) is { } marked) return new FileList(marked.Skip(q.Offset).Take(q.Limit).ToList(), marked.Count, marked.Sum(f => f.Size));
        return await Task.Run(() => _index.List(Resolve(q), ReceivedFolder()));
    }

    public async Task<List<long>> IdsAsync(FileQuery q, bool hidden, int from, int count)
    {
        if (q.View == "dir") return await Folder.IdsAsync(q, hidden, from, count);
        if (Marked(q) is { } marked) return marked.Skip(from).Take(count).Select(f => f.Id).ToList();
        return await Task.Run(() => _index.Ids(Resolve(q), ReceivedFolder(), from, count));
    }

    private FileQuery Resolve(FileQuery q) =>
        q.View.StartsWith("c:") && Collections().FirstOrDefault(c => c.Id == q.View[2..]) is { } c ? q with { View = "all", Rule = c.Rule } : q;

    private List<IndexedFile>? Marked(FileQuery q)
    {
        if (!q.View.StartsWith("tag:")) return null;
        var paths = Marks.With(q.View[4..]);
        var known = _index.Known(paths);
        var words = q.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var list = paths.Select(p => known.GetValueOrDefault(p) ?? Folder.Item(p)).OfType<IndexedFile>()
            .Where(f => words.All(w => f.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase)) && (q.Folder is not { Length: > 0 } folder || FileIndex.Inside(f.Path, folder, StringComparison.OrdinalIgnoreCase)));
        IOrderedEnumerable<IndexedFile> By<T>(Func<IndexedFile, T> key, IComparer<T>? how = null) => q.Descending ? list.OrderByDescending(key, how) : list.OrderBy(key, how);
        return (q.Sort switch { "name" => By(f => f.Name, FolderView.Names), "size" => By(f => f.Size), _ => By(f => f.Date) }).ThenBy(f => f.Path, StringComparer.Ordinal).ToList();
    }

    /// Paths of what the page names by id, only the ones that are still there.
    public List<string> Paths(IEnumerable<long> ids)
    {
        var all = ids.ToList();
        var known = _index.Paths(all.Where(i => i > 0));
        return known.Concat(all.Where(i => i < 0).Select(Ids.Path).OfType<string>()).Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
    }

    public string? PathOf(long id) => id < 0 ? Ids.Path(id) : _index.Paths([id]).FirstOrDefault();

    // MARK: Collections and tags

    public List<FileCollection> Collections() { lock (_config) return (_config.Collections ?? FileCollection.ReadyMade(AppPaths.UserDownloads)).ToList(); }

    public void SaveCollection(FileCollection made)
    {
        if (made.Id.Length == 0) made.Id = Guid.NewGuid().ToString("N")[..10];
        Edit(c =>
        {
            c.Collections ??= FileCollection.ReadyMade(AppPaths.UserDownloads);
            var at = c.Collections.FindIndex(x => x.Id == made.Id);
            if (at >= 0) c.Collections[at] = made; else c.Collections.Add(made);
        });
    }

    public void DeleteCollection(string id) => Edit(c => { c.Collections ??= FileCollection.ReadyMade(AppPaths.UserDownloads); c.Collections.RemoveAll(x => x.Id == id); });

    public List<FileTag> Tags() { lock (_config) return _config.Tags.ToList(); }

    /// Makes a tag, or gives one another name or color.
    public void SaveTag(string? was, string name, string color)
    {
        name = name.Trim();
        if (name.Length is 0 or > 40) return;
        Edit(c =>
        {
            var tag = c.Tags.FirstOrDefault(t => t.Name.Equals(was ?? name, StringComparison.OrdinalIgnoreCase));
            if (was is not null && !was.Equals(name, StringComparison.OrdinalIgnoreCase)) c.Tags.RemoveAll(t => t != tag && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (tag is null) c.Tags.Add(new FileTag { Name = name, Color = color });
            else { tag.Name = name; tag.Color = color; }
        });
        if (was is not null && was != name) Marks.RenameTag(was, name);
    }

    public void DeleteTag(string name)
    {
        Edit(c => c.Tags.RemoveAll(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
        Marks.RenameTag(name, null);
    }

    private void GiveMarks() => _index.SetMarks(Marks.All().Where(m => m.Missing is null).SelectMany(m => m.Tags.Select(t => (m.Path, t)).Concat(m.Star ? [(m.Path, "")] : [])));

    // MARK: Storage

    private readonly Dictionary<string, StorageMap> _maps = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _looking;

    /// The last scan of each drive since Grim started, and the duplicates that were found.
    public IReadOnlyDictionary<string, StorageMap> Maps => _maps;
    public FileDuplicates? Duplicates { get; private set; }
    /// What is being looked through right now: a drive, "duplicates" or null; how much of it, in bytes. Total is 0 when it isn't known.
    public (string What, long Files, long Done, long Total)? Looking { get; private set; }
    public event Action? StorageChanged;

    public static string LooksFile => AppPaths.File("storage-looks.json");

    public void StopLooking() => _looking?.Cancel();

    private async Task LookAsync(string what, long total, Action<CancellationToken> work)
    {
        if (Looking is not null) return;
        var stop = _looking = new CancellationTokenSource();
        Looking = (what, 0, 0, total);
        StorageChanged?.Invoke();
        try { await Task.Factory.StartNew(() => work(stop.Token), stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("files", "Looking through the storage failed", ex); }
        finally { Looking = null; StorageChanged?.Invoke(); }
    }

    public Task ScanDriveAsync(string root)
    {
        var drive = Drives().FirstOrDefault(d => Same(d.Name + "\\", root));
        return drive.Name is null ? Task.CompletedTask : LookAsync(root, drive.Total - drive.Free, stop =>
        {
            var map = StorageMap.Scan(root, (files, bytes) => { Looking = (root, files, bytes, drive.Total - drive.Free); StorageChanged?.Invoke(); }, stop);
            map.Save(LooksFile);
            _maps[root] = map;
        });
    }

    public Task FindDuplicatesAsync() => LookAsync("duplicates", 0, stop =>
        Duplicates = FileDuplicates.Find(_index.SameSize(FileDuplicates.AtLeast), FileKeys.Of, (done, total) => { Looking = ("duplicates", 0, done, total); StorageChanged?.Invoke(); }, stop));

    /// Installers that have been in Downloads or on the desktop for over a month, and large files nothing changed in for a year.
    public List<IndexedFile> OldInstallers() => _index.List(new FileQuery("app", Sort: "size", Limit: 200)
        { Rule = new FileRule(false, [new("age", "more", "30"), .. OnlyIn(AppPaths.UserDownloads, Special(Environment.SpecialFolder.DesktopDirectory))]) }, null).Files;

    public List<IndexedFile> OldLarge() => _index.List(new FileQuery("all", Sort: "size", Limit: 100) { Rule = new FileRule(false, [new("age", "more", "365"), new("size", "more", "500")]) }, null).Files;

    private static IEnumerable<FileTest> OnlyIn(params string[] folders) => [new("folder", "is", string.Join('|', folders))];

    // MARK: Drives

    public static List<(string Name, string Label, long Free, long Total)> Drives()
    {
        var list = new List<(string, string, long, long)>();
        foreach (var d in DriveInfo.GetDrives())
            try
            {
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady || d.TotalSize == 0) continue;
                list.Add((d.Name.TrimEnd('\\'), string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel, d.TotalFreeSpace, d.TotalSize));
            }
            catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        return list;
    }

    private static string Ready() => string.Join("", Drives().Select(d => d.Name));

    /// A drive that was plugged in or taken out changes the list; once a day the free space is noted and tagged files are looked for.
    private void CheckDrives()
    {
        try
        {
            var now = Ready();
            if (now != _drivesHere)
            {
                _drivesHere = now;
                Apply();
            }
            var today = DateTime.Now.ToString("yyyy-MM-dd") + now;
            if (_noted != today)
            {
                _noted = today;
                _index.NoteDrives(Drives().Select(d => new DriveSpace(d.Name, d.Free, d.Total)));
            }
            if (_checked != today && !_index.IsScanning && !_index.IsPaused && _index.Revision > 0)
            {
                _checked = today;
                Marks.Check(DateTime.Now);
            }
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }
}
