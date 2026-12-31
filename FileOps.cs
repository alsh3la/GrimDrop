using System.ComponentModel;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace Drop;

public enum StepState { Planned = 0, Started = 1, Done = 2, Failed = 3, Undone = 4 }
public enum JobState { Running = 0, Done = 1, Partly = 2, Stopped = 3, Interrupted = 4, Undone = 5 }

/// One thing to one file or folder. Do: move, copy, bin, make, zip, unzip, restore.
public sealed class FileStep
{
    public long Id, Job;
    public string Do = "", From = "", To = "";
    public string? Temp, Token, Stamp, Error;
    public long Size;
    public StepState State;
    public long? Undoes;
}

/// What the user asked for at once. What: "report.pdf" or "3 items". Where: the folder it went to.
public sealed record FileJob(long Id, long At, string Do, string What, string Where, JobState State, long? Undoes, int Done, int Failed, bool CanUndo);

public sealed record FileProgress(long Id, string Do, string What, string Where, string Name, long Done, long Total, bool Paused, int Waiting);

/// Do: move, copy, bin, rename (Names beside Paths), make (Names[0] in To), zip (Paths into To\Names[0]), unzip (into To).
/// sort (Names[i] is the folder Paths[i] goes to; a taken name gets a number, and To is where they all come from).
/// Clash: what to do when a name is taken: null = ask first, "keep" both, "replace" (the old one goes to the Recycle Bin) or "skip".
public sealed record FileRequest(string Do, IReadOnlyList<string> Paths, string To = "", IReadOnlyList<string>? Names = null, string? Clash = null);

/// Problem: why nothing was started. Clashes: names that are taken, to ask about. Otherwise the job is on its way.
public sealed record FileAnswer(string? Problem = null, List<string>? Clashes = null, long Job = 0);

/// Changes files for the Files page, one job after another, so that anything can be stopped in the middle and undone later:
///   • every step is written to files-changes.db before it happens, and again when it's done
///   • copies grow under a temporary name and get the real one when they are complete
///   • a move to another drive copies, compares, and only then removes the originals
///   • nothing is overwritten and nothing is deleted for good: whatever has to go, goes to the Recycle Bin
public sealed class FileOps : IDisposable
{
    /// Thrown by the tests to stop in the middle, like a power cut.
    public sealed class CrashedException : Exception;
    public Action<string, FileStep>? At { get; set; }

    private readonly IRecycleBin _bin;
    private readonly IReadOnlyList<string> _system;
    private readonly Func<IEnumerable<string>> _kept;
    private readonly Func<string, string, bool> _sameDrive;
    private readonly SqliteConnection _db;
    private readonly Lock _dbLock = new();
    private readonly object _gate = new();
    private readonly Queue<long> _waiting = new();
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _go = new(true);
    private CancellationTokenSource _stop = new();
    private readonly string? _closed;
    private bool _closing;
    private long _runningId, _done, _total;
    private string _name = "";
    private FileJob? _running;

    /// Something started, went on or ended (often, and not on the UI thread).
    public event Action? Changed;
    /// A job ended: the job and what went wrong with single files.
    public event Action<FileJob, List<string>>? Finished;
    /// A file or folder has another path now.
    public event Action<string, string>? Moved;

    /// `system`: folders nothing is changed in. `kept`: folders that can't be moved or deleted themselves (Desktop, Documents…).
    public FileOps(string dataFolder, IRecycleBin bin, IReadOnlyList<string> system, Func<IEnumerable<string>> kept, Func<string, string, bool>? sameDrive = null)
    {
        (_bin, _system, _kept) = (bin, system, kept);
        _sameDrive = sameDrive ?? ((a, b) => string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase));
        Directory.CreateDirectory(dataFolder);
        var file = Path.Combine(dataFolder, "files-changes.db");
        try { _db = Open(file); }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
        {
            Log.Warn("files", "The history of changes was damaged, starting a new one");
            foreach (var end in new[] { "", "-wal", "-shm" }) if (File.Exists(file + end)) File.Move(file + end, file + end + ".damaged", overwrite: true);
            _db = Open(file);
        }
        catch (Exception ex)
        {
            // Nothing is changed without being written down first; the rest of Grim still works.
            Log.Error("files", "The history of changes can't be opened, so files can't be changed", ex);
            _closed = "Grim can’t write its list of changes right now, so it doesn’t change files. Restart Grim to try again.";
            _db = Open(":memory:");
        }
        Recover();
        _thread = new Thread(Work) { IsBackground = true, Name = "File changes" };
        _thread.Start();
    }

    private static SqliteConnection Open(string file)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        try
        {
            db.Open();
            using var c = db.CreateCommand();
            c.CommandText = """
                PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL;
                CREATE TABLE IF NOT EXISTS jobs (id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, do TEXT NOT NULL, what TEXT NOT NULL, place TEXT NOT NULL, state INTEGER NOT NULL, undoes INTEGER);
                CREATE TABLE IF NOT EXISTS steps (id INTEGER PRIMARY KEY AUTOINCREMENT, job INTEGER NOT NULL, do TEXT NOT NULL, src TEXT NOT NULL, dst TEXT NOT NULL, temp TEXT, token TEXT, stamp TEXT, size INTEGER NOT NULL,
                  state INTEGER NOT NULL, error TEXT, undoes INTEGER);
                CREATE INDEX IF NOT EXISTS steps_job ON steps(job);
                DELETE FROM jobs WHERE id <= (SELECT MAX(id) FROM jobs) - 500;
                DELETE FROM steps WHERE job NOT IN (SELECT id FROM jobs);
                """;
            c.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    public void Dispose()
    {
        lock (_gate) { _closing = true; _stop.Cancel(); _go.Set(); Monitor.PulseAll(_gate); }
        _thread.Join(TimeSpan.FromSeconds(5));
        lock (_dbLock) _db.Dispose();
    }

    // MARK: What is allowed

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    private static bool Inside(string path, string folder) => FileIndex.Inside(path, folder, StringComparison.OrdinalIgnoreCase);
    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// Why this can't be moved, renamed or deleted here, or null.
    public string? Guarded(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Length == 0) return "A whole drive can’t be changed here.";
        if (path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase)) return "It is in the Recycle Bin already.";
        // pagefile.sys, System Volume Information and the like.
        try { if ((File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) == (FileAttributes.Hidden | FileAttributes.System)) return $"Windows needs “{name}”."; } catch { }
        // The vault's locked files (Vault.cs), and the folder they are in.
        if (name.EndsWith(".grimlock", StringComparison.OrdinalIgnoreCase) || name.StartsWith("grim-vault", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json") || File.Exists(Path.Combine(path, "grim-vault.json"))) return $"“{name}” belongs to your vault. Change it on the Vault page.";
        if (_system.Any(s => Inside(path, s))) return $"“{name}” belongs to Windows or a program. Grim leaves those alone.";
        if (_system.Any(s => Inside(s, path)) || _kept().Any(k => Inside(k, path))) return $"Windows or Grim needs the folder “{name}”.";
        return null;
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    /// Why Windows wouldn't take this name, or null.
    public static string? NameProblem(string name)
    {
        if (name.Trim().Length == 0) return "Type a name first.";
        if (name.Any(c => c < ' ' || "\\/:*?\"<>|".Contains(c))) return "A name can’t have any of these: \\ / : * ? \" < > |";
        if (name[^1] is '.' or ' ') return "A name can’t end with a dot or a space.";
        if (Reserved.Contains(name.Split('.')[0].Trim())) return $"Windows keeps the name “{name}” for itself.";
        return name.Length > 240 ? "This name is too long." : null;
    }

    /// The first name of this kind that is free: "a.txt" → "a (2).txt".
    private static string FreeName(string path, HashSet<string> taken, bool folder)
    {
        if (!Exists(path) && !taken.Contains(path)) return path;
        var (dir, name) = (Path.GetDirectoryName(path)!, Path.GetFileName(path));
        var ext = folder ? "" : name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ? name[^7..] : Path.GetExtension(name);
        for (var i = 2; ; i++)
            if (Path.Combine(dir, $"{name[..^ext.Length]} ({i}){ext}") is var next && !Exists(next) && !taken.Contains(next)) return next;
    }

    // MARK: Asking for something

    public FileAnswer Do(FileRequest r)
    {
        if (_closed is not null) return new(_closed);
        var paths = r.Paths.Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (r.Do != "make" && paths.Count == 0) return new(r.Clash == "skip" ? null : "Nothing is selected.");
        if (paths.FirstOrDefault(p => !Exists(p)) is { } gone) return new($"“{Path.GetFileName(gone)}” isn’t there any more.");
        // What is in a chosen folder goes with it.
        var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        if (r.Do != "rename") paths.RemoveAll(p => { for (var up = Path.GetDirectoryName(p); up is not null; up = Path.GetDirectoryName(up)) if (set.Contains(up)) return true; return false; });
        if (r.Do is "move" or "bin" or "rename" or "sort" && paths.Select(Guarded).FirstOrDefault(g => g is not null) is { } guarded) return new(guarded);
        var to = r.To.Length > 0 ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(r.To)) : "";
        if (r.Do is "move" or "copy" or "make" or "zip" or "unzip")
        {
            if (!Directory.Exists(to)) return new("The folder isn’t there any more.");
            if (_system.Any(s => Inside(to, s))) return new("This folder belongs to Windows or a program. Grim doesn’t put files there.");
        }

        var steps = new List<FileStep>();
        var clashes = new List<string>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string what, string from, string dest) { steps.Add(new FileStep { Do = what, From = from, To = dest }); if (dest.Length > 0) taken.Add(dest); }

        switch (r.Do)
        {
            case "bin":
                foreach (var p in paths) Add("bin", p, "");
                break;
            case "make":
            case "zip":
            {
                var name = r.Names?.FirstOrDefault() ?? "";
                if (NameProblem(name) is { } wrong) return new(wrong);
                var dest = Path.Combine(to, name);
                if (Exists(dest) && r.Clash != "keep") return new($"There is already something named “{name}”.");
                Add(r.Do, "", FreeName(dest, taken, r.Do == "make"));
                if (r.Do == "zip") steps[0].From = string.Join('|', paths);          // "|" can't be in a name
                break;
            }
            case "unzip":
                foreach (var p in paths) Add("unzip", p, FreeName(Path.Combine(to, Path.GetFileNameWithoutExtension(p)), taken, true));
                break;
            case "rename":
                if (Renames(paths, r.Names ?? [], steps) is { } problem) return new(problem);
                break;
            case "sort":
                if (r.Names?.Count != paths.Count) return new("Some folders are missing.");
                if (r.Names.Any(n => _system.Any(s => Inside(n, s)))) return new("This folder belongs to Windows or a program. Grim doesn’t put files there.");
                for (var i = 0; i < paths.Count; i++) Add("move", paths[i], FreeName(Path.Combine(r.Names[i], Path.GetFileName(paths[i])), taken, Directory.Exists(paths[i])));
                if (r.Names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1) to = r.Names[0];
                break;
            case "move":
            case "copy":
                foreach (var p in paths)
                {
                    var folder = Directory.Exists(p);
                    if (folder && Inside(to, p)) return new($"The folder “{Path.GetFileName(p)}” can’t go into itself.");
                    var here = Same(Path.GetDirectoryName(p) ?? "", to);
                    if (here && r.Do == "move") continue;                             // already there
                    var dest = Path.Combine(to, Path.GetFileName(p));
                    if (here || taken.Contains(dest)) dest = FreeName(dest, taken, folder);
                    else if (Exists(dest))
                    {
                        if (r.Clash is null) { clashes.Add(Path.GetFileName(p)); continue; }
                        if (r.Clash == "skip") continue;
                        if (r.Clash == "keep") dest = FreeName(dest, taken, folder);
                        else
                        {
                            if (Inside(p, dest)) return new($"“{Path.GetFileName(p)}” can’t replace the folder it is in.");
                            if (Guarded(dest) is { } needed) return new(needed);
                            Add("bin", dest, "");
                        }
                    }
                    Add(r.Do, p, dest);
                }
                break;
            default: return new("Grim doesn’t know this.");
        }
        if (clashes.Count > 0) return new(null, clashes);
        if (steps.Count == 0) return new(r.Do == "move" && r.Clash is null ? "They are already in this folder." : r.Do == "rename" ? "The names stay the same." : "Everything was skipped.");
        return new(null, null, Queue(r.Do, paths.Count == 1 ? Path.GetFileName(paths[0]) : paths.Count == 0 ? r.Names![0] : $"{paths.Count:N0} items", to, steps, null));
    }

    private string? Renames(List<string> paths, IReadOnlyList<string> names, List<FileStep> steps)
    {
        if (names.Count != paths.Count) return "Some names are missing.";
        var to = paths.Select((p, i) => Path.Combine(Path.GetDirectoryName(p)!, names[i])).ToList();
        foreach (var n in names) if (NameProblem(n) is { } wrong) return wrong;
        if (to.GroupBy(t => t, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice) return $"“{Path.GetFileName(twice.Key)}” would be there twice.";
        var old = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        // A name that another chosen file still has (a → b, b → a): out of the way first, then to its new name.
        var second = new List<FileStep>();
        for (var i = 0; i < paths.Count; i++)
        {
            if (paths[i] == to[i]) continue;
            if (Same(paths[i], to[i]) || !old.Contains(to[i]))
            {
                if (!Same(paths[i], to[i]) && Exists(to[i])) return $"There is already something named “{names[i]}”.";
                second.Add(new FileStep { Do = "move", From = paths[i], To = to[i] });
                continue;
            }
            var away = Path.Combine(Path.GetDirectoryName(to[i])!, $".grim-{Guid.NewGuid():N}.part");
            steps.Add(new FileStep { Do = "move", From = paths[i], To = away });
            second.Add(new FileStep { Do = "move", From = away, To = to[i] });
        }
        // Names that become free first, then the ones that take them.
        steps.AddRange(second);
        return null;
    }

    public FileAnswer Undo(long job)
    {
        var steps = Steps(job);
        var was = Jobs(job).FirstOrDefault();
        if (was is not { CanUndo: true }) return new("This can’t be undone.");
        var back = steps.Where(s => s.State == StepState.Done).Reverse().Select(s => s.Do switch
        {
            "move" => new FileStep { Do = "move", From = s.To, To = s.From, Stamp = s.Stamp, Undoes = s.Id },
            "bin" => new FileStep { Do = "restore", From = s.From, To = s.From, Token = s.Token, Undoes = s.Id },
            _ => new FileStep { Do = "bin", From = s.To, Stamp = s.Stamp, Undoes = s.Id },
        }).ToList();
        return new(null, null, Queue(was.Do, was.What, was.Where, back, job));
    }

    /// The last job that can be undone. Not what Downloads sorted by itself: Ctrl+Z is for what the user did.
    public long? Last() => Jobs().FirstOrDefault(j => j.CanUndo && j.Do != "sort")?.Id;

    public void Pause(bool on) { if (on) _go.Reset(); else _go.Set(); Changed?.Invoke(); }

    /// Stops what is running. What is done stays, and can be undone.
    public void Stop() { lock (_gate) { _stop.Cancel(); _go.Set(); } }

    public FileProgress? Progress
    {
        get { lock (_gate) return _running is { } j ? new FileProgress(j.Id, j.Undoes is null ? j.Do : "undo", j.What, j.Where, _name, Interlocked.Read(ref _done), _total, !_go.IsSet, _waiting.Count) : null; }
    }

    /// For the tests: nothing is running or waiting.
    public bool Idle { get { lock (_gate) return _running is null && _waiting.Count == 0 && _runningId == 0; } }

    // MARK: History

    private SqliteCommand Command(string sql, params (string, object?)[] values)
    {
        var c = _db.CreateCommand();
        c.CommandText = sql;
        foreach (var (name, value) in values) c.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return c;
    }

    private long Queue(string what, string name, string where, List<FileStep> steps, long? undoes)
    {
        long id;
        lock (_dbLock)
        {
            using var tx = _db.BeginTransaction();
            using (var c = Command("INSERT INTO jobs (at, do, what, place, state, undoes) VALUES (@at, @do, @what, @place, 0, @u) RETURNING id",
                       ("@at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), ("@do", what), ("@what", name), ("@place", where), ("@u", undoes)))
            { c.Transaction = tx; id = (long)c.ExecuteScalar()!; }
            using (var c = Command("INSERT INTO steps (job, do, src, dst, token, stamp, size, state, undoes) VALUES (@j, @do, @f, @t, @tok, @st, 0, 0, @u)"))
            {
                c.Transaction = tx;
                foreach (var s in steps)
                {
                    c.Parameters.Clear();
                    foreach (var (n, v) in new (string, object?)[] { ("@j", id), ("@do", s.Do), ("@f", s.From), ("@t", s.To), ("@tok", s.Token), ("@st", s.Stamp), ("@u", s.Undoes) }) c.Parameters.AddWithValue(n, v ?? DBNull.Value);
                    c.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }
        lock (_gate) { _waiting.Enqueue(id); Monitor.PulseAll(_gate); }
        Changed?.Invoke();
        return id;
    }

    public List<FileStep> Steps(long job)
    {
        lock (_dbLock)
        {
            var list = new List<FileStep>();
            using var c = Command("SELECT id, job, do, src, dst, temp, token, stamp, size, state, error, undoes FROM steps WHERE job = @j ORDER BY id", ("@j", job));
            using var r = c.ExecuteReader();
            string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
            while (r.Read())
                list.Add(new FileStep { Id = r.GetInt64(0), Job = r.GetInt64(1), Do = r.GetString(2), From = r.GetString(3), To = r.GetString(4), Temp = Text(5), Token = Text(6), Stamp = Text(7), Size = r.GetInt64(8), State = (StepState)r.GetInt32(9), Error = Text(10), Undoes = r.IsDBNull(11) ? null : r.GetInt64(11) });
            return list;
        }
    }

    /// What was done, the last first.
    public List<FileJob> Jobs(long? only = null, int count = 200)
    {
        lock (_dbLock)
        {
            var list = new List<FileJob>();
            using var c = Command($"""
                SELECT j.id, j.at, j.do, j.what, j.place, j.state, j.undoes, (SELECT COUNT(*) FROM steps WHERE job = j.id AND state = 2), (SELECT COUNT(*) FROM steps WHERE job = j.id AND state = 3)
                FROM jobs j {(only is null ? "" : "WHERE j.id = @id")} ORDER BY j.id DESC LIMIT @n
                """, ("@n", count));
            if (only is not null) c.Parameters.AddWithValue("@id", only);
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                var (state, undoes, done) = ((JobState)r.GetInt32(5), r.IsDBNull(6) ? (long?)null : r.GetInt64(6), r.GetInt32(7));
                list.Add(new FileJob(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), state, undoes, done, r.GetInt32(8), undoes is null && done > 0 && state is not (JobState.Running or JobState.Undone)));
            }
            return list;
        }
    }

    private void Save(FileStep s)
    {
        lock (_dbLock)
        {
            using var c = Command("UPDATE steps SET do = @do, temp = @temp, token = @tok, stamp = @st, size = @s, state = @state, error = @e WHERE id = @id",
                ("@do", s.Do), ("@temp", s.Temp), ("@tok", s.Token), ("@st", s.Stamp), ("@s", s.Size), ("@state", (int)s.State), ("@e", s.Error), ("@id", s.Id));
            c.ExecuteNonQuery();
            if (s is { State: StepState.Done, Undoes: { } first })
            {
                using var u = Command("UPDATE steps SET state = 4 WHERE id = @id", ("@id", first));
                u.ExecuteNonQuery();
            }
        }
    }

    private void SetJob(long id, JobState state)
    {
        lock (_dbLock)
        {
            using var c = Command("UPDATE jobs SET state = @s WHERE id = @id", ("@s", (int)state), ("@id", id));
            c.ExecuteNonQuery();
            using var u = Command("UPDATE jobs SET state = 5 WHERE id = (SELECT undoes FROM jobs WHERE id = @id) AND NOT EXISTS (SELECT 1 FROM steps WHERE job = jobs.id AND state = 2)", ("@id", id));
            u.ExecuteNonQuery();
        }
    }

    // MARK: After a crash

    /// Jobs that were cut off (power, a crash, closing Grim): works out from the disk what the last step did, and clears its unfinished copy.
    private void Recover()
    {
        foreach (var job in Jobs(count: 500).Where(j => j.State == JobState.Running))
        {
            foreach (var s in Steps(job.Id).Where(s => s.State == StepState.Started))
                try
                {
                    if (s.Temp is not null) DeleteTemp(s.Temp);
                    bool from = Exists(s.From), to = s.To.Length > 0 && Exists(s.To);
                    s.State = s.Do switch
                    {
                        "move" when Same(s.From, s.To) => StepState.Done,
                        "move" when !from && to => s.Temp is null ? StepState.Done : Arrived(s),
                        "move" when from && to && s.Temp is not null => Copied(s),       // everything had arrived, only the originals weren't removed yet
                        "copy" or "zip" or "unzip" or "make" when to => StepState.Done,
                        "bin" when !from => StepState.Done,
                        "restore" when to => StepState.Done,
                        "move" when !from => StepState.Failed,
                        _ => StepState.Planned,
                    };
                    if (s.State == StepState.Done && s.Do == "bin") s.Token = _bin.Find(s.From);
                    if (s.State == StepState.Done && s.Do is not ("bin" or "restore")) s.Stamp = StampOf(s.To, s.Do != "move");
                    s.Temp = null;
                    Save(s);
                }
                catch (Exception ex) { Log.Error("files", "A change that was cut off couldn't be checked", ex); }
            SetJob(job.Id, JobState.Interrupted);
            Log.Warn("files", $"“{job.Do}” was cut off in the middle; see Files › Changes");
        }
    }

    private static StepState Copied(FileStep s) { s.Do = "copy"; s.Error = "Copied, but the original is still there."; return StepState.Done; }

    private static void DeleteTemp(string temp)
    {
        // Only ever something this class made.
        if (!Path.GetFileName(temp).StartsWith(".grim-") || !temp.EndsWith(".part")) return;
        try
        {
            if (Directory.Exists(temp))
            {
                foreach (var f in new DirectoryInfo(temp).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)) if (f.Attributes.HasFlag(FileAttributes.ReadOnly)) f.Attributes &= ~FileAttributes.ReadOnly;
                Directory.Delete(temp, recursive: true);
            }
            else if (File.Exists(temp)) { File.SetAttributes(temp, FileAttributes.Normal); File.Delete(temp); }
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    // MARK: Working

    private void Work()
    {
        while (true)
        {
            long id;
            lock (_gate)
            {
                _runningId = 0;
                while (_waiting.Count == 0 && !_closing) Monitor.Wait(_gate);
                if (_closing) return;                                          // the ones that wait are marked as cut off at the next start
                id = _runningId = _waiting.Dequeue();
                _stop = new();
                _go.Set();
            }
            try
            {
                var job = Jobs(id)[0];
                lock (_gate) { _running = job; _name = ""; Interlocked.Exchange(ref _done, 0); _total = 0; }
                Changed?.Invoke();
                var steps = Steps(id);
                var problems = new List<string>();
                RunAll(steps, problems, _stop.Token);
                if (_closing && _stop.IsCancellationRequested) return;
                SetJob(id, _stop.IsCancellationRequested ? JobState.Stopped : steps.All(s => s.State == StepState.Done) ? JobState.Done : JobState.Partly);
                lock (_gate) _running = null;
                Finished?.Invoke(Jobs(id)[0], problems);
            }
            catch (CrashedException) { return; }
            catch (Exception ex) { Log.Error("files", "A change to files failed", ex); Finish(id, ex); }
            finally { lock (_gate) _running = null; Changed?.Invoke(); }
        }
    }

    private void Finish(long id, Exception ex)
    {
        try { SetJob(id, JobState.Partly); lock (_gate) _running = null; Finished?.Invoke(Jobs(id)[0], [ex.Message]); } catch (Exception again) { Log.Quiet(again); }
    }

    private void RunAll(List<FileStep> steps, List<string> problems, CancellationToken stop)
    {
        // How much there is to do, and whether it fits, before anything is touched.
        var need = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in steps)
        {
            if (stop.IsCancellationRequested) return;
            var writes = s.Do is "copy" or "zip" or "unzip" || (s.Do == "move" && !_sameDrive(s.From, s.To));
            try
            {
                s.Size = s.Do switch { "zip" => s.From.Split('|').Sum(p => Measure(p, writes)), "unzip" => ZipSize(s.From), "make" or "restore" => 0, _ => writes || s.Do == "bin" ? Measure(s.From, writes) : 0 };
                if (writes) { _total += s.Size; var root = Path.GetPathRoot(s.To) ?? ""; need[root] = need.GetValueOrDefault(root) + s.Size; }
            }
            catch (Exception ex) when (Expected(ex)) { Fail(s, ex, problems); }
        }
        foreach (var (root, bytes) in need)
            if (FreeSpace(root) is { } free && free < bytes + (20 << 20))
            {
                problems.Add($"There isn’t enough space on {root.TrimEnd('\\')}: {Size(bytes)} is needed and {Size(free)} is free.");
                foreach (var s in steps.Where(s => s.State == StepState.Planned)) { s.State = StepState.Failed; Save(s); }
                return;
            }

        // When the old file couldn't go to the bin, the new one must not take its place: its step sees that the name is taken.
        foreach (var s in steps.Where(s => s.State == StepState.Planned))
        {
            if (stop.IsCancellationRequested) return;
            lock (_gate) _name = Path.GetFileName(s.Do == "zip" ? s.To : s.From.Length > 0 ? s.From : s.To);
            Changed?.Invoke();
            try
            {
                Check(s);
                if (s.Do is "copy" or "zip" or "unzip" || (s.Do == "move" && !_sameDrive(s.From, s.To))) s.Temp = Path.Combine(Path.GetDirectoryName(s.To)!, $".grim-{s.Id}.part");
                s.State = StepState.Started;
                Save(s);
                At?.Invoke("started", s);
                Run(s, stop);
                At?.Invoke("finished", s);
                s.Temp = null;
                s.State = StepState.Done;
                Save(s);
                if (s.Error is not null) problems.Add($"{Path.GetFileName(s.From)}: {s.Error}");
                if (s.Do is "move" or "restore") Moved?.Invoke(s.From, s.To);
            }
            catch (OperationCanceledException)
            {
                if (s.Temp is not null) DeleteTemp(s.Temp);
                (s.Temp, s.State) = (null, StepState.Planned);
                Save(s);
                return;
            }
            catch (Exception ex) when (Expected(ex))
            {
                if (s.Temp is not null) DeleteTemp(s.Temp);
                s.Temp = null;
                Fail(s, ex, problems);
                // A replaced file whose replacement didn't arrive comes back.
                if (s.Do is "move" or "copy" && steps.LastOrDefault(b => b is { Do: "bin", State: StepState.Done } && Same(b.From, s.To)) is { Token: { } token } old && !Exists(s.To))
                    try { _bin.Restore(token, old.From); old.State = StepState.Undone; Save(old); } catch (Exception again) { Log.Quiet(again); }
            }
        }
    }

    private static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or System.Security.SecurityException or ArgumentException;

    private void Fail(FileStep s, Exception ex, List<string> problems)
    {
        s.State = StepState.Failed;
        s.Error = ex switch
        {
            UnauthorizedAccessException => "Windows doesn’t let you change it.",
            FileNotFoundException or DirectoryNotFoundException => "It isn’t there any more.",
            IOException when (ex.HResult & 0xFFFF) is 32 or 33 => "It is open in another program.",
            IOException when (ex.HResult & 0xFFFF) is 39 or 112 => "The drive is full.",
            _ => ex.Message,
        };
        Save(s);
        problems.Add($"{Path.GetFileName(s.From.Length > 0 && s.Do != "zip" ? s.From : s.To)}: {s.Error}");
    }

    /// Right before a step: things may have changed since it was asked for.
    private void Check(FileStep s)
    {
        if (s.Do is "copy" or "move" or "bin" or "unzip" && !Exists(s.From)) throw new FileNotFoundException();
        if (s.To.Length > 0 && Exists(s.To) && !(s.Do == "move" && Same(s.From, s.To))) throw new IOException("Something with this name is already there.");
        if (s.Undoes is null) return;
        if (s.Stamp is not null && StampOf(s.From, s.Do == "bin") != s.Stamp) throw new IOException("It was changed since, so it stays.");
        if (s.Do == "restore" && s.Token is null) throw new IOException("It isn’t in the Recycle Bin any more.");
    }

    private void Run(FileStep s, CancellationToken stop)
    {
        switch (s.Do)
        {
            case "make": Directory.CreateDirectory(s.To); break;
            case "bin":
                if (_bin.WhyNot(s.From, s.Size) is { } why) throw new IOException(why);
                s.Token = _bin.Put(s.From);
                return;
            case "restore": _bin.Restore(s.Token!, s.To); return;
            case "zip": Zip(s, stop); Rename(s.Temp!, s.To); break;
            case "unzip": Unzip(s, stop); Rename(s.Temp!, s.To); break;
            case "copy": Copy(s.From, s.Temp!, null, stop); Rename(s.Temp!, s.To); break;
            case "move" when s.Temp is null:
                Directory.CreateDirectory(Path.GetDirectoryName(s.To)!);
                Rename(s.From, s.To);
                break;
            case "move":
                Directory.CreateDirectory(Path.GetDirectoryName(s.To)!);
                var copied = new List<(string From, string To, long Size, DateTime Date)>();
                Copy(s.From, s.Temp!, copied, stop);
                foreach (var c in copied) if (!SameContent(c.From, c.To, stop)) throw new IOException("The copy isn’t the same as the original, so the original stays.");
                At?.Invoke("compared", s);
                Rename(s.Temp!, s.To);
                At?.Invoke("arrived", s);
                if (!RemoveOriginals(s, copied)) Copied(s);
                break;
        }
        s.Stamp = StampOf(s.To, s.Do != "move");
    }

    private static void Rename(string from, string to) { if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to); }

    /// Tells later whether something is still what it was. `deep`: with everything in a folder.
    private static string StampOf(string path, bool deep)
    {
        if (File.Exists(path)) return $"{new FileInfo(path).Length}:{File.GetLastWriteTimeUtc(path).Ticks}";
        if (!deep) return "folder";
        long count = 0, bytes = 0, last = 0;
        foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", Everything)) { count++; bytes += f.Length; last = Math.Max(last, f.LastWriteTimeUtc.Ticks); }
        return $"{count}:{bytes}:{last}";
    }

    private static readonly EnumerationOptions Everything = new() { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };

    /// `strict`: a link inside would be followed or lost when copying, so that is said before anything starts.
    private static long Measure(string path, bool strict)
    {
        if (File.Exists(path))
        {
            var f = new FileInfo(path);
            if (strict && f.LinkTarget is not null) throw new IOException("It is a link to another file. Use Explorer for it.");
            return f.Length;
        }
        long bytes = 0;
        void Walk(DirectoryInfo dir)
        {
            foreach (var e in dir.EnumerateFileSystemInfos())
                if (e.Attributes.HasFlag(FileAttributes.ReparsePoint) && e.LinkTarget is not null) { if (strict) throw new IOException($"It has a link to somewhere else in it (“{e.Name}”). Use Explorer for it."); }
                else if (e is DirectoryInfo sub) Walk(sub);
                else bytes += ((FileInfo)e).Length;
        }
        var top = new DirectoryInfo(path);
        if (top.LinkTarget is not null) { if (strict) throw new IOException("It is a link to another folder. Use Explorer for it."); return 0; }
        Walk(top);
        return bytes;
    }

    private static long? FreeSpace(string root) { try { return new DriveInfo(root).AvailableFreeSpace; } catch { return null; } }

    private static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / 1073741824.0:0.#} GB" : $"{Math.Max(1, bytes >> 20)} MB";

    /// Counts what was done, waits while paused, and stops when asked to.
    private void Tick(long bytes, CancellationToken stop)
    {
        var before = Interlocked.Add(ref _done, bytes) - bytes;
        if (!_go.IsSet) _go.Wait(stop);
        stop.ThrowIfCancellationRequested();
        if (before >> 23 != (before + bytes) >> 23) Changed?.Invoke();
    }

    // MARK: Copying

    private void Copy(string from, string to, List<(string, string, long, DateTime)>? copied, CancellationToken stop)
    {
        if (File.Exists(from))
        {
            var info = new FileInfo(from);
            var (size, date) = (info.Length, info.LastWriteTimeUtc);
            CopyFile(from, to, stop);
            copied?.Add((from, to, size, date));
            At?.Invoke("file", new FileStep { From = from, To = to });
            return;
        }
        var dir = new DirectoryInfo(from);
        Directory.CreateDirectory(to);
        foreach (var e in dir.EnumerateFileSystemInfos())
        {
            if (e.LinkTarget is not null) throw new IOException($"It has a link to somewhere else in it (“{e.Name}”). Use Explorer for it.");
            Copy(e.FullName, Path.Combine(to, e.Name), copied, stop);
        }
        try
        {
            File.SetAttributes(to, dir.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly | FileAttributes.Directory));
            Directory.SetCreationTimeUtc(to, dir.CreationTimeUtc);
            Directory.SetLastWriteTimeUtc(to, dir.LastWriteTimeUtc);
        }
        catch (Exception ex) when (Expected(ex)) { Log.Quiet(ex); }
    }

    private void CopyFile(string from, string to, CancellationToken stop)
    {
        if (!OperatingSystem.IsWindows())
        {
            using (var a = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var b = new FileStream(to, FileMode.CreateNew)) Pour(a, b, long.MaxValue, stop);
            File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(from));
            return;
        }
        // Windows' own copying keeps everything that belongs to a file: dates, attributes and where it was downloaded from.
        long had = 0;
        Exception? thrown = null;
        CopyProgress progress = (_, now, _, _, _, _, _, _, _) =>
        {
            try { Tick(now - had, stop); had = now; return 0; }
            catch (Exception ex) { thrown = ex; return 1; }                     // PROGRESS_CANCEL: Windows removes the half copy
        };
        var cancel = 0;
        var ok = CopyFileEx(Long(from), Long(to), progress, IntPtr.Zero, ref cancel, 1);        // COPY_FILE_FAIL_IF_EXISTS
        var code = Marshal.GetLastWin32Error();
        GC.KeepAlive(progress);
        if (thrown is not null) throw thrown;
        if (!ok) throw code == 5 ? new UnauthorizedAccessException() : new IOException(new Win32Exception(code).Message, unchecked((int)0x8007_0000) | code);
    }

    private static string Long(string path) => path.Length < 240 || path.StartsWith(@"\\?\") ? path : path.StartsWith(@"\\") ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    private delegate uint CopyProgress(long total, long done, long streamSize, long streamDone, uint stream, uint reason, IntPtr from, IntPtr to, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CopyFileEx(string from, string to, CopyProgress progress, IntPtr data, ref int cancel, uint flags);

    private void Pour(Stream from, Stream to, long atMost, CancellationToken stop)
    {
        var buffer = new byte[1 << 18];
        long all = 0;
        for (int n; (n = from.Read(buffer)) > 0;)
        {
            if ((all += n) > atMost) throw new InvalidDataException("This .zip is damaged.");
            to.Write(buffer, 0, n);
            Tick(n, stop);
        }
    }

    private static bool SameContent(string a, string b, CancellationToken stop)
    {
        using var x = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        using var y = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        if (x.Length != y.Length) return false;
        byte[] p = new byte[1 << 20], q = new byte[1 << 20];
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            var n = x.ReadAtLeast(p, p.Length, throwOnEndOfStream: false);
            if (n != y.ReadAtLeast(q, q.Length, throwOnEndOfStream: false) || !p.AsSpan(0, n).SequenceEqual(q.AsSpan(0, n))) return false;
            if (n == 0) return true;
        }
    }

    /// Where the originals wait to be removed, beside where they were.
    private static string Old(FileStep s) => Path.Combine(Path.GetDirectoryName(s.From)!, $".grim-{s.Id}.part");

    /// Removes the originals after a move to another drive: all of them or, when something in them changed meanwhile or is open, none.
    /// They get another name first, which only works when nobody is using them, and nothing can be added to them any more after that.
    private bool RemoveOriginals(FileStep s, List<(string From, string To, long Size, DateTime Date)> copied)
    {
        var old = Old(s);
        try { Rename(s.From, old); } catch (Exception ex) when (Expected(ex)) { Log.Quiet(ex); return false; }
        At?.Invoke("aside", s);
        try
        {
            var now = File.Exists(old) ? [new FileInfo(old)] : new DirectoryInfo(old).EnumerateFiles("*", Everything).ToList();
            var was = copied.ToDictionary(c => old + c.From[s.From.Length..], StringComparer.Ordinal);
            if (now.Count == was.Count && now.All(f => was.TryGetValue(f.FullName, out var c) && f.Length == c.Size && f.LastWriteTimeUtc == c.Date))
            {
                DeleteTemp(old);
                return true;
            }
        }
        catch (Exception ex) when (Expected(ex)) { Log.Quiet(ex); }
        Rename(old, s.From);
        return false;
    }

    /// After a crash: the same decision again, from what is on the disk.
    private static StepState Arrived(FileStep s)
    {
        var old = Old(s);
        if (!Exists(old)) return StepState.Done;
        if (StampOf(old, true) == StampOf(s.To, true)) { DeleteTemp(old); return StepState.Done; }
        // Something was added or changed at the last moment, or some were removed already: then what is left stays where it was.
        Rename(old, s.From);
        s.Error = "Moved, but some of the originals are still there.";
        return StepState.Done;
    }

    // MARK: .zip

    private static long ZipSize(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        if (zip.Entries.Any(e => e.IsEncrypted)) throw new InvalidDataException("This .zip needs a password. Open it in Explorer or its own program.");
        return zip.Entries.Sum(e => e.Length);
    }

    private void Zip(FileStep s, CancellationToken stop)
    {
        using var zip = new ZipArchive(new FileStream(s.Temp!, FileMode.CreateNew), ZipArchiveMode.Create);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Put(string path, string name)
        {
            var date = File.GetLastWriteTime(path);
            if (Directory.Exists(path))
            {
                var any = false;
                foreach (var e in new DirectoryInfo(path).EnumerateFileSystemInfos()) { any = true; Put(e.FullName, $"{name}/{e.Name}"); }
                if (!any) zip.CreateEntry(name + "/");
                return;
            }
            // Pictures, videos and archives are packed already: trying again only takes time.
            var packed = FileKinds.Of(path) is FileKind.Video or FileKind.Audio or FileKind.Archive or FileKind.Picture;
            var entry = zip.CreateEntry(name, packed ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
            entry.LastWriteTime = date.Year is < 1980 or > 2107 ? new DateTime(1980, 1, 1) : date;
            using var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var to = entry.Open();
            Pour(from, to, long.MaxValue, stop);
        }
        foreach (var p in s.From.Split('|'))
        {
            var name = Path.GetFileName(p);
            for (var i = 2; !used.Add(name); i++) name = $"{Path.GetFileNameWithoutExtension(p)} ({i}){Path.GetExtension(p)}";       // the same name from two folders
            Put(p, name);
        }
    }

    private void Unzip(FileStep s, CancellationToken stop)
    {
        // Windows marks what comes from the internet and warns before opening it. What comes out of such a .zip is marked too.
        byte[]? mark = null;
        if (OperatingSystem.IsWindows()) try { mark = File.ReadAllBytes(s.From + ":Zone.Identifier"); } catch { }
        var top = Directory.CreateDirectory(s.Temp!).FullName;
        using var zip = ZipFile.OpenRead(s.From);
        foreach (var e in zip.Entries)
        {
            stop.ThrowIfCancellationRequested();
            var parts = e.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToArray();
            if (parts.Length == 0) continue;
            // "../../Startup/x.exe" and the like must not get out of the folder.
            if (parts.Any(p => p == ".." || NameProblem(p) is not null)) throw new InvalidDataException($"It has a name in it that Windows can’t use: “{e.FullName}”.");
            var path = Path.Combine([top, .. parts]);
            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var from = e.Open())
            using (var to = new FileStream(path, FileMode.CreateNew)) Pour(from, to, e.Length, stop);
            if (mark is not null) try { File.WriteAllBytes(path + ":Zone.Identifier", mark); } catch (Exception ex) { Log.Quiet(ex); }
            try { File.SetLastWriteTime(path, e.LastWriteTime.LocalDateTime); } catch (ArgumentOutOfRangeException) { }
        }
    }
}
