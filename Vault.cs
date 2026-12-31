using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Drop;

/// A file in the vault, unlocked enough to know its name.
public sealed record VaultEntry(string Id, string Path, VaultMeta About);

/// What the vault is doing. Done and Total are bytes.
public sealed record VaultWork(string What, string Name, long Done, long Total);

/// How something ended: how many files it was about, what didn't work, and what to say about the originals.
public sealed record VaultResult(string What, int Done, List<string> Problems, bool Stopped = false, int Binned = 0, int Kept = 0);

/// The vault: a folder of locked files that opens with a PIN, Windows Hello or the recovery code. How a file is locked is in VaultFile.cs, the keys in VaultKeys.cs.
/// No file may get lost, so everything goes in this order:
///   • in: a locked copy is written, read back and compared; only then does the original go
///   • out: the same the other way round
///   • a change to a file from the vault makes a new locked file, and the older one goes to the vault's own Deleted
///   • whatever is cut off in between leaves a file too many, never one too few, and is tidied up the next time
public sealed class Vault : IDisposable
{
    public sealed class Options
    {
        public string? Folder { get; set; }
        public int AutoLock { get; set; } = 5;                 // minutes without use; 0 = never
        public bool WithWindows { get; set; } = true;
        public bool OnHide { get; set; } = true;
        public bool OnLeave { get; set; }
        public string Originals { get; set; } = "bin";          // bin, delete or keep
        public int KeepDays { get; set; } = 30;                // in the vault's Deleted; 0 = for ever
        public bool HelloFirst { get; set; } = true;
        public bool HideFromScreen { get; set; } = true;
        public bool SmallPictures { get; set; } = true;
        public string? SecondCopy { get; set; }
        public long? Copied { get; set; }                      // ms since 1970
        public long? Checked { get; set; }
    }

    /// None: not made yet. Away: its folder isn't there (a drive that isn't plugged in).
    public enum Phase { None, Away, Locked, Open }

    /// Thrown by the tests to stop in the middle, like a power cut.
    public sealed class CrashedException : Exception;
    public Action<string>? At { get; set; }

    public const string FolderName = "Grim Vault", CopyName = "Grim Vault copy";
    private const string GoneFile = "gone.txt", ReadMe = "READ ME.txt", Unfinished = ".part", Manifest = "grim-open.json";

    private readonly string _optionsFile, _hereFile, _outside;
    private readonly IRecycleBin _bin;
    private readonly Func<byte[], byte[]> _seal, _unseal;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _turn = new(1);
    private readonly Lock _gate = new(), _saving = new();
    private readonly Dictionary<string, VaultEntry> _entries = [];
    private readonly Timer? _timer;
    private CancellationTokenSource _stop = new();
    private Options _options;
    private VaultKeys.Here _here;
    private byte[]? _key;
    private string? _code;                                     // a new recovery code, until the user showed that they have it
    private DateTimeOffset _used, _ticked;
    private long _done, _total, _told;
    private volatile bool _locking, _leaving, _closed;
    private int _ticking;

    /// `outside`: where a file from the vault is while it's open in another program. `seal`: locks to this Windows account.
    public Vault(string optionsFile, string hereFile, string outside, IRecycleBin bin, Func<byte[], byte[]> seal, Func<byte[], byte[]> unseal, Func<DateTimeOffset>? now = null)
    {
        (_optionsFile, _hereFile, _outside, _bin, _seal, _unseal) = (optionsFile, hereFile, outside, bin, seal, unseal);
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _used = _ticked = _now();
        try { _options = JsonSerializer.Deserialize<Options>(File.ReadAllText(optionsFile)) ?? new(); } catch { _options = new(); }
        try { _here = File.Exists(hereFile) ? JsonSerializer.Deserialize<VaultKeys.Here>(unseal(File.ReadAllBytes(hereFile))) ?? new() : new(); }
        catch (Exception ex) { Log.Quiet(ex); _here = new(); }                    // another Windows account: the recovery code opens it
        if (now is null) _timer = new Timer(_ => _ = TickAsync(), null, 5000, 5000);
    }

    /// Something else to show. ListChanged: the files themselves. Both on any thread.
    public event Action? Changed, ListChanged;
    public event Action<VaultResult>? Finished;
    /// Why a file must stay where it is, or null (Files' own rules).
    public Func<string, string?>? Guarded { get; set; }
    public Func<bool>? ScreenLocked { get; set; }
    /// Fewer in the tests, which would take minutes otherwise.
    public int PinRounds { get; init; } = VaultKeys.PinRounds;

    public Options Settings => _options;
    public VaultWork? Work { get; private set; }
    public List<string> Damaged { get; private set; } = [];
    public bool Locking => _locking;
    /// Files go in or out right now. The second copy can wait: it goes on the next time.
    private bool Working => Work is { What: not "second" };
    public string? NewCode => _code;
    /// Opened with the recovery code: a new PIN is due.
    public bool WantsPin { get; private set; }
    public bool CodeSaved => _here.CodeSaved;
    public bool HasHello => _here.Hello is not null && Mine;
    public bool HasPin => _here.Pin is not null && Mine;
    public byte[]? Challenge => _here.Challenge;
    public string? HelloName => _here.Door is { } d ? $"Grim vault {d.Id}" : null;
    public DateTimeOffset? Wait => _here.WaitUntil > _now().ToUnixTimeMilliseconds() ? DateTimeOffset.FromUnixTimeMilliseconds(_here.WaitUntil) : null;
    /// Files that are open in other programs, or were changed there and wait for the vault to open.
    public int Outside { get { try { return Directory.Exists(_outside) ? Directory.GetDirectories(_outside).Length : 0; } catch { return 0; } } }

    private VaultKeys.Door? Door => _options.Folder is { } f ? VaultKeys.ReadDoor(f) ?? (Directory.Exists(f) ? _here.Door : null) : null;
    private bool Mine => _here.Door is { } mine && Door?.Id == mine.Id;

    public Phase Now => _options.Folder is null ? Phase.None : _key is not null ? Phase.Open : Door is null ? Phase.Away : Phase.Locked;

    public List<VaultEntry> Entries { get { lock (_gate) return [.. _entries.Values]; } }
    public VaultEntry? Entry(string id) { lock (_gate) return _entries.GetValueOrDefault(id); }

    /// What is in a file, to show it in Grim without putting it on the drive.
    public VaultFile.VaultStream? Stream(string id)
    {
        if (_locking || _key is not { } key || Entry(id) is not { } e) return null;
        Touch();
        return new VaultFile.VaultStream(e.Path, key);
    }

    public void Touch() => _used = _now();

    private void Save() { lock (_saving) VaultKeys.WriteSafely(_optionsFile, JsonSerializer.SerializeToUtf8Bytes(_options)); }
    private void Save(VaultKeys.Here here) { lock (_saving) { VaultKeys.WriteSafely(_hereFile, _seal(JsonSerializer.SerializeToUtf8Bytes(here))); _here = here; } }
    private void Tell() => Changed?.Invoke();

    public void Set(Action<Options> change) { lock (_saving) { change(_options); Save(); } Tell(); }

    // MARK: Making, opening and locking

    /// The folder a vault goes to when this one is chosen: itself when it's empty, otherwise a new one inside.
    private static string PlaceIn(string chosen)
    {
        if (!Directory.Exists(chosen) || !Directory.EnumerateFileSystemEntries(chosen).Any()) return chosen;
        for (var i = 1; ; i++)
            if (Path.Combine(chosen, i == 1 ? FolderName : $"{FolderName} ({i})") is var next && (!Directory.Exists(next) || !Directory.EnumerateFileSystemEntries(next).Any())) return next;
    }

    /// Makes a vault and opens it. Gives back why not, or null; the recovery code is then in NewCode.
    public Task<string?> CreateAsync(string chosen, string pin) => InTurn<string?>(() =>
    {
        if (_options.Folder is not null) return "There is a vault already.";
        if (VaultKeys.PinProblem(pin) is { } wrong) return wrong;
        if (VaultKeys.ReadDoor(chosen) is not null) return "This folder is a vault already. Choose “I already have a vault”.";
        var folder = PlaceIn(chosen);
        Directory.CreateDirectory(folder);
        var key = RandomNumberGenerator.GetBytes(32);
        var code = VaultKeys.NewCode();
        var id = Guid.NewGuid().ToString("N");
        var door = new VaultKeys.Door(VaultKeys.Door.FormatName, 1, id, _now().ToUnixTimeMilliseconds(), VaultKeys.WrapCode(key, code, id));
        VaultKeys.WriteDoor(folder, door);
        WriteReadMe(folder);
        Save(VaultKeys.WithPin(new() { Door = door }, key, pin, id, PinRounds));
        _options.Folder = folder;
        Save();
        (_key, _code) = (key, code);
        Load();
        return null;
    });

    private static void WriteReadMe(string folder) => File.WriteAllText(Path.Combine(folder, ReadMe), """
        This folder is a vault made by Grim. The .grimlock files are your files, locked.

        Don't delete, rename or change anything in here: what is deleted here is gone.
        You can copy the whole folder, for example to a USB drive, to have it twice.

        To open it on another PC: copy the folder there, open Grim > Vault > "I already have a vault", choose the folder, and type your recovery code.
        Without the PIN and without the recovery code nobody can open it, also not Grim.
        """.ReplaceLineEndings("\r\n"));

    /// A vault from another PC, or from before Windows was installed again. It's opened with its recovery code afterwards.
    public string? UseExisting(string folder)
    {
        if (Now is not (Phase.None or Phase.Away)) return "There is a vault already.";
        var found = new[] { folder, Path.Combine(folder, FolderName), Path.Combine(folder, CopyName) }.FirstOrDefault(f => VaultKeys.ReadDoor(f) is not null);
        if (found is null) return "There is no vault in this folder. Choose the folder that has “grim-vault.json” in it.";
        if (_options.SecondCopy is { } s && Path.Combine(s, CopyName).Equals(found, StringComparison.OrdinalIgnoreCase)) _options.SecondCopy = null;       // the copy is the vault now
        _options.Folder = found;
        Save();
        Tell();
        return null;
    }

    /// Opens it. Gives back why not, or null.
    public Task<string?> OpenAsync(string pin) => InTurn<string?>(() =>
    {
        if (_key is not null) return null;
        if (Door is not { } door) return "The vault's folder isn't there.";
        if (!HasPin) return "This PC doesn't know your PIN. Use the recovery code.";
        if (Wait is { } until) return $"Too many wrong tries. Wait until {until.LocalDateTime:t}.";
        if (VaultKeys.OpenPin(_here, pin, door.Id) is { } key) { Opened(key, door); return null; }
        var wrong = _here.Wrong + 1;
        var wait = VaultKeys.WaitAfter(wrong);
        Save(_here with { Wrong = wrong, WaitUntil = wait > TimeSpan.Zero ? (_now() + wait).ToUnixTimeMilliseconds() : 0 });
        return wait > TimeSpan.Zero ? $"That isn't your PIN. Wait until {(_now() + wait).LocalDateTime:t} to try again." : "That isn't your PIN.";
    });

    public Task<string?> OpenWithCodeAsync(string code) => InTurn<string?>(() =>
    {
        if (_key is not null) return null;
        if (Door is not { } door) return "The vault's folder isn't there.";
        if (VaultKeys.ReadCode(code) is null) return "This isn't a recovery code. Check it for a typing mistake.";
        if (VaultKeys.OpenCode(door, code) is not { } key) return "This is the code of another vault, or an older one of this vault.";
        if (!Mine) Save(new VaultKeys.Here { Door = door, CodeSaved = true });
        else if (!_here.CodeSaved) Save(_here with { CodeSaved = true });
        WantsPin = true;
        Opened(key, door);
        return null;
    });

    /// `secret`: what Windows Hello gave.
    public Task<string?> OpenWithHelloAsync(byte[] secret) => InTurn<string?>(() =>
    {
        if (_key is not null) return null;
        if (Door is not { } door || _here.Hello is not { } hello) return "Windows Hello isn't set up for the vault.";
        if (VaultKeys.Unwrap(hello, secret, door.Id) is { } key) { Opened(key, door); return null; }
        Save(_here with { Hello = null, Challenge = null });
        return "Windows Hello was set up again on this PC, so it can't open the vault any more. Use your PIN, then turn it on again under Options.";
    });

    private void Opened(byte[] key, VaultKeys.Door door)
    {
        if (_here.Wrong > 0) Save(_here with { Wrong = 0, WaitUntil = 0 });
        if (VaultKeys.ReadDoor(_options.Folder!) is null) VaultKeys.WriteDoor(_options.Folder!, door);      // it got lost; this PC had a spare
        _key = key;
        try { Load(); } catch { _key = null; throw; }
        _ = Task.Run(TidyAsync);
    }

    private void Load()
    {
        Touch();
        var damaged = new List<string>();
        var found = new Dictionary<string, VaultEntry>();
        Parallel.ForEach(Directory.EnumerateFiles(_options.Folder!, "*" + VaultFile.Extension), path =>
        {
            try
            {
                var (id, about) = VaultFile.Look(path, _key!);
                lock (found)
                    if (!(found.GetValueOrDefault(id)?.About.Seq >= about.Seq)) found[id] = new(id, path, about);
            }
            catch (Exception ex) { Log.Quiet(ex); lock (damaged) damaged.Add(path); }
        });
        lock (_gate) { _entries.Clear(); foreach (var (id, e) in found) _entries[id] = e; }
        Damaged = damaged;
        ListChanged?.Invoke();
    }

    /// After opening: what was cut off, what was changed outside, what has been in Deleted long enough, and the second copy.
    private async Task TidyAsync()
    {
        await RunAsync("tidy", 0, _ =>
        {
            foreach (var part in Directory.GetFiles(_options.Folder!, "*" + Unfinished)) Recover(part);
            Sweep(all: true);
            if (_options.KeepDays > 0)
                foreach (var e in Entries.Where(e => e.About.Deleted < _now().AddDays(-_options.KeepDays).ToUnixTimeMilliseconds())) Remove(e);
            return 0;
        }, quiet: true);
        await CopyAsync();
    }

    /// Adding was cut off. If the locked copy is complete and the original isn't there any more, it's the only one: it becomes part of the vault.
    /// Otherwise the original was never touched, and this is only half a copy of it.
    private void Recover(string part)
    {
        try
        {
            var (id, about) = VaultFile.Look(part, _key!);
            VaultFile.Verify(part, _key!, null, _stop.Token);
            if (about.From is { } from && File.Exists(Path.Combine(from, about.Name))) { File.Delete(part); return; }
            var path = Path.ChangeExtension(part, null);
            if (File.Exists(path)) return;
            File.Move(part, path);
            lock (_gate) _entries[id] = new(id, path, about);
            ListChanged?.Invoke();
        }
        catch (InvalidDataException) { File.Delete(part); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Quiet(ex); }
    }

    /// Locks it. Files that are open in other programs come back first when they were changed.
    public async Task LockAsync()
    {
        if (_key is null || _locking) return;
        _locking = true;                                         // the page hides everything at once
        Tell();
        _stop.Cancel();
        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            Fresh();
            if (_key is null) return;
            try { await Task.Run(() => Sweep(all: true)).ConfigureAwait(false); } catch (Exception ex) when (ex is not CrashedException) { Log.Quiet(ex); }
            CryptographicOperations.ZeroMemory(_key);
            _key = null;
            lock (_gate) _entries.Clear();
            (_code, WantsPin, Damaged, Work) = (null, false, [], null);
        }
        finally { _locking = false; _turn.Release(); Tell(); ListChanged?.Invoke(); }
    }

    /// The window was closed to the tray, or another page was opened. While files go in or out, it locks right after.
    public void Left(bool hidden)
    {
        if (_key is null || !(hidden ? _options.OnHide : _options.OnLeave)) return;
        if (!Working) _ = LockAsync(); else _leaving = true;
    }
    public void Back() => _leaving = false;

    /// Every few seconds: is it time to lock, and did something change outside?
    public async Task TickAsync()
    {
        if (_closed || Interlocked.Exchange(ref _ticking, 1) != 0) return;
        try
        {
            var now = _now();
            var slept = now - _ticked > TimeSpan.FromMinutes(1);
            _ticked = now;
            if (_key is null) { if (Outside > 0 && await _turn.WaitAsync(0).ConfigureAwait(false)) try { Fresh(); Sweep(all: true); } finally { _turn.Release(); } return; }
            if (Working) { Touch(); return; }
            var away = _options.WithWindows && (slept || ScreenLocked?.Invoke() == true);
            var idle = _options.AutoLock > 0 && now - _used > TimeSpan.FromMinutes(_options.AutoLock);
            if (away || _leaving || !Directory.Exists(_options.Folder) || (idle && !InUse())) { _leaving = false; await LockAsync().ConfigureAwait(false); return; }
            if (Outside > 0 && await _turn.WaitAsync(0).ConfigureAwait(false)) try { Fresh(); Sweep(all: false); } finally { _turn.Release(); }
        }
        catch (Exception ex) when (ex is not CrashedException) { Log.Quiet(ex); }
        finally { Interlocked.Exchange(ref _ticking, 0); }
    }

    // MARK: PIN, recovery code, Windows Hello

    private bool Knows(string pin) => Door is { } door && Wait is null && VaultKeys.OpenPin(_here, pin, door.Id) is not null;

    public Task<string?> SetPinAsync(string? current, string pin) => InTurn<string?>(() =>
    {
        if (_key is not { } key) return "Open the vault first.";
        if (!WantsPin && !Knows(current ?? "")) return "That isn't your current PIN.";
        if (VaultKeys.PinProblem(pin) is { } wrong) return wrong;
        Save(VaultKeys.WithPin(_here, key, pin, _here.Door!.Id, PinRounds));
        WantsPin = false;
        return null;
    });

    /// A new recovery code. The old one stops working.
    public Task<string?> RenewCodeAsync(string pin) => InTurn<string?>(() =>
    {
        if (_key is not { } key || Door is not { } door) return "Open the vault first.";
        if (!Knows(pin)) return "That isn't your PIN.";
        var code = VaultKeys.NewCode();
        door = door with { Recovery = VaultKeys.WrapCode(key, code, door.Id) };
        VaultKeys.WriteDoor(_options.Folder!, door);
        Save(_here with { Door = door, CodeSaved = false });
        _code = code;
        _ = Task.Run(() => CopyAsync());
        return null;
    });

    /// `last`: the last five letters of the code, typed by the user.
    public string? ConfirmCode(string last)
    {
        if (_code is null) return null;
        if (!last.Trim().Replace("-", "").Equals(_code[^5..], StringComparison.OrdinalIgnoreCase)) return "These aren't the last five. Check what you wrote down.";
        Save(_here with { CodeSaved = true });
        _code = null;
        Tell();
        return null;
    }

    public void AddHello(byte[] secret, byte[] challenge)
    {
        if (_key is not { } key || _here.Door is not { } door) return;
        Save(_here with { Hello = VaultKeys.Wrap(key, secret, [], door.Id), Challenge = challenge });
        Tell();
    }

    public void RemoveHello() { Save(_here with { Hello = null, Challenge = null }); Tell(); }

    /// This PC forgets the vault. Its folder stays as it is, and opens again with the recovery code.
    public async Task<string?> ForgetAsync(string pin)
    {
        if (!CodeSaved) return "First save your recovery code. Without it the vault could never be opened again.";
        if (!await Task.Run(() => Knows(pin))) return "That isn't your PIN.";
        await LockAsync();
        if (Outside > 0) return "A file from the vault is still open in another program. Close it first.";
        File.Delete(_hereFile);
        _here = new();
        Set(o => { o.Folder = null; o.SecondCopy = null; o.Copied = o.Checked = null; });
        return null;
    }

    // MARK: One thing at a time

    private async Task<T> InTurn<T>(Func<T> run)
    {
        await _turn.WaitAsync().ConfigureAwait(false);
        try { Fresh(); return await Task.Run(run).ConfigureAwait(false); }
        finally { _turn.Release(); Tell(); }
    }

    /// Runs something long: with progress, and it can be stopped. `run` gives back how many files it did, and collects what went wrong.
    private async Task<VaultResult> RunAsync(string what, long total, Func<List<string>, int> run, bool quiet = false, bool tell = true, Func<int>? binned = null, Func<int>? kept = null)
    {
        var problems = new List<string>();
        var (done, stopped) = (0, false);
        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_key is null || _locking) return new(what, 0, ["The vault is locked."]);
            Fresh();
            (_done, _total) = (0, total);
            if (!quiet) { Work = new(what, "", 0, total); Tell(); }
            try { done = await Task.Run(() => run(problems)).ConfigureAwait(false); }
            catch (OperationCanceledException) { stopped = true; }
            catch (Exception ex) when (ex is not CrashedException) { Log.Quiet(ex); problems.Add(Why(ex)); }
        }
        finally { Work = null; Touch(); _turn.Release(); }
        Tell();
        if (tell) ListChanged?.Invoke();
        var result = new VaultResult(what, done, problems, stopped, binned?.Invoke() ?? 0, kept?.Invoke() ?? 0);
        if (!quiet && tell) Finished?.Invoke(result);
        return result;
    }

    public void Stop() => _stop.Cancel();
    /// Something that was stopped doesn't stop what comes next. Only for whoever has the turn.
    private void Fresh() { if (_stop.IsCancellationRequested) _stop = new(); }

    private void Step(string name) { if (Work is { } w) { Work = w with { Name = name }; Tell(); } }
    private void Progress(long bytes)
    {
        _done += bytes;
        if (Work is not { } w || Environment.TickCount64 - _told < 120) return;
        _told = Environment.TickCount64;
        Work = w with { Done = Math.Min(_done, _total), Total = _total };
        Tell();
    }

    private static string Why(Exception ex) => ex switch
    {
        InvalidDataException => "It is damaged.",
        UnauthorizedAccessException => "Windows doesn't allow it.",
        IOException when (ex.HResult & 0xFFFF) is 32 or 33 => "It is open in another program.",
        IOException when (ex.HResult & 0xFFFF) is 39 or 112 => "The drive is full.",
        FileNotFoundException or DirectoryNotFoundException => "It isn't there any more.",
        IOException => ex.Message,
        _ => "Something went wrong.",
    };

    // MARK: Putting files in

    private sealed record Coming(string Path, string Folder, long Size);

    private static bool Inside(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string Join(string a, string b) => a == "" ? b : b == "" ? a : $"{a}/{b}";

    private void Collect(string path, string into, List<Coming> files, List<string> folders, List<string> problems)
    {
        var name = Path.GetFileName(path);
        if (File.Exists(path))
        {
            if (new FileInfo(path).LinkTarget is not null) problems.Add($"{name}: It is only a link to another file.");
            else files.Add(new(path, into, new FileInfo(path).Length));
        }
        else if (Directory.Exists(path))
        {
            if (FileKinds.IsLink(path)) { problems.Add($"{name}: It is only a link to another folder."); return; }
            folders.Add(path);
            foreach (var inside in Directory.EnumerateFileSystemEntries(path, "*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).Order(StringComparer.OrdinalIgnoreCase))
                Collect(inside, Join(into, name), files, folders, problems);
        }
        else problems.Add($"{name}: It isn't there any more.");
    }

    public Task<VaultResult> AddAsync(IReadOnlyList<string> paths, string into = "")
    {
        var how = _options.Originals;
        int binned = 0, kept = 0;
        return RunAsync("add", 0, problems =>
        {
            var files = new List<Coming>();
            var folders = new List<string>();
            foreach (var path in paths.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(path);
                if (Inside(path, _options.Folder!) || Inside(_options.Folder!, path) || Inside(path, _outside)) { problems.Add($"{name}: It belongs to the vault itself."); continue; }
                if (how != "keep" && Guarded?.Invoke(path) is { } needed) { problems.Add($"{name}: {needed}"); continue; }
                try { Collect(path, into, files, folders, problems); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"{name}: {Why(ex)}"); }
            }
            _total = files.Sum(f => f.Size) * 2;                 // written, then read back
            var done = 0;
            foreach (var f in files)
            {
                _stop.Token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(f.Path);
                Step(name);
                try
                {
                    if (AddOne(f.Path, f.Folder) is not { } stamp) continue;
                    done++;
                    ListChanged?.Invoke();
                    if (how == "keep") { kept++; continue; }
                    At?.Invoke("let go");                        // from here on, another program can change the original again
                    if (LeaveOriginal(f.Path, stamp, how) is { } stays) { kept++; problems.Add($"{name} is in the vault, but the original is still where it was. {stays}"); }
                    else if (how == "bin") binned++;
                    At?.Invoke("original gone");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Log.Quiet(ex); problems.Add($"{name}: {Why(ex)}"); }
            }
            if (how != "keep")
                foreach (var folder in Enumerable.Reverse(folders))
                    try { if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); } catch (Exception ex) { Log.Quiet(ex); }
            _ = Task.Run(() => CopyAsync());
            return done;
        }, binned: () => binned, kept: () => kept);
    }

    /// Size and time, to see that the original is still what was locked.
    private readonly record struct Stamp(long Size, DateTime Modified);
    private static Stamp StampOf(string path) { var f = new FileInfo(path); return new(f.Length, f.LastWriteTimeUtc); }

    /// Why the original stays, or null when it's gone.
    private string? LeaveOriginal(string path, Stamp was, string how)
    {
        try
        {
            if (StampOf(path) != was) return "It was changed in the meantime.";
            if (how == "bin")
            {
                if (_bin.WhyNot(path, was.Size) is { } not) return not;
                _bin.Put(path);
                return null;
            }
            if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
            File.Delete(path);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Quiet(ex); return Why(ex); }
    }

    /// Locks a file into the vault. When this returns, it is there, complete, and was read back.
    private Stamp? AddOne(string path, string folder, VaultMeta? like = null)
    {
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        var stamp = StampOf(path);
        Room(_options.Folder!, VaultFile.LengthFor(source.Length));
        var name = like?.Name ?? Path.GetFileName(path);
        string? zone = null;
        if (OperatingSystem.IsWindows()) try { if (new FileInfo(path + ":Zone.Identifier") is { Exists: true, Length: < 2000 }) zone = File.ReadAllText(path + ":Zone.Identifier"); } catch (Exception ex) { Log.Quiet(ex); }
        var about = new VaultMeta
        {
            Name = like is null ? FreeName(folder, name) : name, Folder = folder, From = like is null ? Path.GetDirectoryName(path) : like.From, Zone = like?.Zone ?? zone,
            Modified = stamp.Modified.Ticks, Created = like?.Created ?? File.GetCreationTimeUtc(path).Ticks, Added = _now().ToUnixTimeMilliseconds(),
        };
        var salt = RandomNumberGenerator.GetBytes(32);
        var id = VaultFile.IdOf(salt);
        var place = Path.Combine(_options.Folder!, id + VaultFile.Extension);
        try
        {
            about = VaultFile.Write(place + Unfinished, _key!, salt, source, about, Progress, _stop.Token);
            At?.Invoke("written");
            VaultFile.Verify(place + Unfinished, _key!, Progress, _stop.Token);
            if (about.Size != stamp.Size || StampOf(path) != stamp) throw new IOException("It was changed in the meantime.");
            At?.Invoke("compared");
            File.Move(place + Unfinished, place);
        }
        catch (Exception ex) when (ex is not CrashedException)
        {
            try { File.Delete(place + Unfinished); } catch (Exception e) { Log.Quiet(e); }
            throw;
        }
        lock (_gate) _entries[id] = new(id, place, about);
        At?.Invoke("in the vault");
        LastAdded = id;
        return stamp;
    }

    private string LastAdded { get; set; } = "";

    private static void Room(string folder, long bytes)
    {
        try { if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace > bytes + (64 << 20)) return; }
        catch (Exception ex) { Log.Quiet(ex); return; }           // a network folder doesn't say
        throw new IOException("There isn't enough room on the drive.");
    }

    private string FreeName(string folder, string name)
    {
        var taken = Entries.Where(e => e.About.Deleted is null && e.About.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)).Select(e => e.About.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Numbered(name, n => taken.Contains(n));
    }

    private static string Numbered(string name, Func<string, bool> taken)
    {
        if (!taken(name)) return name;
        var ext = Path.GetExtension(name);
        for (var i = 2; ; i++) if ($"{name[..^ext.Length]} ({i}){ext}" is var next && !taken(next)) return next;
    }

    // MARK: Taking files out

    /// `to`: a folder, or null for where each file was before. `from`: the vault folder that was open; what is deeper keeps its folders. `copy`: they stay in the vault too.
    public Task<VaultResult> TakeOutAsync(IReadOnlyList<string> ids, string? to, string from, bool copy)
    {
        var chosen = ids.Select(Entry).OfType<VaultEntry>().ToList();
        return RunAsync(copy ? "copy" : "out", chosen.Sum(e => e.About.Size) * 2, problems =>
        {
            var done = 0;
            foreach (var e in chosen)
            {
                _stop.Token.ThrowIfCancellationRequested();
                Step(e.About.Name);
                try
                {
                    var deeper = e.About.Folder.Length > from.Length && (from == "" || e.About.Folder.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase)) ? e.About.Folder[(from == "" ? 0 : from.Length + 1)..] : "";
                    var folder = to is null ? e.About.From ?? throw new IOException("Grim doesn't know where it was. Choose a folder instead.") : Path.Combine([to, .. deeper.Split('/', StringSplitOptions.RemoveEmptyEntries)]);
                    if (Inside(Path.GetFullPath(folder), _options.Folder!)) throw new IOException("This is the vault's own folder. Choose another one.");
                    Out(e, folder);
                    if (!copy) Remove(e);
                    done++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Log.Quiet(ex); problems.Add($"{e.About.Name}: {Why(ex)}"); }
            }
            if (!copy) _ = Task.Run(() => CopyAsync());
            return done;
        });
    }

    /// Unlocks a file into a folder and reads it back. Never over another file.
    private string Out(VaultEntry e, string folder)
    {
        Directory.CreateDirectory(folder);
        Room(folder, e.About.Size);
        var half = Path.Combine(folder, $".grim-{Guid.NewGuid():N}{Unfinished}");
        try
        {
            using (var file = new FileStream(half, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                VaultFile.Read(e.Path, _key!, file, Progress, _stop.Token);
                file.Flush(flushToDisk: true);
            }
            At?.Invoke("taken out");
            using (var back = new FileStream(half, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                if (Hash(back) != e.About.Hash) throw new IOException("The drive didn't save it correctly.");
            if (e.About.Zone is { } zone && OperatingSystem.IsWindows()) try { File.WriteAllText(half + ":Zone.Identifier", zone); } catch (Exception ex) { Log.Quiet(ex); }
            File.SetCreationTimeUtc(half, new DateTime(e.About.Created, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(half, new DateTime(e.About.Modified, DateTimeKind.Utc));
            for (var tries = 0; ; tries++)
            {
                var path = Path.Combine(folder, Numbered(e.About.Name, n => File.Exists(Path.Combine(folder, n)) || Directory.Exists(Path.Combine(folder, n))));
                try { File.Move(half, path); At?.Invoke("out"); return path; }
                catch (IOException) when (tries < 3 && File.Exists(path)) { }          // the name was taken this moment
            }
        }
        catch (Exception ex) when (ex is not CrashedException) { try { File.Delete(half); } catch (Exception again) { Log.Quiet(again); } throw; }
    }

    private string Hash(Stream file)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        for (int got; (got = file.Read(buffer)) > 0;) { _stop.Token.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, got); Progress(got); }
        return Convert.ToBase64String(hash.GetHashAndReset());
    }

    /// Deletes a locked file for good. It's written down first, so that the second copy follows.
    private void Remove(VaultEntry e)
    {
        File.AppendAllText(Path.Combine(_options.Folder!, GoneFile), e.Id + "\n");
        File.Delete(e.Path);
        lock (_gate) _entries.Remove(e.Id);
    }

    // MARK: Changing what is in it

    private Task<string?> Edit(IReadOnlyList<string> ids, Func<VaultMeta, VaultMeta> change) => InTurn<string?>(() =>
    {
        if (_key is not { } key) return "The vault is locked.";
        Touch();
        string? problem = null;
        foreach (var e in ids.Select(Entry).OfType<VaultEntry>())
            try { var about = VaultFile.Change(e.Path, key, change); lock (_gate) _entries[e.Id] = e with { About = about }; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Log.Quiet(ex); problem = $"{e.About.Name}: {Why(ex)}"; }
        ListChanged?.Invoke();
        _ = Task.Run(() => CopyAsync());
        return problem;
    });

    public Task<string?> RenameAsync(string id, string name) =>
        FileOps.NameProblem(name) is { } wrong ? Task.FromResult<string?>(wrong)
        : Entry(id) is not { } e ? Task.FromResult<string?>("It isn't there any more.")
        : e.About.Name == name ? Task.FromResult<string?>(null)
        : Edit([id], a => a with { Name = a.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ? name : FreeName(a.Folder, name) });

    /// "Papers / 2026" → "Papers/2026", or null with the reason.
    public static (string? Folder, string? Problem) ReadFolder(string typed)
    {
        var parts = typed.Split('/', '\\').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        return parts.Select(FileOps.NameProblem).FirstOrDefault(p => p is not null) is { } wrong ? (null, wrong) : string.Join('/', parts) is { Length: > 400 } ? (null, "This name is too long.") : (string.Join('/', parts), null);
    }

    /// `from`: the folder that was open. What is deeper keeps its folders.
    public Task<string?> MoveAsync(IReadOnlyList<string> ids, string from, string to)
    {
        var (folder, problem) = ReadFolder(to);
        if (folder is null) return Task.FromResult(problem);
        return Edit(ids, a =>
        {
            var next = Join(folder, a.Folder.Length > from.Length ? a.Folder[(from == "" ? 0 : from.Length + 1)..] : "");
            return next == a.Folder ? a : a with { Folder = next, Name = FreeName(next, a.Name) };
        });
    }

    public Task<string?> DeleteAsync(IReadOnlyList<string> ids) { var now = _now().ToUnixTimeMilliseconds(); return Edit(ids, a => a with { Deleted = now, Older = false }); }
    public Task<string?> RestoreAsync(IReadOnlyList<string> ids) => Edit(ids, a => a with { Deleted = null, Older = false, Name = FreeName(a.Folder, a.Name) });

    /// Only what is in Deleted already.
    public Task<VaultResult> DeleteForGoodAsync(IReadOnlyList<string> ids) => RunAsync("erase", 0, problems =>
    {
        var chosen = ids.Select(Entry).OfType<VaultEntry>().Where(e => e.About.Deleted is not null).ToList();
        foreach (var e in chosen) Remove(e);
        _ = Task.Run(() => CopyAsync());
        return chosen.Count;
    });

    // MARK: Open in another program

    /// `Saved`: a changed version of it went into the vault already.
    private sealed record OpenCopy(string Vault, string Id, string Name, string Folder, bool Ready, long Size, long Modified, bool Saved);

    /// Puts a readable copy in Grim's own folder and gives back its path. The copy goes when the vault locks; what was changed in it comes back first.
    public async Task<(string? Path, string? Problem)> OpenOutsideAsync(string id)
    {
        if (Entry(id) is not { } e) return (null, "It isn't there any more.");
        string? path = null;
        var result = await RunAsync("open", e.About.Size * 2, _ =>
        {
            foreach (var (dir, open) in Copies())
                if (open.Id == id && open.Ready && File.Exists(Path.Combine(dir, open.Name))) { path = Path.Combine(dir, open.Name); return 1; }
            var place = Path.Combine(_outside, Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(place);
            var copy = new OpenCopy(_here.Door!.Id, id, e.About.Name, e.About.Folder, false, 0, 0, false);
            Write(place, copy);
            Step(e.About.Name);
            var made = Out(e, place);
            var stamp = StampOf(made);
            Write(place, copy with { Ready = true, Name = Path.GetFileName(made), Size = stamp.Size, Modified = stamp.Modified.Ticks });
            path = made;
            return 1;
        });
        return (path, result.Problems.FirstOrDefault());
    }

    private static void Write(string dir, OpenCopy copy) => VaultKeys.WriteSafely(Path.Combine(dir, Manifest), JsonSerializer.SerializeToUtf8Bytes(copy));

    private IEnumerable<(string Dir, OpenCopy Copy)> Copies()
    {
        if (!Directory.Exists(_outside)) yield break;
        foreach (var dir in Directory.GetDirectories(_outside))
        {
            OpenCopy? copy = null;
            try { copy = JsonSerializer.Deserialize<OpenCopy>(File.ReadAllText(Path.Combine(dir, Manifest))); }
            catch (Exception ex) { Log.Quiet(ex); }
            if (copy is not null) yield return (dir, copy);
            else try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch (Exception ex) { Log.Quiet(ex); }
        }
    }

    /// Another program still holds one of the copies.
    private bool InUse() => Copies().Any(c =>
    {
        try { var path = Path.Combine(c.Dir, c.Copy.Name); if (File.Exists(path)) using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) { } return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; }
    });

    private static bool Scrap(string name) => name.Equals(Manifest, StringComparison.OrdinalIgnoreCase) || name.Equals(Manifest + ".tmp", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("~$") || (name.StartsWith(".grim-") && name.EndsWith(Unfinished));

    /// Looks at the copies that are open in other programs. Changed ones go back into the vault; with `all`, the rest is deleted. Without the key, changed ones wait.
    private void Sweep(bool all)
    {
        foreach (var (dir, was) in Copies().ToList())
            try
            {
                var copy = was;
                var path = Path.Combine(dir, copy.Name);
                var mine = _key is not null && copy.Vault == _here.Door?.Id;
                bool Same() => File.Exists(path) && StampOf(path) is var s && s.Size == copy.Size && s.Modified.Ticks == copy.Modified;
                if (!copy.Ready) { if (all) Directory.Delete(dir, recursive: true); continue; }      // nobody has seen it yet
                if (mine && File.Exists(path) && !Same() && (all || DateTime.UtcNow - StampOf(path).Modified > TimeSpan.FromSeconds(2)))
                {
                    var old = Entry(copy.Id);
                    if (AddOne(path, old?.About.Folder ?? copy.Folder, (old?.About ?? new VaultMeta { Name = copy.Name, Created = DateTime.UtcNow.Ticks })) is not { } stamp) continue;
                    copy = copy with { Id = LastAdded, Size = stamp.Size, Modified = stamp.Modified.Ticks, Saved = true };
                    Write(dir, copy);
                    At?.Invoke("saved back");
                    // The version from before it was opened stays in Deleted. Those in between, from saving again and again, don't.
                    if (old is not null && was.Saved) Remove(old);
                    else if (old is not null)
                    {
                        var about = VaultFile.Change(old.Path, _key!, a => a with { Deleted = _now().ToUnixTimeMilliseconds(), Older = true });
                        lock (_gate) _entries[old.Id] = old with { About = about };
                    }
                    ListChanged?.Invoke();
                }
                if (!all) continue;
                // Something else that a program saved beside it.
                var others = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => f != path && !Scrap(Path.GetFileName(f))).ToList();
                if (mine)
                    foreach (var other in others.ToList())
                        if (AddOne(other, copy.Folder) is { } stamp && LeaveOriginal(other, stamp, "delete") is null) { others.Remove(other); ListChanged?.Invoke(); }
                if (others.Count > 0) continue;
                if (File.Exists(path))
                {
                    if (!Same()) continue;
                    // Nobody else may have it open, and it's still the one that is in the vault: then it goes.
                    if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, FileAttributes.Normal);
                    using var last = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
                    if (last.Length != copy.Size || File.GetLastWriteTimeUtc(path).Ticks != copy.Modified) continue;
                }
                if (File.Exists(path)) File.Delete(path);
                Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Log.Quiet(ex); }       // still open: next time
    }

    // MARK: Second copy, moving and checking

    /// Copies a locked file as it is, and compares the two before it gets its name.
    private void CopyRaw(string from, string to)
    {
        var half = to + Unfinished;
        try
        {
            using (var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            {
                Room(Path.GetDirectoryName(to)!, source.Length);
                string was;
                using (var file = new FileStream(half, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[1 << 20];
                    for (int got; (got = source.Read(buffer)) > 0;) { _stop.Token.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, got); file.Write(buffer, 0, got); Progress(got); }
                    file.Flush(flushToDisk: true);
                    was = Convert.ToBase64String(hash.GetHashAndReset());
                }
                using var back = new FileStream(half, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
                if (Hash(back) != was) throw new IOException("The drive didn't save it correctly.");
            }
            File.Move(half, to, overwrite: true);
        }
        catch (Exception ex) when (ex is not CrashedException) { try { File.Delete(half); } catch (Exception again) { Log.Quiet(again); } throw; }
    }

    /// The same file with the same name inside: only what changed is copied again.
    private static bool SameFile(string a, string b)
    {
        if (!File.Exists(b) || new FileInfo(a).Length != new FileInfo(b).Length) return false;
        static byte[] Head(string path)
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            var head = new byte[VaultFile.Start];
            f.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            return head;
        }
        return Head(a).AsSpan().SequenceEqual(Head(b));
    }

    public string? CopyFolder => _options.SecondCopy is { } s ? Path.Combine(s, CopyName) : null;
    public bool CopyHere => _options.SecondCopy is { } s && Directory.Exists(s);

    /// Why this can't be the place for the second copy, or null.
    public string? SetSecondCopy(string? folder)
    {
        if (folder is not null)
        {
            if (Inside(folder, _options.Folder!) || Inside(_options.Folder!, Path.Combine(folder, CopyName))) return "Choose a folder outside the vault, best on another drive.";
            if (VaultKeys.ReadDoor(Path.Combine(folder, CopyName)) is { } other && other.Id != Door?.Id) return "There is a copy of another vault in this folder.";
        }
        Set(o => { o.SecondCopy = folder; o.Copied = null; });
        return null;
    }

    /// Brings the second copy up to date. Only what the user deleted for good is deleted there, never what is merely missing here.
    public async Task CopyAsync()
    {
        if (CopyFolder is not { } to || !CopyHere || _key is null) return;
        List<string> problems = [];
        var next = new List<VaultEntry>();
        var first = await RunAsync("tidy", 0, _ =>
        {
            if (VaultKeys.ReadDoor(to) is { } other && other.Id != Door!.Id) throw new IOException("There is a copy of another vault in this folder.");
            Directory.CreateDirectory(to);
            next.AddRange(Entries.Where(e => !SameFile(e.Path, There(e.Id))));
            // The door before the files, so that a copy that was cut off opens too.
            if (JsonSerializer.Serialize(VaultKeys.ReadDoor(to)) != JsonSerializer.Serialize(Door)) VaultKeys.WriteDoor(to, Door!);
            if (!File.Exists(Path.Combine(to, ReadMe))) WriteReadMe(to);
            return 0;
        }, quiet: true).ConfigureAwait(false);
        problems.AddRange(first.Problems);
        string There(string id) => Path.Combine(to, id + VaultFile.Extension);
        // One turn for each file, so that nobody has to wait for all of them.
        foreach (var e in first.Problems.Count > 0 ? [] : next)
        {
            var one = await RunAsync("second", VaultFile.LengthFor(e.About.Size) * 2, _ =>
            {
                if (Entry(e.Id) is not { } still) return 0;
                CopyRaw(still.Path, There(e.Id));
                return 1;
            }, tell: false).ConfigureAwait(false);
            if (one.Stopped || _key is null || _locking) return;
            problems.AddRange(one.Problems.Select(p => $"The second copy of {e.About.Name}: {p}"));
        }
        if (problems.Count == 0)
            problems.AddRange((await RunAsync("tidy", 0, _ =>
            {
                foreach (var id in GoneIds(_options.Folder!)) if (Entry(id) is null && File.Exists(There(id))) File.Delete(There(id));
                return 0;
            }, quiet: true).ConfigureAwait(false)).Problems);
        if (_key is null) return;
        if (problems.Count == 0) Set(o => o.Copied = _now().ToUnixTimeMilliseconds());
        else Finished?.Invoke(new("second", 0, problems));
    }

    private static HashSet<string> GoneIds(string folder)
    {
        try { return File.Exists(Path.Combine(folder, GoneFile)) ? [.. File.ReadAllLines(Path.Combine(folder, GoneFile)).Where(l => l.Length == 32)] : []; }
        catch (IOException ex) { Log.Quiet(ex); return []; }
    }

    /// Moves the vault's folder. The old one is only emptied once everything is in the new place.
    public Task<VaultResult> MoveVaultAsync(string chosen) => RunAsync("move", 0, problems =>
    {
        var old = _options.Folder!;
        if (Inside(chosen, old)) { problems.Add("Choose a folder outside the vault."); return 0; }
        if (VaultKeys.ReadDoor(chosen) is not null) { problems.Add("There is a vault in this folder already."); return 0; }
        var to = PlaceIn(chosen);
        Directory.CreateDirectory(to);
        // Also the damaged ones, as they are.
        var files = Directory.GetFiles(old, "*" + VaultFile.Extension).Append(Path.Combine(old, GoneFile)).Where(File.Exists).ToList();
        _total = files.Sum(f => new FileInfo(f).Length) * 2;
        Room(to, _total / 2);
        VaultKeys.WriteDoor(to, Door!);
        WriteReadMe(to);
        foreach (var f in files) CopyRaw(f, Path.Combine(to, Path.GetFileName(f)));
        At?.Invoke("moved");
        _options.Folder = to;
        Save();
        Load();
        foreach (var f in files.Concat(new[] { VaultKeys.DoorFile, VaultKeys.DoorSpare, ReadMe }.Select(n => Path.Combine(old, n))))
            try { File.Delete(f); } catch (Exception ex) { Log.Quiet(ex); }
        try { if (!Directory.EnumerateFileSystemEntries(old).Any()) Directory.Delete(old); } catch (Exception ex) { Log.Quiet(ex); }
        return files.Count;
    });

    /// Reads every file from beginning to end. A damaged one is put right from the second copy, if that one is whole.
    public Task<VaultResult> CheckAsync() => RunAsync("check", Entries.Sum(e => e.About.Size), problems =>
    {
        var bad = new List<string>();
        var done = 0;
        foreach (var (path, name) in Entries.Select(e => (e.Path, e.About.Name)).Concat(Damaged.Select(d => (d, Path.GetFileName(d)))).ToList())
        {
            Step(name);
            try { VaultFile.Verify(path, _key!, Progress, _stop.Token); done++; }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                Log.Quiet(ex);
                if (Repair(path)) { problems.Add($"{name}: It was damaged. Grim put it right from the second copy."); done++; }
                else { bad.Add(path); problems.Add($"{name}: {Why(ex)}{(CopyHere ? " The second copy doesn't have a good one either." : " A second copy could have saved it.")}"); }
            }
        }
        Load();
        Damaged = [.. Damaged.Union(bad)];
        _options.Checked = _now().ToUnixTimeMilliseconds();
        Save();
        return done;
    });

    private bool Repair(string path)
    {
        if (CopyFolder is not { } copies || Path.Combine(copies, Path.GetFileName(path)) is not { } good || !File.Exists(good)) return false;
        try
        {
            VaultFile.Verify(good, _key!, null, _stop.Token);
            if (File.Exists(path)) File.Move(path, path + ".damaged", overwrite: true);
            CopyRaw(good, path);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { Log.Quiet(ex); return false; }
    }

    /// Grim closes: stops what runs, takes changed files back and forgets the key.
    public void Dispose()
    {
        _closed = true;
        _timer?.Dispose();
        try { Task.Run(LockAsync).Wait(TimeSpan.FromSeconds(6)); } catch (Exception ex) { Log.Quiet(ex); }
    }
}
