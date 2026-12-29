using System.Diagnostics;
using System.IO.Enumeration;
using Microsoft.Data.Sqlite;

namespace Drop;

public sealed record IndexedFile(long Id, string Name, string Folder, long Size, long Date, FileKind Kind, bool Shot, bool Cloud, string? Device)
{
    public bool IsFolder { get; init; }
    public bool Hidden { get; init; }
    public string? Game { get; init; }
    public FileFacts? Facts { get; init; }
    public string Path => System.IO.Path.Combine(Folder, Name);
}

/// What Windows knows about a video or a song. Words: the text in a screenshot.
public sealed record FileFacts(string? Title = null, string? Artist = null, string? Album = null, int Track = 0, double Seconds = 0, int Width = 0, int Height = 0, string? Words = null);

/// A part of a list with a heading: a day, a game, an artist or an album.
public sealed record FileGroup(string Name, long Count);

public sealed record FileList(List<IndexedFile> Files, long Count, long Bytes, List<FileGroup>? Groups = null, string? Error = null);

public sealed record FileTotal(string View, long Count, long Bytes);

public sealed record FileQuery(string View, string Text = "", string? Folder = null, string Sort = "date", bool Descending = true, int Offset = 0, int Limit = 100)
{
    /// "day", "game", "artist" or "album": the list in parts with headings.
    public string Group { get; init; } = "";
    /// The headings themselves are asked for too, once for each question.
    public bool Heads { get; init; }
    /// Also look at the words in screenshots, and at titles, artists and albums.
    public bool Deep { get; init; }
    /// Only files with this tag ("" = favorites).
    public string? Tag { get; init; }
    public FileRule? Rule { get; init; }
}

/// A file something still has to be read from.
public sealed record FactsWanted(string Path, long Size, long Modified, FileKind Kind);

/// One condition of a collection. What: kind, folder, size (MB), age (days), name, device, length (minutes), tag, favorite.
/// Is: "is", "not", "more" or "less".
public sealed record FileTest(string What, string Is, string Value);

/// The conditions of a collection: all of them, or any of them.
public sealed record FileRule(bool Any, List<FileTest> Tests);

public sealed record DriveSpace(string Drive, long Free, long Total);

/// The list of the user's files behind the Files page. One background thread scans the chosen folders and follows their changes;
/// only names, places, sizes and dates are read, never what is inside a file, so files kept in OneDrive aren't downloaded.
///   files.db          the index: can be deleted, the next start scans again
///   files-history.db  what a scan can't find out: which device a file came from, and how full the drives were each day
public sealed class FileIndex : IDisposable
{
    private const int Schema = 2;
    private static readonly char Sep = Path.DirectorySeparatorChar;

    private readonly string _file, _history;
    private readonly Func<bool> _paused;
    private readonly IReadOnlyCollection<string> _excluded;
    private readonly Thread _thread;
    private readonly Lock _dbLock = new();                    // the page's questions
    private readonly object _gate = new();                    // everything below, up to the worker's own part
    private SqliteConnection? _reader;

    private List<string>? _newRoots;
    private bool _rescan, _stop, _started, _forgetWords;
    private readonly HashSet<string> _dirty = [], _deep = [], _gone = [], _overflowed = [];
    private readonly List<(string From, string To)> _renamed = [];
    private readonly List<(string Path, string Device, DateTimeOffset At)> _received = [];
    private List<DriveSpace>? _drives;
    private readonly List<(string Path, long Size, long Modified, FileFacts Facts, bool Words)> _facts = [];
    private List<(string Path, string Tag)>? _marks;
    private Dictionary<string, bool>? _newShots;
    private readonly List<(string Path, double Seconds, double Length)> _watched = [];
    private readonly List<FileSystemWatcher> _watchers = [];

    // Used by the worker thread only
    private SqliteConnection _db = null!;
    private SqliteTransaction? _tx;
    private readonly List<Scan> _scans = [];
    private readonly Stopwatch _sinceCommit = new();
    private bool _changed, _anyReceived;
    private Dictionary<string, bool> _shots = new(StringComparer.OrdinalIgnoreCase);

    /// Steam's number for a game → its name. Set before Start.
    public Func<string, string?>? SteamName { get; set; }

    private sealed class Scan(string root)
    {
        public readonly string Root = root;
        public readonly Stack<string> Todo = new([root]);
        public readonly HashSet<string> Seen = [];
        public readonly List<string> Failed = [];
    }

    /// Raised on the worker thread, at most about once a second, when the list or IsScanning changed.
    public event Action? Changed;
    /// Something was renamed (on the worker thread): from, to.
    public event Action<string, string>? Moved;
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

    /// Grim itself moved something. Windows reports a move to another folder as one file gone and another one new.
    public void NoteMoved(string from, string to) => Note(() => { _renamed.Add((from, to)); if (Path.GetDirectoryName(to) is { } parent) (Directory.Exists(to) ? _deep : _dirty).Add(Directory.Exists(to) ? to : parent); });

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

    /// What was read from a file of this size and date. `words`: its text, otherwise its title, length and so on.
    public void SaveFacts(FactsWanted file, FileFacts facts, bool words) { lock (_gate) { _facts.Add((file.Path, file.Size, file.Modified, facts, words)); Monitor.Pulse(_gate); } }

    public void ForgetWords() { lock (_gate) { _forgetWords = true; Monitor.Pulse(_gate); } }

    /// The user's tags, for searching. They are kept in files.json; here is only a copy.
    public void SetMarks(IEnumerable<(string Path, string Tag)> marks) { lock (_gate) { _marks = marks.ToList(); Monitor.Pulse(_gate); } }

    /// Pictures the user said are, or aren't, screenshots.
    public void SetShots(IReadOnlyDictionary<string, bool> shots) { lock (_gate) { _newShots = new(shots, StringComparer.OrdinalIgnoreCase); Monitor.Pulse(_gate); } }

    /// Where a video was stopped.
    public void NoteWatched(string path, double seconds, double length) { lock (_gate) { _watched.Add((path, seconds, length)); Monitor.Pulse(_gate); } }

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
        if (c.Parameters.Contains(name)) return;                // the same folder again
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
                    if (Convert.ToInt32(version.ExecuteScalar()) != Schema) Run($"DROP TABLE IF EXISTS main.files; DROP TABLE IF EXISTS main.facts; DROP TABLE IF EXISTS main.marks; PRAGMA main.user_version = {Schema}");
                Run("""
                    CREATE TABLE IF NOT EXISTS main.files (
                      id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT NOT NULL UNIQUE, folder TEXT NOT NULL, name TEXT NOT NULL,
                      size INTEGER NOT NULL, modified INTEGER NOT NULL, date INTEGER NOT NULL, kind INTEGER NOT NULL, shot INTEGER NOT NULL, cloud INTEGER NOT NULL, game TEXT);
                    CREATE INDEX IF NOT EXISTS main.files_folder ON files(folder);
                    CREATE INDEX IF NOT EXISTS main.files_date ON files(date);
                    CREATE INDEX IF NOT EXISTS main.files_kind ON files(kind, size);
                    CREATE INDEX IF NOT EXISTS main.files_size ON files(size);
                    CREATE TABLE IF NOT EXISTS main.facts (path TEXT PRIMARY KEY, title TEXT, artist TEXT, album TEXT, track INTEGER, seconds REAL, width INTEGER, height INTEGER, words TEXT);
                    CREATE TRIGGER IF NOT EXISTS main.files_gone AFTER DELETE ON files BEGIN DELETE FROM facts WHERE path = old.path; END;
                    CREATE TRIGGER IF NOT EXISTS main.files_new AFTER UPDATE OF size, modified ON files BEGIN DELETE FROM facts WHERE path = old.path; END;
                    CREATE TABLE IF NOT EXISTS main.marks (path TEXT NOT NULL COLLATE NOCASE, tag TEXT NOT NULL COLLATE NOCASE, PRIMARY KEY (path, tag)) WITHOUT ROWID;
                    CREATE TABLE IF NOT EXISTS h.watched (path TEXT PRIMARY KEY, seconds REAL NOT NULL, length REAL NOT NULL, at INTEGER NOT NULL);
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
        List<(string, long, long, FileFacts, bool)> facts = [];
        List<(string, double, double)> watched = [];
        List<(string, string)>? marks;
        Dictionary<string, bool>? shots;
        bool rescan, forget;
        lock (_gate)
        {
            if (_stop) return false;
            var events = _dirty.Count + _deep.Count + _gone.Count + _overflowed.Count + _renamed.Count + _received.Count + _facts.Count + _watched.Count;
            if (events == 0 && _newRoots is null && _drives is null && _marks is null && _newShots is null && !_forgetWords && !_rescan && _scans.Count == 0)
            {
                if (_tx is not null) { Commit(); return true; }
                Monitor.Wait(_gate);
                // Changes come in bursts (a copy, a download): let one finish arriving.
                if (!_stop && _newRoots is null && !_rescan) Monitor.Wait(_gate, TimeSpan.FromMilliseconds(400));
                return !_stop;
            }
            (roots, _newRoots) = (_newRoots, null);
            (drives, _drives) = (_drives, null);
            (marks, _marks) = (_marks, null);
            (shots, _newShots) = (_newShots, null);
            (rescan, _rescan) = (_rescan, false);
            (forget, _forgetWords) = (_forgetWords, false);
            Take(_dirty, dirty); Take(_deep, deep); Take(_gone, gone); Take(_overflowed, overflowed);
            renamed.AddRange(_renamed); _renamed.Clear();
            received.AddRange(_received); _received.Clear();
            facts.AddRange(_facts); _facts.Clear();
            watched.AddRange(_watched); _watched.Clear();
        }

        Write();
        if (forget) Run("UPDATE main.facts SET words = NULL");
        if (shots is not null) UseShots(shots);
        if (marks is not null) SaveMarks(marks);
        if (roots is not null) UseRoots(roots);
        else if (rescan) UseRoots(Roots);
        if (drives is not null) SaveDrives(drives);
        foreach (var (path, size, modified, f, words) in facts) SaveFacts(path, size, modified, f, words);
        foreach (var (path, seconds, length) in watched) SaveWatched(path, seconds, length);
        foreach (var (path, device, at) in received) SaveReceived(path, device, at);
        if (renamed.Count + gone.Count + deep.Count + dirty.Count > 0)
        {
            var skipped = new Dictionary<string, bool>();
            foreach (var (from, to) in renamed) { Renamed(from, to); Moved?.Invoke(from, to); }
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
                    INSERT INTO main.files (path, folder, name, size, modified, date, kind, shot, cloud, game) VALUES (@path, @folder, @name, @size, @modified, @date, @kind, @shot, @cloud, @game)
                    ON CONFLICT(path) DO UPDATE SET size = @size, modified = @modified, date = @date, cloud = @cloud
                    """);
                foreach (var name in new[] { "@path", "@folder", "@name", "@size", "@modified", "@date", "@kind", "@shot", "@cloud", "@game" })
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
            put.Parameters["@shot"].Value = _shots.TryGetValue(path, out var said) ? said : FileKinds.IsScreenshot(folder, e.Name);
            put.Parameters["@game"].Value = FileKinds.GameOf(folder, e.Name, SteamName) ?? (object)DBNull.Value;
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
        Run("UPDATE OR REPLACE h.watched SET path = @to WHERE path = @from", ("@to", to), ("@from", from));
        Remove(from);
        if (!_anyReceived) return;
        Run("UPDATE OR REPLACE h.received SET path = @to, name = @name WHERE path = @from", ("@to", to), ("@name", Path.GetFileName(to)), ("@from", from));
        using var c = Command("UPDATE OR REPLACE h.received SET path = @to || substr(path, length(@from) + 1) WHERE path >= @fp AND path < @fq", ("@to", to), ("@from", from));
        var p = Prefix(from);
        c.Parameters.AddWithValue("@fp", p);
        c.Parameters.AddWithValue("@fq", p[..^1] + (char)(Sep + 1));
        c.ExecuteNonQuery();
    }

    // MARK: What was read, and what the user said

    private void SaveFacts(string path, long size, long modified, FileFacts f, bool words)
    {
        // Only for the file it was read from: it may have changed since.
        var sql = words
            ? "INSERT INTO main.facts (path, words) SELECT path, @w FROM main.files WHERE path = @p AND size = @s AND modified = @m ON CONFLICT(path) DO UPDATE SET words = @w"
            : """
              INSERT INTO main.facts (path, title, artist, album, track, seconds, width, height) SELECT path, @t, @a, @al, @n, @sec, @wi, @he FROM main.files WHERE path = @p AND size = @s AND modified = @m
              ON CONFLICT(path) DO UPDATE SET title = @t, artist = @a, album = @al, track = @n, seconds = @sec, width = @wi, height = @he
              """;
        using var c = Command(sql, ("@p", path), ("@s", size), ("@m", modified));
        if (words) c.Parameters.AddWithValue("@w", f.Words ?? "");
        else
            foreach (var (name, value) in new (string, object?)[] { ("@t", f.Title), ("@a", f.Artist), ("@al", f.Album), ("@n", f.Track), ("@sec", f.Seconds), ("@wi", f.Width), ("@he", f.Height) })
                c.Parameters.AddWithValue(name, value ?? DBNull.Value);
        if (c.ExecuteNonQuery() > 0) _changed = true;
    }

    private void SaveWatched(string path, double seconds, double length)
    {
        // The start and the end aren't places to go on from.
        if (seconds < 10 || (length > 0 && seconds > length * 0.95)) Run("DELETE FROM h.watched WHERE path = @p", ("@p", path));
        else Run("INSERT OR REPLACE INTO h.watched (path, seconds, length, at) VALUES (@p, @s, @l, @a)", ("@p", path), ("@s", seconds), ("@l", length), ("@a", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
    }

    private void SaveMarks(List<(string Path, string Tag)> marks)
    {
        Run("DELETE FROM main.marks");
        foreach (var (path, tag) in marks) Run("INSERT OR IGNORE INTO main.marks (path, tag) VALUES (@p, @t)", ("@p", path), ("@t", tag));
        _changed = true;
    }

    private void UseShots(Dictionary<string, bool> shots)
    {
        // Taken back: what Grim thinks by itself counts again.
        foreach (var path in _shots.Keys.Where(p => !shots.ContainsKey(p)))
            Run("UPDATE main.files SET shot = @s WHERE path = @p", ("@s", FileKinds.IsScreenshot(Path.GetDirectoryName(path) ?? "", Path.GetFileName(path))), ("@p", path));
        _shots = shots;
        foreach (var (path, on) in shots) Run("UPDATE main.files SET shot = @s WHERE path = @p COLLATE NOCASE", ("@s", on), ("@p", path));
        _changed = true;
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

    /// SQL for a view: a kind's name, "shots", "clips", "received", "watching" or anything else for all files.
    private static string Where(SqliteCommand c, string view, string? receivedFolder)
    {
        if (KindViews.TryGetValue(view, out var kind)) return $"f.kind = {(int)kind}";
        if (view == "shots") return "f.shot = 1";
        if (view == "watching") return "f.path IN (SELECT path FROM h.watched)";
        if (view != "received") return "1";
        if (receivedFolder is null) return "f.path IN (SELECT path FROM h.received)";
        AddUnder(c, "@got", receivedFolder);
        return $"(f.path IN (SELECT path FROM h.received) OR {Under("f.folder", "@got")})";
    }

    private static string Like(SqliteCommand c, string name, string text)
    {
        c.Parameters.AddWithValue(name, "%" + text.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%");
        return $"LIKE {name} ESCAPE '!'";
    }

    private const string From = "main.files f LEFT JOIN main.facts x ON x.path = f.path";

    /// Everything a question filters by.
    private static string Where(SqliteCommand c, FileQuery q, string? receivedFolder)
    {
        var where = Where(c, q.View, receivedFolder);
        if (q.Folder is { Length: > 0 }) { AddUnder(c, "@in", q.Folder); where += $" AND {Under("f.folder", "@in")}"; }
        if (q.Tag is not null) { c.Parameters.AddWithValue("@tag", q.Tag); where += " AND f.path IN (SELECT path FROM main.marks WHERE tag = @tag)"; }
        var words = q.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(8).ToList();
        for (var i = 0; i < words.Count; i++)
        {
            var like = Like(c, $"@w{i}", words[i]);
            where += q.Deep ? $" AND (f.name {like} OR f.game {like} OR x.words {like} OR x.title {like} OR x.artist {like} OR x.album {like})" : $" AND f.name {like}";
        }
        if (q.Rule is not null) where += $" AND ({RuleSql(c, q.Rule, receivedFolder)})";
        return where;
    }

    private static string RuleSql(SqliteCommand c, FileRule rule, string? receivedFolder)
    {
        var parts = new List<string>();
        foreach (var t in rule.Tests)
        {
            var p = $"@r{parts.Count}";
            string Number(string column, double unit, bool ago = false)
            {
                var value = double.TryParse(t.Value, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n * unit : 0;
                c.Parameters.AddWithValue(p, ago ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - value : value);
                return $"{column} {(t.Is == "less" != ago ? "<" : ">")} {p}";
            }
            // "|" can't be in a path: several folders, any of them.
            string InAny(string[] folders) => "(" + string.Join(" OR ", folders.Select((folder, i) => { AddUnder(c, $"{p}_{i}_", folder); return Under("f.folder", $"{p}_{i}_"); })) + ")";
            parts.Add(t.What switch
            {
                "kind" => Where(c, t.Value, receivedFolder),
                "folder" => InAny(t.Value.Split('|')),
                "size" => Number("f.size", 1e6),
                "age" => Number("f.date", 864e5, ago: true),
                "name" => $"f.name {Like(c, p, t.Value)}",
                "device" => t.Value.Length == 0 ? Where(c, "received", receivedFolder) : $"f.path IN (SELECT path FROM h.received WHERE device {Like(c, p, t.Value)})",
                "length" => $"(x.seconds > 0 AND {Number("x.seconds", 60)})",
                "tag" => $"f.path IN (SELECT path FROM main.marks WHERE tag = {Tag()})",
                "favorite" => "f.path IN (SELECT path FROM main.marks WHERE tag = '')",
                _ => "1",
            });
            if (t.Is == "not") parts[^1] = $"NOT ({parts[^1]})";
            string Tag() { c.Parameters.AddWithValue(p, t.Value); return p; }
        }
        // Parameters of "received" can be asked for twice: the folder is the same one.
        return parts.Count == 0 ? "1" : string.Join(rule.Any ? " OR " : " AND ", parts);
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
        foreach (var view in new[] { "shots", "received", "watching" })
        {
            using var c = db.CreateCommand();
            c.CommandText = $"SELECT COUNT(*), COALESCE(SUM(f.size), 0) FROM main.files f WHERE {Where(c, view, receivedFolder)}";
            using var r = c.ExecuteReader();
            r.Read();
            list.Add(new FileTotal(view, r.GetInt64(0), r.GetInt64(1)));
        }
        return list;
    }, []);

    private const string Columns = "f.id, f.name, f.folder, f.size, f.date, f.kind, f.shot, f.cloud, (SELECT device FROM h.received WHERE path = f.path), f.game, x.title, x.artist, x.album, x.track, x.seconds, x.width, x.height";

    private static List<IndexedFile> Read(SqliteCommand c)
    {
        var list = new List<IndexedFile>();
        using var r = c.ExecuteReader();
        while (r.Read())
            list.Add(new IndexedFile(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetInt64(4), (FileKind)r.GetInt32(5),
                                     r.GetBoolean(6), r.GetBoolean(7), Text(8))
            {
                Game = Text(9),
                Facts = r.IsDBNull(14) ? null : new FileFacts(Text(10), Text(11), Text(12), r.GetInt32(13), r.GetDouble(14), r.GetInt32(15), r.GetInt32(16)),
            });
        string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        return list;
    }

    /// The newest files, without the ones no kind claims (program data, source code).
    public List<IndexedFile> Recent(int count) => Ask(db =>
    {
        using var c = db.CreateCommand();
        c.CommandText = $"SELECT {Columns} FROM {From} WHERE f.kind <> 0 ORDER BY f.date DESC, f.id DESC LIMIT @n";
        c.Parameters.AddWithValue("@n", count);
        return Read(c);
    }, []);

    /// Heading and order of the parts a list can have.
    private static (string Key, string Order) Parts(string group, string way) => group switch
    {
        "day" => ("date(f.date / 1000, 'unixepoch', 'localtime')", $"f.date {way}"),
        "game" => ("COALESCE(f.game, '')", "COALESCE(f.game, '') = '', f.game COLLATE NOCASE, f.game, f.date DESC"),
        "artist" => ("COALESCE(x.artist, '')", "COALESCE(x.artist, '') = '', x.artist COLLATE NOCASE, x.artist, x.album COLLATE NOCASE, x.track, f.name COLLATE NOCASE"),
        "album" => ("COALESCE(x.album, '')", "COALESCE(x.album, '') = '', x.album COLLATE NOCASE, x.album, x.track, f.name COLLATE NOCASE"),
        _ => ("", ""),
    };

    private static string Order(FileQuery q)
    {
        var way = q.Descending ? "DESC" : "ASC";
        var by = Parts(q.Group, way).Order;
        if (by.Length == 0)
            by = (q.View == "watching" ? "(SELECT at FROM h.watched WHERE path = f.path)" : q.Sort switch
            {
                "name" => "f.name COLLATE NOCASE", "size" => "f.size", "length" => "x.seconds", "title" => "COALESCE(x.title, f.name) COLLATE NOCASE", _ => "f.date",
            }) + " " + way;
        return $"{by}, f.id {way}";
    }

    public FileList List(FileQuery q, string? receivedFolder) => Ask(db =>
    {
        using var c = db.CreateCommand();
        var where = Where(c, q, receivedFolder);
        c.CommandText = $"SELECT COUNT(*), COALESCE(SUM(f.size), 0) FROM {From} WHERE {where}";
        long count, bytes;
        using (var r = c.ExecuteReader()) { r.Read(); (count, bytes) = (r.GetInt64(0), r.GetInt64(1)); }

        List<FileGroup>? groups = null;
        var (key, order) = Parts(q.Group, q.Descending ? "DESC" : "ASC");
        if (key.Length > 0 && q.Heads)
        {
            groups = [];
            // One row of each part is enough to put the parts in the order of the files.
            var by = q.Group == "day" ? $"k {(q.Descending ? "DESC" : "ASC")}" : "k = '', k COLLATE NOCASE, k";
            c.CommandText = $"SELECT {key} AS k, COUNT(*) FROM {From} WHERE {where} GROUP BY k ORDER BY {by}";
            using var r = c.ExecuteReader();
            while (r.Read()) groups.Add(new FileGroup(r.GetString(0), r.GetInt64(1)));
        }

        c.CommandText = $"SELECT {Columns} FROM {From} WHERE {where} ORDER BY {Order(q)} LIMIT @limit OFFSET @offset";
        c.Parameters.AddWithValue("@limit", Math.Clamp(q.Limit, 1, 500));
        c.Parameters.AddWithValue("@offset", Math.Max(0, q.Offset));
        return new FileList(Read(c), count, bytes, groups);
    }, new FileList([], 0, 0));

    public long Count(FileQuery q, string? receivedFolder) => Ask(db =>
    {
        using var c = db.CreateCommand();
        c.CommandText = $"SELECT COUNT(*) FROM {From} WHERE {Where(c, q, receivedFolder)}";
        return Convert.ToInt64(c.ExecuteScalar());
    }, 0L);

    /// The ids of a stretch of a list, for selecting more than is on the screen.
    public List<long> Ids(FileQuery q, string? receivedFolder, int from, int count) => Ask(db =>
    {
        using var c = db.CreateCommand();
        c.CommandText = $"SELECT f.id FROM {From} WHERE {Where(c, q, receivedFolder)} ORDER BY {Order(q)} LIMIT @limit OFFSET @offset";
        c.Parameters.AddWithValue("@limit", count);
        c.Parameters.AddWithValue("@offset", from);
        var ids = new List<long>();
        using var r = c.ExecuteReader();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }, []);

    /// The files at these paths that are in the list.
    public Dictionary<string, IndexedFile> Known(IEnumerable<string> paths) => Ask(db =>
    {
        var known = new Dictionary<string, IndexedFile>(StringComparer.OrdinalIgnoreCase);
        using var c = db.CreateCommand();
        c.CommandText = $"SELECT {Columns} FROM {From} WHERE f.path = @p";
        var p = c.Parameters.Add("@p", SqliteType.Text);
        foreach (var path in paths) { p.Value = path; foreach (var f in Read(c)) known[path] = f; }
        return known;
    }, []);

    public string? Words(string path) => Ask(db =>
    {
        using var c = db.CreateCommand();
        c.CommandText = "SELECT words FROM main.facts WHERE path = @p";
        c.Parameters.AddWithValue("@p", path);
        return c.ExecuteScalar() as string;
    }, null);

    /// Files whose title, length and so on (or, with `words`, whose text) hasn't been read, the newest first.
    public List<FactsWanted> Unread(bool words, int count) => Ask(db =>
    {
        var list = new List<FactsWanted>();
        using var c = db.CreateCommand();
        var which = words ? $"f.shot = 1 AND f.kind = {(int)FileKind.Picture} AND x.words IS NULL" : $"f.kind IN ({(int)FileKind.Video}, {(int)FileKind.Audio}) AND x.seconds IS NULL";
        c.CommandText = $"SELECT f.path, f.size, f.modified, f.kind FROM {From} WHERE {which} AND f.cloud = 0 ORDER BY f.date DESC LIMIT @n";
        c.Parameters.AddWithValue("@n", count);
        using var r = c.ExecuteReader();
        while (r.Read()) list.Add(new FactsWanted(r.GetString(0), r.GetInt64(1), r.GetInt64(2), (FileKind)r.GetInt32(3)));
        return list;
    }, []);

    public (double Seconds, double Length)? Watched(string path) => Ask<(double, double)?>(db =>
    {
        using var c = db.CreateCommand();
        c.CommandText = "SELECT seconds, length FROM h.watched WHERE path = @p";
        c.Parameters.AddWithValue("@p", path);
        using var r = c.ExecuteReader();
        return r.Read() ? (r.GetDouble(0), r.GetDouble(1)) : null;
    }, null);

    /// Files with this name and size.
    public List<string> Same(string name, long size) => Ask(db =>
    {
        var list = new List<string>();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT path FROM main.files WHERE size = @s AND name = @n COLLATE NOCASE LIMIT 10";
        c.Parameters.AddWithValue("@s", size);
        c.Parameters.AddWithValue("@n", name);
        using var r = c.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }, []);

    /// Files that share their exact size with another one. The start of looking for duplicates.
    public List<(string Path, long Size)> SameSize(long atLeast) => Ask(db =>
    {
        var list = new List<(string, long)>();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT path, size FROM main.files WHERE cloud = 0 AND size >= @min AND size IN (SELECT size FROM main.files WHERE cloud = 0 AND size >= @min GROUP BY size HAVING COUNT(*) > 1) ORDER BY size DESC, path";
        c.Parameters.AddWithValue("@min", atLeast);
        using var r = c.ExecuteReader();
        while (r.Read()) list.Add((r.GetString(0), r.GetInt64(1)));
        return list;
    }, []);

    public List<string> Devices() => Ask(db =>
    {
        var list = new List<string>();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT DISTINCT device FROM h.received ORDER BY device";
        using var r = c.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }, []);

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
