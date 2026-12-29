using System.Diagnostics;
using System.IO.Enumeration;
using Microsoft.Data.Sqlite;

namespace Drop;

public sealed record IndexedFile(long Id, string Name, string Folder, long Size, long Date, FileKind Kind, bool Shot, bool Cloud, string? Device);

public sealed record FileTotal(string View, long Count, long Bytes);

public sealed record FileQuery(string View, string Text = "", string? Folder = null, string Sort = "date", bool Descending = true, int Offset = 0, int Limit = 100);

public sealed record DriveSpace(string Drive, long Free, long Total);

/// The list of the user's files behind the Files page. One background thread scans the chosen folders and follows their changes;
/// only names, places, sizes and dates are read, never what is inside a file, so files kept in OneDrive aren't downloaded.
///   files.db          the index: can be deleted, the next start scans again
///   files-history.db  what a scan can't find out: which device a file came from, and how full the drives were each day
public sealed class FileIndex : IDisposable
{
    private const int Schema = 1;
    private static readonly char Sep = Path.DirectorySeparatorChar;

    private readonly string _file, _history;
    private readonly Func<bool> _paused;
    private readonly IReadOnlyCollection<string> _excluded;
    private readonly Thread _thread;
    private readonly Lock _dbLock = new();                    // the page's questions
    private readonly object _gate = new();                    // everything below, up to the worker's own part
    private SqliteConnection? _reader;

    private List<string>? _newRoots;
    private bool _rescan, _stop, _started;
    private readonly HashSet<string> _dirty = [], _deep = [], _gone = [], _overflowed = [];
    private readonly List<(string From, string To)> _renamed = [];
    private readonly List<(string Path, string Device, DateTimeOffset At)> _received = [];
    private List<DriveSpace>? _drives;
    private readonly List<FileSystemWatcher> _watchers = [];

    // Used by the worker thread only
    private SqliteConnection _db = null!;
    private SqliteTransaction? _tx;
    private readonly List<Scan> _scans = [];
    private readonly Stopwatch _sinceCommit = new();
    private bool _changed, _anyReceived;

    private sealed class Scan(string root)
    {
        public readonly string Root = root;
        public readonly Stack<string> Todo = new([root]);
        public readonly HashSet<string> Seen = [];
        public readonly List<string> Failed = [];
    }

    /// Raised on the worker thread, at most about once a second, when the list or IsScanning changed.
    public event Action? Changed;
    public bool IsScanning { get; private set; }
    public bool IsPaused { get; private set; }
    /// Goes up with every change, so the page knows when its list is old.
    public long Revision { get; private set; }
    public IReadOnlyList<string> Roots { get; private set; } = [];

    public FileIndex(string dataFolder, Func<bool>? paused = null, IEnumerable<string>? excluded = null)
    {
        Directory.CreateDirectory(dataFolder);
        _file = Path.Combine(dataFolder, "files.db");
        _history = Path.Combine(dataFolder, "files-history.db");
        _paused = paused ?? (() => false);
        _excluded = excluded?.Select(Path.TrimEndingDirectorySeparator).ToList() ?? [];
        _thread = new Thread(Work) { IsBackground = true, Name = "File index", Priority = ThreadPriority.Lowest };
    }

    public void Start()
    {
        if (_started) return;
        _started = true;
        _thread.Start();
    }

    /// The folders to list. Folders inside another one are covered by it.
    public void SetRoots(IEnumerable<string> folders)
    {
        var all = folders.Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        lock (_gate)
        {
            _newRoots = all.Where(f => !all.Any(other => other != f && Inside(f, other, StringComparison.OrdinalIgnoreCase))).ToList();
            Monitor.Pulse(_gate);
        }
    }

    public void Rescan() { lock (_gate) { _rescan = true; Monitor.Pulse(_gate); } }

    /// A file that just arrived from a device.
    public void NoteReceived(string path, string device)
    {
        lock (_gate)
        {
            _received.Add((Path.GetFullPath(path), device, DateTimeOffset.UtcNow));
            if (Path.GetDirectoryName(path) is { } folder) _dirty.Add(folder);
            Monitor.Pulse(_gate);
        }
    }

    /// Saved once a day per drive: how full it was.
    public void NoteDrives(IEnumerable<DriveSpace> drives) { lock (_gate) { _drives = drives.ToList(); Monitor.Pulse(_gate); } }

    public void Dispose()
    {
        lock (_gate) { _stop = true; Monitor.Pulse(_gate); }
        foreach (var w in _watchers.ToList()) w.Dispose();
        if (_started) _thread.Join(TimeSpan.FromSeconds(3));
        lock (_dbLock) { _reader?.Dispose(); _reader = null; }
    }

    // MARK: Paths

    private static string Prefix(string folder) => folder.EndsWith(Sep) ? folder : folder + Sep;

    /// `path` is `folder` or somewhere in it.
    public static bool Inside(string path, string folder, StringComparison how = StringComparison.Ordinal) =>
        path.StartsWith(Prefix(folder), how) || string.Equals(path, folder, how);

    /// SQL for "in this folder or deeper": a range, so it uses the index and needs no escaping.
    private static string Under(string column, string name) => $"({column} = {name} OR ({column} >= {name}p AND {column} < {name}q))";

    private static void AddUnder(SqliteCommand c, string name, string folder)
    {
        var p = Prefix(folder);
        c.Parameters.AddWithValue(name, folder);
        c.Parameters.AddWithValue(name + "p", p);
        c.Parameters.AddWithValue(name + "q", p[..^1] + (char)(Sep + 1));
    }

    // MARK: Database

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _file, Pooling = false, DefaultTimeout = 10 }.ToString());
        try
        {
            db.Open();
            using (var attach = db.CreateCommand())
            {
                attach.CommandText = "ATTACH @h AS h";
                attach.Parameters.AddWithValue("@h", _history);
                attach.ExecuteNonQuery();
            }
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private void OpenOrRebuild()
    {
        for (var attempt = 0; ; attempt++)
            try
            {
                _db = Open();
                Run("PRAGMA main.journal_mode = WAL"); Run("PRAGMA h.journal_mode = WAL"); Run("PRAGMA synchronous = NORMAL");
                using (var version = Command("PRAGMA main.user_version"))
                    if (Convert.ToInt32(version.ExecuteScalar()) != Schema) Run($"DROP TABLE IF EXISTS files; PRAGMA main.user_version = {Schema}");
                Run("""
                    CREATE TABLE IF NOT EXISTS main.files (
                      id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT NOT NULL UNIQUE, folder TEXT NOT NULL, name TEXT NOT NULL,
                      size INTEGER NOT NULL, modified INTEGER NOT NULL, date INTEGER NOT NULL, kind INTEGER NOT NULL, shot INTEGER NOT NULL, cloud INTEGER NOT NULL);
                    CREATE INDEX IF NOT EXISTS main.files_folder ON files(folder);
                    CREATE INDEX IF NOT EXISTS main.files_date ON files(date);
                    CREATE INDEX IF NOT EXISTS main.files_kind ON files(kind, size);
                    CREATE TABLE IF NOT EXISTS h.received (path TEXT PRIMARY KEY, name TEXT NOT NULL, size INTEGER NOT NULL, device TEXT NOT NULL, at INTEGER NOT NULL);
                    CREATE INDEX IF NOT EXISTS h.received_name ON received(name, size);
                    CREATE TABLE IF NOT EXISTS h.drives (day TEXT NOT NULL, drive TEXT NOT NULL, free INTEGER NOT NULL, total INTEGER NOT NULL, PRIMARY KEY (day, drive));
                    """);
                using (var any = Command("SELECT EXISTS (SELECT 1 FROM h.received)")) _anyReceived = Convert.ToInt32(any.ExecuteScalar()) == 1;
                return;
            }
            catch (SqliteException ex) when (attempt < 2 && Damaged(ex))
            {
                Log.Warn("files", $"The file list was damaged ({ex.SqliteErrorCode}), starting a new one");
                _db?.Dispose();
                foreach (var end in new[] { "", "-wal", "-shm" }) File.Delete(_file + end);
                // The history can't be made again: keep the damaged one aside, and only when it is the one that fails.
                if (attempt == 1)
                    foreach (var end in new[] { "", "-wal", "-shm" })
                        if (File.Exists(_history + end)) File.Move(_history + end, _history + end + ".damaged", overwrite: true);
            }
    }

    private static bool Damaged(SqliteException ex) => ex.SqliteErrorCode is 11 or 26;       // SQLITE_CORRUPT, SQLITE_NOTADB

    private SqliteCommand Command(string sql, params (string, object?)[] values)
    {
        var c = _db.CreateCommand();
        c.Transaction = _tx;
        c.CommandText = sql;
        foreach (var (name, value) in values) c.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return c;
    }

    private int Run(string sql, params (string, object?)[] values) { using var c = Command(sql, values); return c.ExecuteNonQuery(); }

    private void Write()
    {
        if (_tx is not null) return;
        _tx = _db.BeginTransaction();
        _sinceCommit.Restart();
    }

    /// A chosen folder is being scanned, not only a folder that was just made.
    private bool ScanningRoot => _scans.Any(s => Roots.Contains(s.Root));

    private void Commit()
    {
        _tx?.Commit();
        _tx?.Dispose();
        _tx = null;
        var scanning = ScanningRoot;
        if (!_changed && scanning == IsScanning) return;
        if (_changed) Revision++;
        _changed = false;
        IsScanning = scanning;
        Changed?.Invoke();
    }

    // MARK: Worker

    private void Work()
    {
        try
        {
            OpenOrRebuild();
            while (true)
            {
                try { if (!Step()) break; }
                catch (SqliteException ex) when (Damaged(ex))
                {
                    _tx?.Dispose(); _tx = null;
                    _db.Dispose();
                    lock (_dbLock)
                    {
                        _reader?.Dispose(); _reader = null;
                        OpenOrRebuild();
                    }
                    _scans.Clear();
                    lock (_gate) _rescan = true;
                }
                catch (SqliteException ex)                    // busy, disk full…
                {
                    Log.Error("files", $"The file list couldn't be saved ({ex.SqliteErrorCode})");
                    _tx?.Dispose(); _tx = null;
                    _scans.Clear();
                    lock (_gate) { _rescan = true; if (!_stop) Monitor.Wait(_gate, TimeSpan.FromMinutes(1)); }
                }
            }
            Commit();
        }
        catch (Exception ex) { Log.Error("files", "The file index stopped", ex); }
        finally { _tx?.Dispose(); _db?.Dispose(); }
    }

    /// One small piece of work, so changes and a game starting are noticed in the middle of a long scan. False = stop.
    private bool Step()
    {
        if (_paused())
        {
            if (_tx is not null) Commit();
            SetPaused(true);
            lock (_gate) { if (_stop) return false; Monitor.Wait(_gate, TimeSpan.FromSeconds(3)); return !_stop; }
        }
        SetPaused(false);

        List<string>? roots;
        List<string> dirty = [], deep = [], gone = [], overflowed = [];
        List<(string From, string To)> renamed = [];
        List<(string, string, DateTimeOffset)> received = [];
        List<DriveSpace>? drives;
        bool rescan;
        lock (_gate)
        {
            if (_stop) return false;
            var events = _dirty.Count + _deep.Count + _gone.Count + _overflowed.Count + _renamed.Count + _received.Count;
            if (events == 0 && _newRoots is null && _drives is null && !_rescan && _scans.Count == 0)
            {
                if (_tx is not null) { Commit(); return true; }
                Monitor.Wait(_gate);
                // Changes come in bursts (a copy, a download): let one finish arriving.
                if (!_stop && _newRoots is null && !_rescan) Monitor.Wait(_gate, TimeSpan.FromMilliseconds(400));
                return !_stop;
            }
            (roots, _newRoots) = (_newRoots, null);
            (drives, _drives) = (_drives, null);
            (rescan, _rescan) = (_rescan, false);
            Take(_dirty, dirty); Take(_deep, deep); Take(_gone, gone); Take(_overflowed, overflowed);
            renamed.AddRange(_renamed); _renamed.Clear();
            received.AddRange(_received); _received.Clear();
        }

        Write();
        if (roots is not null) UseRoots(roots);
        else if (rescan) UseRoots(Roots);
        if (drives is not null) SaveDrives(drives);
        foreach (var (path, device, at) in received) SaveReceived(path, device, at);
        if (renamed.Count + gone.Count + deep.Count + dirty.Count > 0)
        {
            var skipped = new Dictionary<string, bool>();
            foreach (var (from, to) in renamed) Renamed(from, to);
            foreach (var path in gone) Remove(path);
            foreach (var folder in deep) if (!Skipped(folder, skipped)) _scans.Insert(0, new Scan(folder));
            foreach (var folder in dirty) if (!Skipped(folder, skipped)) SyncFolder(folder, null);
        }
        foreach (var root in overflowed)
        {
            Watch(root);
            _scans.RemoveAll(s => s.Root == root);
            _scans.Add(new Scan(root));
        }

        if (_scans.Count > 0)
        {
            var scan = _scans[0];
            for (var i = 0; i < 20 && scan.Todo.TryPop(out var folder); i++) SyncFolder(folder, scan);
            if (scan.Todo.Count == 0) { _scans.RemoveAt(0); Finish(scan); }
        }
        if (_sinceCommit.ElapsedMilliseconds > 700 || _scans.Count == 0 || ScanningRoot != IsScanning) Commit();
        return true;
    }

    private static void Take(HashSet<string> from, List<string> to) { to.AddRange(from); from.Clear(); }

    private void SetPaused(bool paused)
    {
        if (IsPaused == paused) return;
        IsPaused = paused;
        Changed?.Invoke();
    }

    private void UseRoots(IReadOnlyList<string> roots)
    {
        Roots = roots.ToList();
        lock (_watchers)
        {
            foreach (var w in _watchers) w.Dispose();
            _watchers.Clear();
        }
        // Folders that were taken out, and drives that aren't connected: their files leave the list.
        var here = roots.Where(Directory.Exists).ToList();
        using (var old = Command($"DELETE FROM main.files{(here.Count == 0 ? "" : " WHERE NOT (" + string.Join(" OR ", here.Select((_, i) => Under("folder", $"@r{i}_"))) + ")")}"))
        {
            for (var i = 0; i < here.Count; i++) AddUnder(old, $"@r{i}_", here[i]);
            if (old.ExecuteNonQuery() > 0) _changed = true;
        }
        _scans.Clear();
        foreach (var root in here) { Watch(root); _scans.Add(new Scan(root)); }     // watch first, so nothing slips in between
    }

    // MARK: Scanning

    private readonly record struct Entry(string Name, bool Folder, long Size, DateTimeOffset Created, DateTimeOffset Modified, FileAttributes Attributes);

    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false };

    /// Makes the list match one folder. With a scan, the folders in it are looked at next.
    private void SyncFolder(string folder, Scan? scan)
    {
        List<Entry> entries;
        try
        {
            entries = new FileSystemEnumerable<Entry>(folder, (ref FileSystemEntry e) =>
                new Entry(e.FileName.ToString(), e.IsDirectory, e.IsDirectory ? 0 : e.Length, e.CreationTimeUtc, e.LastWriteTimeUtc, e.Attributes), Everything).ToList();
        }
        catch (DirectoryNotFoundException) { Remove(folder); return; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            scan?.Failed.Add(folder);                          // can't look right now: what is known about it stays
            return;
        }
        scan?.Seen.Add(folder);

        var known = new Dictionary<string, (long Id, long Size, long Modified, bool Cloud)>();
        using (var have = Command("SELECT id, name, size, modified, cloud FROM main.files WHERE folder = @f", ("@f", folder)))
        using (var r = have.ExecuteReader())
            while (r.Read()) known[r.GetString(1)] = (r.GetInt64(0), r.GetInt64(2), r.GetInt64(3), r.GetBoolean(4));

        SqliteCommand? put = null;
        foreach (var e in entries)
        {
            if (e.Folder)
            {
                if (scan is null) continue;
                var sub = Path.Combine(folder, e.Name);
                if (!FileKinds.SkipFolder(sub, e.Attributes, _excluded)) scan.Todo.Push(sub);
                continue;
            }
            if (FileKinds.SkipFile(e.Name, e.Attributes)) continue;
            var modified = e.Modified.ToUnixTimeMilliseconds();
            var cloud = FileKinds.CloudOnly(e.Attributes);
            var isKnown = known.Remove(e.Name, out var k);
            if (isKnown && k.Size == e.Size && k.Modified == modified && k.Cloud == cloud) continue;

            var path = Path.Combine(folder, e.Name);
            if (put is null)
            {
                put = Command("""
                    INSERT INTO main.files (path, folder, name, size, modified, date, kind, shot, cloud) VALUES (@path, @folder, @name, @size, @modified, @date, @kind, @shot, @cloud)
                    ON CONFLICT(path) DO UPDATE SET size = @size, modified = @modified, date = @date, cloud = @cloud
                    """);
                foreach (var name in new[] { "@path", "@folder", "@name", "@size", "@modified", "@date", "@kind", "@shot", "@cloud" })
                    put.Parameters.Add(new SqliteParameter { ParameterName = name });
            }
            put.Parameters["@path"].Value = path;
            put.Parameters["@folder"].Value = folder;
            put.Parameters["@name"].Value = e.Name;
            put.Parameters["@size"].Value = e.Size;
            put.Parameters["@modified"].Value = modified;
            // A copy or a download keeps its old modified date but is new here: the later of the two says when it came.
            put.Parameters["@date"].Value = Math.Max(modified, e.Created.ToUnixTimeMilliseconds());
            put.Parameters["@kind"].Value = (int)FileKinds.Of(e.Name);
            put.Parameters["@shot"].Value = FileKinds.IsScreenshot(folder, e.Name);
            put.Parameters["@cloud"].Value = cloud;
            put.ExecuteNonQuery();
            _changed = true;
            if (!isKnown && _anyReceived) FollowReceived(path, e.Name, e.Size);
        }
        put?.Dispose();
        foreach (var k in known.Values) { Run("DELETE FROM main.files WHERE id = @id", ("@id", k.Id)); _changed = true; }
    }

    /// After a scan: files of folders it didn't come across are gone, except where it couldn't look.
    private void Finish(Scan scan)
    {
        var old = new List<string>();
        using (var folders = Command($"SELECT DISTINCT folder FROM main.files WHERE {Under("folder", "@f")}"))
        {
            AddUnder(folders, "@f", scan.Root);
            using var r = folders.ExecuteReader();
            while (r.Read())
            {
                var folder = r.GetString(0);
                if (!scan.Seen.Contains(folder) && !scan.Failed.Any(f => Inside(folder, f))) old.Add(folder);
            }
        }
        foreach (var folder in old) if (Run("DELETE FROM main.files WHERE folder = @f", ("@f", folder)) > 0) _changed = true;
        if (scan.Failed.Count > 0) Log.Info("files", $"{scan.Failed.Count} folder(s) couldn't be opened");
    }

    private void Remove(string path)
    {
        using var c = Command($"DELETE FROM main.files WHERE path = @p OR {Under("folder", "@f")}", ("@p", path));
        AddUnder(c, "@f", path);
        if (c.ExecuteNonQuery() > 0) _changed = true;
    }

    /// Whether a folder a change was seen in is one that isn't listed.
    private bool Skipped(string folder, Dictionary<string, bool> known)
    {
        if (known.TryGetValue(folder, out var skip)) return skip;
        if (Roots.Contains(folder)) skip = false;
        else if (!Roots.Any(r => Inside(folder, r))) skip = true;
        else
        {
            try { skip = FileKinds.SkipFolder(folder, File.GetAttributes(folder), _excluded); }
            catch { skip = false; }                            // gone meanwhile: SyncFolder removes it
            skip = skip || (Path.GetDirectoryName(folder) is { } parent && Skipped(parent, known));
        }
        return known[folder] = skip;
    }

    // MARK: Following changes

    private void Watch(string root)
    {
        lock (_watchers)
        {
            foreach (var old in _watchers.Where(w => w.Path == root).ToList()) { old.Dispose(); _watchers.Remove(old); }
            try
            {
                var w = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true, InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
                };
                w.Created += (_, e) => Seen(e.FullPath, isNew: true);
                w.Changed += (_, e) => Seen(e.FullPath, isNew: false);
                w.Deleted += (_, e) => Note(() => { _gone.Add(e.FullPath); });
                w.Renamed += (_, e) => { Note(() => _renamed.Add((e.OldFullPath, e.FullPath))); Seen(e.FullPath, isNew: true); };
                // Windows reports that it lost count: look at the whole folder again, a little later if the drive just left.
                w.Error += (_, _) => _ = Task.Delay(TimeSpan.FromSeconds(2)).ContinueWith(_ => { if (Directory.Exists(root)) Note(() => _overflowed.Add(root)); });
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception ex) { Log.Quiet(ex); }            // some network drives can't be watched: the next start looks again
        }
    }

    private void Seen(string path, bool isNew)
    {
        var folder = Directory.Exists(path);
        if (folder && !isNew) return;                          // a folder "changes" with every file in it, which has its own message
        Note(() =>
        {
            if (folder) _deep.Add(path);
            else if (Path.GetDirectoryName(path) is { } parent) _dirty.Add(parent);
        });
    }

    private void Note(Action add) { lock (_gate) { add(); Monitor.Pulse(_gate); } }

    private void Renamed(string from, string to)
    {
        Remove(from);
        if (!_anyReceived) return;
        Run("UPDATE OR REPLACE h.received SET path = @to, name = @name WHERE path = @from", ("@to", to), ("@name", Path.GetFileName(to)), ("@from", from));
        using var c = Command("UPDATE OR REPLACE h.received SET path = @to || substr(path, length(@from) + 1) WHERE path >= @fp AND path < @fq", ("@to", to), ("@from", from));
        var p = Prefix(from);
        c.Parameters.AddWithValue("@fp", p);
        c.Parameters.AddWithValue("@fq", p[..^1] + (char)(Sep + 1));
        c.ExecuteNonQuery();
    }

    // MARK: History

    private void SaveReceived(string path, string device, DateTimeOffset at)
    {
        long size;
        try { size = new FileInfo(path).Length; } catch { return; }
        Run("INSERT OR REPLACE INTO h.received (path, name, size, device, at) VALUES (@p, @n, @s, @d, @a)",
            ("@p", path), ("@n", Path.GetFileName(path)), ("@s", size), ("@d", device), ("@a", at.ToUnixTimeMilliseconds()));
        _anyReceived = _changed = true;
    }

    /// A received file that was moved to another folder: same name and size, and no longer where it was.
    private void FollowReceived(string path, string name, long size)
    {
        string? old = null;
        using (var c = Command("SELECT path FROM h.received WHERE name = @n AND size = @s", ("@n", name), ("@s", size)))
        using (var r = c.ExecuteReader())
            while (r.Read())
            {
                var was = r.GetString(0);
                if (was == path) return;
                if (!File.Exists(was)) old = was;
            }
        if (old is not null) Run("UPDATE OR REPLACE h.received SET path = @to WHERE path = @from", ("@to", path), ("@from", old));
    }

    private void SaveDrives(List<DriveSpace> drives)
    {
        foreach (var d in drives)
            Run("INSERT OR REPLACE INTO h.drives (day, drive, free, total) VALUES (@day, @d, @f, @t)",
                ("@day", DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)), ("@d", d.Drive), ("@f", d.Free), ("@t", d.Total));
    }

    // MARK: Questions from the page (any thread)

    private T Ask<T>(Func<SqliteConnection, T> question, T none)
    {
        lock (_dbLock)
            try
            {
                if (_reader is null && !File.Exists(_file)) return none;
                _reader ??= Open();
                return question(_reader);
            }
            catch (SqliteException ex)                         // the worker is still making it, or it's damaged and the worker replaces it
            {
                Log.Quiet(ex);
                _reader?.Dispose(); _reader = null;
                return none;
            }
    }

    private static readonly Dictionary<string, FileKind> KindViews = Enum.GetValues<FileKind>().ToDictionary(k => k.ToString().ToLowerInvariant());

    /// SQL for a view: a kind's name, "shots", "received" or anything else for all files.
    private static string Where(SqliteCommand c, string view, string? receivedFolder)
    {
        if (KindViews.TryGetValue(view, out var kind)) return $"f.kind = {(int)kind}";
        if (view == "shots") return "f.shot = 1";
        if (view != "received") return "1";
        if (receivedFolder is null) return "f.path IN (SELECT path FROM h.received)";
        AddUnder(c, "@got", receivedFolder);
        return $"(f.path IN (SELECT path FROM h.received) OR {Under("f.folder", "@got")})";
    }

    /// How many files and bytes each view has. `receivedFolder`: files in it count as received even if Grim didn't note them.
    public List<FileTotal> Totals(string? receivedFolder) => Ask(db =>
    {
        var totals = Enum.GetValues<FileKind>().ToDictionary(k => k, k => new FileTotal(k.ToString().ToLowerInvariant(), 0, 0));
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT kind, COUNT(*), SUM(size) FROM main.files GROUP BY kind";
            using var r = c.ExecuteReader();
            while (r.Read())
                if (totals.TryGetValue((FileKind)r.GetInt32(0), out var t)) totals[(FileKind)r.GetInt32(0)] = t with { Count = r.GetInt64(1), Bytes = r.GetInt64(2) };
        }
        var list = totals.Values.ToList();
        foreach (var view in new[] { "shots", "received" })
        {
            using var c = db.CreateCommand();
            c.CommandText = $"SELECT COUNT(*), COALESCE(SUM(f.size), 0) FROM main.files f WHERE {Where(c, view, receivedFolder)}";
            using var r = c.ExecuteReader();
            r.Read();
            list.Add(new FileTotal(view, r.GetInt64(0), r.GetInt64(1)));
        }
        return list;
    }, []);

    private const string Columns = "f.id, f.name, f.folder, f.size, f.date, f.kind, f.shot, f.cloud, (SELECT device FROM h.received WHERE path = f.path)";

    private static List<IndexedFile> Read(SqliteCommand c)
    {
        var list = new List<IndexedFile>();
        using var r = c.ExecuteReader();
        while (r.Read())
            list.Add(new IndexedFile(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetInt64(4), (FileKind)r.GetInt32(5),
                                     r.GetBoolean(6), r.GetBoolean(7), r.IsDBNull(8) ? null : r.GetString(8)));
        return list;
    }

    /// The newest files, without the ones no kind claims (program data, source code).
    public List<IndexedFile> Recent(int count) => Ask(db =>
    {
        using var c = db.CreateCommand();
        c.CommandText = $"SELECT {Columns} FROM main.files f WHERE f.kind <> 0 ORDER BY f.date DESC, f.id DESC LIMIT @n";
        c.Parameters.AddWithValue("@n", count);
        return Read(c);
    }, []);

    public (List<IndexedFile> Files, long Count, long Bytes) List(FileQuery q, string? receivedFolder) => Ask(db =>
    {
        using var c = db.CreateCommand();
        var where = Where(c, q.View, receivedFolder);
        if (q.Folder is { Length: > 0 }) { AddUnder(c, "@in", q.Folder); where += $" AND {Under("f.folder", "@in")}"; }
        var words = q.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(8).ToList();
        for (var i = 0; i < words.Count; i++)
        {
            where += $" AND f.name LIKE @w{i} ESCAPE '!'";
            c.Parameters.AddWithValue($"@w{i}", "%" + words[i].Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%");
        }
        c.CommandText = $"SELECT COUNT(*), COALESCE(SUM(f.size), 0) FROM main.files f WHERE {where}";
        long count, bytes;
        using (var r = c.ExecuteReader()) { r.Read(); (count, bytes) = (r.GetInt64(0), r.GetInt64(1)); }

        var column = q.Sort switch { "name" => "f.name COLLATE NOCASE", "size" => "f.size", _ => "f.date" };
        var way = q.Descending ? "DESC" : "ASC";
        c.CommandText = $"SELECT {Columns} FROM main.files f WHERE {where} ORDER BY {column} {way}, f.id {way} LIMIT @limit OFFSET @offset";
        c.Parameters.AddWithValue("@limit", Math.Clamp(q.Limit, 1, 500));
        c.Parameters.AddWithValue("@offset", Math.Max(0, q.Offset));
        return (Read(c), count, bytes);
    }, ([], 0L, 0L));

    /// The files with these ids, in that order. An id is never used twice, so an old page can't point at another file.
    public List<string> Paths(IEnumerable<long> ids) => Ask(db =>
    {
        var paths = new List<string>();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT path FROM main.files WHERE id = @id";
        var id = c.Parameters.Add("@id", SqliteType.Integer);
        foreach (var i in ids) { id.Value = i; if (c.ExecuteScalar() is string path) paths.Add(path); }
        return paths;
    }, []);

    public List<(string Day, DriveSpace Space)> DriveHistory() => Ask(db =>
    {
        var list = new List<(string, DriveSpace)>();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT day, drive, free, total FROM h.drives ORDER BY day, drive";
        using var r = c.ExecuteReader();
        while (r.Read()) list.Add((r.GetString(0), new DriveSpace(r.GetString(1), r.GetInt64(2), r.GetInt64(3))));
        return list;
    }, []);
}
