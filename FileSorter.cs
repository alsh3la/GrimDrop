using System.Text.Json;

namespace Drop;

/// Where a kind of file goes. Kind: "picture"… for the ready-made ones, "" for the user's own, which look at the name.
public sealed class SortRule
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    /// One of these is in the name: "invoice, receipt".
    public string Words { get; set; } = "";
    /// It ends in one of these: "psd, ai".
    public string Endings { get; set; } = "";
    /// A folder in Downloads ("Pictures") or a whole path. "" = it stays in Downloads.
    public string To { get; set; } = "";
    public bool On { get; set; } = true;
}

/// Downloads that sort themselves: after a while, a new file moves to the folder its rule says (downloads.json).
///   • off until the user turns it on, and then only for what arrives from that moment; what was there before is moved when the user says so
///   • only files right in Downloads. Folders, unfinished downloads, hidden files and files that are open stay
///   • FileOps moves them, so nothing is overwritten and Files › Changes can undo it
///   • a file is sorted once: when it comes back, by Undo or by hand, it stays
public sealed class FileSorter : IDisposable
{
    public const int MostRules = 100, MostKept = 3000;
    public static readonly int[] Waits = [1, 10, 60, 1440, 10080];

    private sealed class Config
    {
        public bool On { get; set; }
        public long Since { get; set; }                       // when it was turned on, in ms
        public int Wait { get; set; } = 10;                   // minutes
        public bool Tell { get; set; } = true;
        public List<SortRule>? Rules { get; set; }
        public List<string> Sorted { get; set; } = [];        // the files that were sorted, by ending, size and date
    }

    /// Why: "" = goes to To; "stays" = no rule or a rule that keeps it; "back" = was sorted before; "part" = still downloading; "cloud"; "closed" = the folder can't be reached.
    /// Due: when it goes by itself, or null.
    public sealed record Found(string Path, long Size, long Arrived, SortRule? Rule, string? To, string Why, DateTime? Due)
    {
        public string Name => System.IO.Path.GetFileName(Path);
    }

    private readonly string _file;
    private readonly Func<string> _downloads;
    private readonly Func<FileRequest, FileAnswer> _move;
    private readonly Func<bool> _paused;
    private readonly IReadOnlyList<string> _system;
    private readonly Func<DateTime> _now;
    private readonly Config _config;
    private readonly Lock _lock = new();
    private readonly Timer _timer;
    private readonly Dictionary<string, DateTime> _seen = new(StringComparer.OrdinalIgnoreCase);       // files that were moved here while Grim watched
    private readonly Dictionary<string, DateTime> _again = new(StringComparer.OrdinalIgnoreCase);      // couldn't be moved: not before then
    private readonly Dictionary<string, string> _sent = new(StringComparer.OrdinalIgnoreCase);         // being moved right now, with its key
    private HashSet<string>? _there;                          // what was in Downloads at the last look
    private DateTime _looked;
    private string _where = "";
    private int _busy;

    public event Action? Changed;
    /// Files were moved by themselves: from where to where.
    public event Action<List<(string From, string To)>>? Moved;

    public FileSorter(string file, Func<string> downloads, Func<FileRequest, FileAnswer> move, Func<bool> paused, IReadOnlyList<string> system, Func<DateTime>? now = null)
    {
        (_file, _downloads, _move, _paused, _system, _now) = (file, downloads, move, paused, system, now ?? (() => DateTime.UtcNow));
        try { _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(file)) ?? new(); }
        catch { _config = new(); }
        // A file edited by hand, or from a backup.
        if (!Waits.Contains(_config.Wait)) _config.Wait = 10;
        _config.Sorted ??= [];
        _config.Rules = Clean(_config.Rules);
        _timer = new Timer(_ => Tick());
    }

    public void Start() => _timer.Change(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30));
    public void Dispose() => _timer.Dispose();

    // MARK: Rules

    private static readonly (string Kind, string To)[] Ready =
        [("picture", "Pictures"), ("video", "Videos"), ("audio", "Music"), ("document", "Documents"), ("archive", "Archives"), ("app", "Installers")];

    /// The user's own rules first, then every ready-made one exactly once.
    private static List<SortRule> Clean(List<SortRule>? rules)
    {
        var given = (rules ?? []).OfType<SortRule>().Where(r => r.Id is not null && r.Kind is not null && r.Words is not null && r.Endings is not null && r.To is not null).ToList();
        var own = given.Where(r => r.Kind.Length == 0 && r.Id.Length > 0 && (List(r.Words).Count > 0 || Ends(r.Endings).Count > 0)).DistinctBy(r => r.Id).Take(MostRules);
        return [.. own, .. Ready.Select(k => given.FirstOrDefault(r => r.Kind == k.Kind) ?? new SortRule { Kind = k.Kind, To = k.To }).Select(r => { r.Id = r.Kind; return r; })];
    }

    private static List<string> List(string text) => text.Split([',', ';', '\n', '،'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    private static List<string> Ends(string text) => text.Split([',', ';', ' ', '\n', '،'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(e => "." + e.TrimStart('*', '.')).Where(e => e.Length > 1).ToList();

    public static bool Fits(SortRule rule, string name)
    {
        if (rule.Kind.Length > 0) return FileKinds.Of(name).ToString().Equals(rule.Kind, StringComparison.OrdinalIgnoreCase);
        var (words, ends) = (List(rule.Words), Ends(rule.Endings));
        if (words.Count == 0 && ends.Count == 0) return false;
        return (words.Count == 0 || words.Any(w => Path.GetFileNameWithoutExtension(name).Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            && (ends.Count == 0 || ends.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)));
    }

    public List<SortRule> Rules { get { lock (_lock) return _config.Rules!.Select(Copy).ToList(); } }
    private static SortRule Copy(SortRule r) => new() { Id = r.Id, Kind = r.Kind, Words = r.Words, Endings = r.Endings, To = r.To, On = r.On };

    /// Adds a rule of the user's own, or changes one. Returns what is wrong with it, or null.
    public string? Put(string id, string words, string endings, string to)
    {
        if (List(words).Count == 0 && Ends(endings).Count == 0) return "Type a word or an ending first.";
        if (words.Length > 300 || endings.Length > 300) return "That is too long for one rule. Make two.";
        if (Ends(endings).FirstOrDefault(e => FileOps.NameProblem("a" + e) is not null) is { } bad) return $"“{bad}” can’t be the end of a file’s name.";
        if (Problem(to) is { } problem) return problem;
        lock (_lock)
        {
            var rules = _config.Rules!;
            var rule = rules.FirstOrDefault(r => r.Kind.Length == 0 && r.Id == id);
            if (rule is null)
            {
                if (rules.Count >= MostRules + Ready.Length) return $"There can be {MostRules} rules at most.";
                rules.Insert(rules.Count(r => r.Kind.Length == 0), rule = new SortRule { Id = Guid.NewGuid().ToString("N")[..10] });
            }
            (rule.Words, rule.Endings, rule.To) = (words.Trim(), endings.Trim(), Short(to));
            Save();
        }
        Changed?.Invoke();
        return null;
    }

    public string? SetFolder(string id, string to)
    {
        if (Problem(to) is { } problem) return problem;
        Edit(id, r => r.To = Short(to));
        return null;
    }

    public void SetRule(string id, bool on) => Edit(id, r => r.On = on);
    public void RemoveRule(string id) { lock (_lock) { _config.Rules!.RemoveAll(r => r.Kind.Length == 0 && r.Id == id); Save(); } Changed?.Invoke(); }

    private void Edit(string id, Action<SortRule> change)
    {
        lock (_lock)
        {
            if (_config.Rules!.FirstOrDefault(r => r.Id == id) is not { } rule) return;
            change(rule);
            Save();
        }
        Changed?.Invoke();
    }

    private string? Problem(string to)
    {
        if (to.Length == 0 || !Path.IsPathRooted(to)) return to.Length == 0 || to.Split('\\', '/').All(p => FileOps.NameProblem(p) is null && p != "..") ? null : "This folder can’t be used.";
        return _system.Any(s => FileIndex.Inside(to, s, StringComparison.OrdinalIgnoreCase)) ? "This folder belongs to Windows or a program. Grim doesn’t put files there." : null;
    }

    /// In Downloads: only the rest of the path, so it is right on another PC too.
    private string Short(string to)
    {
        var top = Path.TrimEndingDirectorySeparator(_downloads());
        if (!Path.IsPathRooted(to)) return to;
        to = Path.TrimEndingDirectorySeparator(to);
        return string.Equals(to, top, StringComparison.OrdinalIgnoreCase) ? "" : FileIndex.Inside(to, top, StringComparison.OrdinalIgnoreCase) ? to[(top.Length + 1)..] : to;
    }

    public string Folder => _downloads();

    // MARK: Choices

    public bool On
    {
        get { lock (_lock) return _config.On; }
        set
        {
            lock (_lock)
            {
                if (_config.On == value) return;
                _config.On = value;
                if (value) (_config.Since, _there) = (Ms(_now()), null);           // what came while it was off isn't new
                Save();
            }
            Changed?.Invoke();
        }
    }

    public int Wait { get { lock (_lock) return _config.Wait; } set { if (Waits.Contains(value)) { lock (_lock) { _config.Wait = value; Save(); } Changed?.Invoke(); } } }
    public bool Tell { get { lock (_lock) return _config.Tell; } set { lock (_lock) { _config.Tell = value; Save(); } Changed?.Invoke(); } }

    private void Save()
    {
        try { SetupBackup.Write(_file, JsonSerializer.Serialize(_config)); }
        catch (Exception ex) { Log.Error("sort", "The choices for Downloads couldn't be saved", ex); }
    }

    private static long Ms(DateTime utc) => new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeMilliseconds();

    // MARK: Looking

    private static string Key(FileInfo f) => $"{f.Extension.ToLowerInvariant()}|{f.Length}|{f.LastWriteTimeUtc.Ticks}";

    private static readonly string[] Unfinished = [".crdownload", ".part", ".partial", ".download", ".opdownload", ".!qb", ".!ut", ".aria2", ".fdmdownload", ".tmp"];

    /// Everything right in Downloads that isn't hidden, the newest first, with where it would go.
    public List<Found> Look()
    {
        lock (_lock)
        {
            var top = _downloads();
            var now = _now();
            if (_where != top) { _there = null; _seen.Clear(); _where = top; }
            List<FileInfo> all;
            try { all = new DirectoryInfo(top).EnumerateFiles().ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }

            var parts = all.Where(f => Unfinished.Contains(f.Extension, StringComparer.OrdinalIgnoreCase)).Select(f => f.Name).ToList();
            var list = new List<Found>();
            var here = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var was = new HashSet<string>(_config.Sorted);
            foreach (var f in all)
                try
                {
                    here.Add(f.FullName);
                    if (FileKinds.SkipFile(f.Name, f.Attributes) || Unfinished.Contains(f.Extension, StringComparer.OrdinalIgnoreCase) || f.LinkTarget is not null) continue;
                    // Copied: made now, changed long ago. Downloaded: made when it began, changed when it ended. Moved here: both long ago, but it wasn't here at the last look.
                    if (_there is not null && !_there.Contains(f.FullName) && Latest(now, f.CreationTimeUtc, f.LastWriteTimeUtc) < _looked) _seen[f.FullName] = now;
                    var arrived = Latest(now, f.CreationTimeUtc, f.LastWriteTimeUtc, _seen.GetValueOrDefault(f.FullName));
                    var rule = _config.Rules!.FirstOrDefault(r => r.On && Fits(r, f.Name));
                    var to = rule is { To.Length: > 0 } ? Path.Combine(top, rule.To) : null;
                    // Firefox puts an empty "a.zip" beside "a.x1y2.zip.part" until it's done.
                    var stem = Path.GetFileNameWithoutExtension(f.Name);
                    var why = f.Length == 0 || parts.Any(p => p.StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase)) ? "part"
                        : to is null ? "stays"
                        : FileKinds.CloudOnly(f.Attributes) ? "cloud"
                        : !Reachable(rule!.To, to) ? "closed"
                        : was.Contains(Key(f)) ? "back" : "";
                    DateTime? due = why == "" && _config.On && Ms(arrived) >= _config.Since ? arrived.AddMinutes(_config.Wait) : null;
                    if (due is { } d && _again.TryGetValue(f.FullName, out var again) && again > d) due = again;
                    list.Add(new Found(f.FullName, f.Length, Ms(arrived), rule, to, why, due));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Quiet(ex); }          // it went away meanwhile
            (_there, _looked) = (here, now);
            foreach (var gone in _seen.Keys.Concat(_again.Keys).Where(p => !here.Contains(p)).ToList()) { _seen.Remove(gone); _again.Remove(gone); }
            return list.OrderByDescending(f => f.Arrived).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// A date in the future says nothing: such a file counts as an old one, unless Grim saw it come.
    private static DateTime Latest(DateTime now, params DateTime[] dates) => dates.Where(d => d <= now.AddMinutes(1)).DefaultIfEmpty(DateTime.UnixEpoch).Max();

    /// A folder in Downloads is made when it's needed. One the user chose elsewhere has to be there: its drive may be out.
    private static bool Reachable(string given, string path) => !Path.IsPathRooted(given) || Directory.Exists(path);

    // MARK: Moving

    /// Moves what is due. Every half minute; public for the tests.
    public void Tick()
    {
        if (!On || _paused() || Interlocked.Exchange(ref _busy, 1) != 0) return;
        try
        {
            var now = _now();
            var due = Look().Where(f => f.Due <= now).ToList();
            foreach (var open in due.Where(f => InUse(f.Path)).ToList())
            {
                lock (_lock) _again[open.Path] = now.AddMinutes(2);
                due.Remove(open);
            }
            if (due.Count > 0) Send(due);
        }
        catch (Exception ex) { Log.Error("sort", "Downloads couldn't be sorted", ex); }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    /// Moves these files now, because the user said so. Also ones that were sorted before. Returns why it couldn't, or null.
    public string? Move(IEnumerable<string> names)
    {
        var chosen = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var go = Look().Where(f => chosen.Contains(f.Name) && f.To is not null && f.Why is "" or "back").ToList();
        return go.Count == 0 ? "These files aren’t there any more." : Send(go);
    }

    private string? Send(List<Found> files)
    {
        lock (_lock)
        {
            files.RemoveAll(f => _sent.ContainsKey(f.Path));
            if (files.Count == 0) return null;
            // Noted before anything moves: should Grim be cut off here, a file stays where it is rather than being sorted twice.
            foreach (var f in files) _sent[f.Path] = Key(new FileInfo(f.Path));
            _config.Sorted = _config.Sorted.Concat(_sent.Values).Distinct().TakeLast(MostKept).ToList();
            Save();
        }
        var answer = _move(new FileRequest("sort", files.Select(f => f.Path).ToList(), _downloads(), files.Select(f => f.To!).ToList()));
        if (answer.Problem is null) return null;
        Log.Warn("sort", $"Downloads couldn't be sorted: {answer.Problem}");
        foreach (var f in files) Failed(f.Path);
        lock (_lock) Save();
        return answer.Problem;
    }

    private void Failed(string path)
    {
        lock (_lock)
        {
            if (_sent.Remove(path, out var key)) _config.Sorted.Remove(key);
            _again[path] = _now().AddMinutes(10);
        }
    }

    /// A sorting job of FileOps ended.
    public void Finished(FileJob job, List<FileStep> steps)
    {
        if (job.Do != "sort") return;
        if (job.Undoes is not null) { Changed?.Invoke(); return; }
        // Stopped by the user: what wasn't moved yet stays in Downloads for good.
        foreach (var s in steps)
            if (s.State == StepState.Failed) Failed(s.From);
            else lock (_lock) _sent.Remove(s.From);
        lock (_lock) Save();
        var done = steps.Where(s => s.State == StepState.Done).Select(s => (s.From, s.To)).ToList();
        if (done.Count > 0) Moved?.Invoke(done);
        Changed?.Invoke();
    }

    private static bool InUse(string path)
    {
        try { using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 1); return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }
}
