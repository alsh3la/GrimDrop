using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Drop;

/// The Discord music bot (DiscordBot\*.py) inside Grim: no window, no console, nothing to install by hand.
/// Everything lives in %LOCALAPPDATA%\Grim\DiscordMusic: its own Python (never the PC's), the bot's parts, its playlists
/// (data) and the token, encrypted for this Windows account. Grim starts the bot if it was on when Grim was last closed.
///
/// Light on the PC: a waiting bot is one small process that sleeps until Discord calls. The YouTube part loads when
/// somebody is in a voice channel, its helpers run below normal priority, and downloads and updates never run during a game.
/// Knows nothing about WinUI, so tests\discord runs this same file.
public sealed partial class DiscordMusic : IDisposable
{
    // The tool that fetches Python and the bot's parts (https://docs.astral.sh/uv), pinned: a changed file is refused.
    private const string UvUrl = "https://files.pythonhosted.org/packages/57/60/a645cca710448004268b7731c4dc6fc7d084a7c620fc73ecc2127cb61661/uv-0.11.32-py3-none-win_amd64.whl";
    private const string UvSha256 = "855632ee1d2a8491986efa54c562b806cd32477761889a1e13624b519d98a45e";
    private const string PythonVersion = "3.13";
    private const int TokenRefused = 3;                              // bot.py's exit code
    private static readonly TimeSpan UpdateEvery = TimeSpan.FromHours(24);

    private readonly Action<Action> _ui;
    private readonly Func<bool> _gaming;
    private readonly object _lock = new();
    private readonly List<string> _log = [];
    private CancellationTokenSource? _stop;
    private Task _loop = Task.CompletedTask;
    private Process? _proc;
    private bool _disposed;

    /// `ui` runs an action on the window's thread; `gaming` says whether a game is running.
    public DiscordMusic(Action<Action> ui, Func<bool> gaming)
    {
        _ui = ui;
        _gaming = gaming;
        // A while after Grim itself, so signing in to Windows isn't slower.
        if (HasToken && Settings.On) Run(TimeSpan.FromSeconds(20));
    }

    public event Action? Changed;
    public event Action<string, string>? Notice;
    /// What the bot answers to something pressed on Grim's page.
    public event Action<string>? Said;

    /// "off", "setup", "starting", "on" or "waiting" (tries again by itself).
    public string Phase { get; private set; } = "off";
    /// What it's doing or what went wrong, for the page.
    public string? Detail { get; private set; }
    public bool Failed { get; private set; }
    /// bot.py's last "@grim" line: { name, servers, helper, at, playing: [{ guild, server, title, paused, position, queue, next… }], rooms: [{ guild, server, channels, lists }] }.
    public JsonNode? State { get; private set; }
    public bool IsOn => Phase != "off";
    public bool Playing => Phase == "on" && State?["playing"] is JsonArray { Count: > 0 };
    public bool HasToken => File.Exists(TokenFile);
    /// Linked to the playlist helper, whose ▶️ button then plays here.
    public bool HasHelper => File.Exists(HelperFile);
    public IReadOnlyList<string> LogLines { get { lock (_lock) return _log.ToList(); } }

    /// Memory the bot uses right now, in bytes.
    public long Memory
    {
        get
        {
            try { if (_proc is { HasExited: false } p) { p.Refresh(); return p.WorkingSet64; } } catch (Exception ex) { Log.Quiet(ex); }
            return 0;
        }
    }

    // ---- files ---------------------------------------------------------------------------------------------

    public static string Folder { get; } = AppPaths.File("DiscordMusic");
    private static string At(params string[] names) => Path.Combine([Folder, .. names]);
    private static string TokenFile => At("token.bin");
    private static string HelperFile => At("helper.bin");
    private static string Uv => At("uv", "uv.exe");
    private static string Source => Path.Combine(AppContext.BaseDirectory, "DiscordBot");

    public sealed class Options { public bool On { get; set; } public bool KeepAwake { get; set; } public DateTime Updated { get; set; } public string Parts { get; set; } = ""; }

    private Options Settings => _settings ??= Read();
    private Options? _settings;

    private static Options Read()
    {
        try { return JsonSerializer.Deserialize<Options>(File.ReadAllText(At("settings.json"))) ?? new(); }
        catch (Exception ex) { if (ex is not (FileNotFoundException or DirectoryNotFoundException)) Log.Quiet(ex); return new(); }
    }

    private void Save()
    {
        try { Directory.CreateDirectory(Folder); File.WriteAllText(At("settings.json"), JsonSerializer.Serialize(Settings)); }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    /// The PC never sleeps while the bot is on. Off: it only stays awake while music plays.
    public bool KeepAwake
    {
        get => Settings.KeepAwake;
        set { Settings.KeepAwake = value; Save(); Changed?.Invoke(); }
    }

    // ---- token ---------------------------------------------------------------------------------------------

    [GeneratedRegex(@"^[\w-]{20,}\.[\w-]{5,}\.[\w-]{20,}$")]
    private static partial Regex TokenShape();

    /// Encrypts and keeps the token, then starts the bot. The answer is for the page.
    public string SetToken(string token)
    {
        token = token.Trim().Trim('"');
        if (!TokenShape().IsMatch(token)) return "⚠ That isn't a bot token. Discord Developer Portal › your bot › Bot › Reset Token.";
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(TokenFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) { Log.Error("discordbot", "token not saved", ex); return $"⚠ {ex.Message}"; }
        _ = RestartAsync();
        return "Token saved. The bot is starting.";
    }

    private static string? Token() => Unlock(TokenFile);

    private static string? Unlock(string file)
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) { if (ex is not FileNotFoundException) Log.Quiet(ex); return null; }
    }

    [GeneratedRegex(@"^https://[\w.-]+/grim/\d{5,25}\?k=[\w-]{20,}$")]
    private static partial Regex HelperShape();

    /// The link from the playlist helper (⚙️ › 🎵 Grim-Music). It holds a key, so it's kept encrypted like the token. Empty: unlink.
    public string SetHelper(string link)
    {
        link = link.Trim();
        try
        {
            if (link == "") File.Delete(HelperFile);
            else if (!HelperShape().IsMatch(link)) return "⚠ That isn't the helper's link. In Discord: /menu › ⚙️ › 🎵 Grim-Music, then copy the whole link.";
            else
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllBytes(HelperFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(link), null, DataProtectionScope.CurrentUser));
            }
        }
        catch (Exception ex) { Log.Error("discordbot", "helper link not saved", ex); return $"⚠ {ex.Message}"; }
        if (IsOn) _ = RestartAsync();
        Changed?.Invoke();
        return link == "" ? "Unlinked from the playlist helper." : IsOn ? "Linked. The bot restarts to connect." : "Linked. It connects when the bot is on.";
    }

    public async Task ForgetTokenAsync()
    {
        await StopAsync();
        try { File.Delete(TokenFile); } catch (Exception ex) { Log.Quiet(ex); }
        Changed?.Invoke();
    }

    /// Takes the token and the playlists from the folder the bot used before Grim ran it (GrimMusic, with .env and playlists.db).
    public string Import(string folder)
    {
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true, AttributesToSkip = 0 };
            var env = Directory.EnumerateFiles(folder, ".env", options)
                .FirstOrDefault(f => File.ReadLines(f).Any(l => l.TrimStart('\uFEFF', ' ').StartsWith("DISCORD_TOKEN=", StringComparison.Ordinal)));
            if (env is null) return "⚠ No .env with DISCORD_TOKEN in that folder.";
            var token = File.ReadLines(env).Select(l => l.TrimStart('\uFEFF', ' ')).First(l => l.StartsWith("DISCORD_TOKEN=", StringComparison.Ordinal))[14..];
            var old = Path.GetDirectoryName(env)!;
            var copied = false;
            if (File.Exists(Path.Combine(old, "playlists.db")) && !File.Exists(At("data", "playlists.db")))
            {
                Directory.CreateDirectory(At("data"));
                foreach (var end in new[] { "-wal", "" })            // -wal: the newest changes, if the old bot didn't close properly
                    if (File.Exists(Path.Combine(old, "playlists.db" + end))) File.Copy(Path.Combine(old, "playlists.db" + end), At("data", "playlists.db" + end));
                copied = true;
            }
            var said = SetToken(token);
            return said.StartsWith('⚠') ? said : copied ? "Token and playlists moved to Grim. The bot is starting." : said;
        }
        catch (Exception ex) { Log.Error("discordbot", "import failed", ex); return $"⚠ {ex.Message}"; }
    }

    // ---- on / off ------------------------------------------------------------------------------------------

    public void Start()
    {
        if (!HasToken) return;
        Settings.On = true;
        Save();
        if (!IsOn) Run(TimeSpan.Zero);
    }

    public async Task StopAsync()
    {
        Settings.On = false;
        Save();
        await EndAsync();
    }

    private async Task RestartAsync()
    {
        await EndAsync();
        Start();
    }

    private async Task EndAsync()
    {
        _stop?.Cancel();
        await _loop;
    }

    private void Run(TimeSpan wait)
    {
        if (_disposed) return;
        _stop = new CancellationTokenSource();
        var ct = _stop.Token;
        Show("starting");
        _loop = Task.Run(() => LoopAsync(wait, ct));
    }

    private void Show(string phase, string? detail = null, bool failed = false)
    {
        Phase = phase;
        Detail = detail;
        Failed = failed;
        if (phase != "on") State = null;
        _ui(() => Changed?.Invoke());
    }

    /// Keeps the bot running until Grim stops it: sets it up, starts it, updates it, and starts it again if it falls.
    private async Task LoopAsync(TimeSpan wait, CancellationToken ct)
    {
        string? last = null;
        try
        {
            await Task.Delay(wait, ct);
            var pause = 5;
            while (true)
            {
                var began = DateTime.UtcNow;
                try
                {
                    await PrepareAsync(ct);
                    Show("starting");
                    var code = await RunBotAsync(ct);
                    if (code == TokenRefused)
                    {
                        Settings.On = false;
                        Save();
                        last = "Discord refused the token. Make a new one (Developer Portal › Bot › Reset Token) and paste it here.";
                        _ui(() => Notice?.Invoke("Discord music bot", last));
                        return;
                    }
                    if (code is null) continue;                          // stopped for its daily update
                    AddLog($"— the bot stopped (exit {code}) —");
                    Log.Warn("discordbot", $"stopped, exit {code}");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    AddLog($"✖ {ex.Message}");
                    Log.Error("discordbot", "couldn't run", ex);
                    last = ex.Message;
                }
                if (DateTime.UtcNow - began > TimeSpan.FromMinutes(10)) pause = 5;
                Show("waiting", $"{last ?? "The bot stopped."} Trying again in {(pause < 60 ? $"{pause} seconds" : $"{pause / 60} min")}.", failed: true);
                last = null;
                await Task.Delay(TimeSpan.FromSeconds(pause), ct);
                pause = Math.Min(pause * 2, 300);
            }
        }
        catch (OperationCanceledException) { }
        finally { Show("off", last, failed: last is not null); }
    }

    // ---- setup and updates ---------------------------------------------------------------------------------

    private static string? Python() =>
        Directory.Exists(At("python"))
            ? Directory.EnumerateDirectories(At("python"), $"cpython-{PythonVersion}.*").Select(d => Path.Combine(d, "python.exe")).Where(File.Exists).Max()
            : null;

    /// Everything the bot needs, once; later only a newer YouTube part, once a day (YouTube changes often).
    private async Task PrepareAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(At("data"));
        Directory.CreateDirectory(At("bot"));
        foreach (var file in Directory.EnumerateFiles(Source)) File.Copy(file, At("bot", Path.GetFileName(file)), overwrite: true);
        try { if (Directory.Exists(At("temp"))) Directory.Delete(At("temp"), recursive: true); } catch (Exception ex) { Log.Quiet(ex); }
        Directory.CreateDirectory(At("temp"));

        var list = At("bot", "requirements.txt");
        var parts = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(await File.ReadAllTextAsync(list, ct) + UvSha256 + PythonVersion)));
        var ready = Python() is not null && Settings.Parts == parts;
        if (ready && (DateTime.UtcNow - Settings.Updated < UpdateEvery || _gaming())) return;

        try
        {
            if (!ready) Show("setup", "Getting ready for the first time, about 150 MB. You can keep using the PC.");
            else Show("starting", "Checking for a newer YouTube part…");
            if (!File.Exists(Uv) || !ready) await FetchUvAsync(ct);
            if (Python() is null) await UvAsync(ct, "python", "install", PythonVersion, "--no-bin", "--no-registry");
            string[] newer = ready ? ["-P", "yt-dlp", "-P", "yt-dlp-ejs", "-P", "deno"] : [];
            await UvAsync(ct, ["pip", "install", "--python", Python() ?? throw new IOException("Python wasn't installed."),
                "--break-system-packages", "--only-binary", ":all:", "-r", list, .. newer]);
            Settings.Parts = parts;
            Settings.Updated = DateTime.UtcNow;
            Save();
        }
        catch (Exception ex) when (ready && ex is not OperationCanceledException)
        {
            AddLog($"No update this time: {ex.Message}");                // e.g. offline: the parts it has still work
            Settings.Updated = DateTime.UtcNow - UpdateEvery + TimeSpan.FromHours(3);
            Save();
        }
    }

    private static async Task FetchUvAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        var data = await http.GetByteArrayAsync(UvUrl, ct);
        if (!Convert.ToHexString(SHA256.HashData(data)).Equals(UvSha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The setup tool isn't the expected file, so it wasn't used.");
        using var zip = new ZipArchive(new MemoryStream(data));
        Directory.CreateDirectory(At("uv"));
        zip.Entries.First(e => e.FullName.EndsWith("/scripts/uv.exe", StringComparison.Ordinal)).ExtractToFile(Uv, overwrite: true);
    }

    private async Task UvAsync(CancellationToken ct, params string[] args)
    {
        var start = Hidden(Uv, [.. args, "--no-cache", "--no-progress", "--no-config"]);
        start.Environment["UV_PYTHON_INSTALL_DIR"] = At("python");
        using var proc = new Process { StartInfo = start };
        using var job = new Job();
        var said = new List<string>();
        void Hear(string? line) { if (!string.IsNullOrWhiteSpace(line)) { lock (said) said.Add(line.Trim()); AddLog(line); } }
        proc.OutputDataReceived += (_, e) => Hear(e.Data);
        proc.ErrorDataReceived += (_, e) => Hear(e.Data);
        proc.Start();
        job.Add(proc);
        try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) { Log.Quiet(ex); }
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        await proc.WaitForExitAsync(ct);                                 // cancelled: the job closes it
        if (proc.ExitCode == 0) return;
        lock (said) throw new IOException($"Setup didn't finish: {said.LastOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)) ?? said.LastOrDefault() ?? $"exit {proc.ExitCode}"}");
    }

    private static ProcessStartInfo Hidden(string exe, IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(exe, args)
        {
            WorkingDirectory = Folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        // Its own Python: settings the PC may have for another one don't apply.
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase) || k.StartsWith("UV_", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(name);
        start.Environment["TEMP"] = start.Environment["TMP"] = At("temp");
        return start;
    }

    // ---- the bot -------------------------------------------------------------------------------------------

    /// Runs the bot until it ends. Null: it was stopped here for its daily update.
    private async Task<int?> RunBotAsync(CancellationToken ct)
    {
        var token = Token() ?? throw new IOException("The token can't be read on this Windows account. Paste it again.");
        var name = $@"Local\Grim-DiscordMusic-{Environment.ProcessId}-{Guid.NewGuid():N}";
        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var start = Hidden(Python()!, ["-s", "-u", "-X", "utf8", At("bot", "bot.py")]);
        start.Environment["DISCORD_TOKEN"] = token;
        start.Environment["DATA_DIR"] = At("data");
        start.Environment["GRIM_STOP"] = name;
        if (Unlock(HelperFile) is { } helper) start.Environment["HELPER_LINK"] = helper;
        using var job = new Job();                                       // closing it (or Grim crashing) ends the bot and its helpers
        start.RedirectStandardInput = true;                              // what is pressed on Grim's page (Tell)
        start.StandardInputEncoding = new UTF8Encoding(false);
        using var proc = new Process { StartInfo = start };
        proc.OutputDataReceived += (_, e) => Hear(e.Data);
        proc.ErrorDataReceived += (_, e) => Hear(e.Data);
        proc.Start();
        job.Add(proc);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        _proc = proc;
        Log.Info("discordbot", "started");
        try
        {
            var ended = proc.WaitForExitAsync(CancellationToken.None);
            while (await Task.WhenAny(ended, Task.Delay(TimeSpan.FromMinutes(30), ct)) != ended)
            {
                var update = !ct.IsCancellationRequested && !Playing && !_gaming() && DateTime.UtcNow - Settings.Updated > UpdateEvery;
                if (!update && !ct.IsCancellationRequested) continue;
                stop.Set();                                              // it leaves the voice channel, then ends
                await Task.WhenAny(ended, Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None));
                Log.Info("discordbot", update ? "stopped for an update" : "stopped");
                ct.ThrowIfCancellationRequested();
                return null;
            }
            return proc.ExitCode;
        }
        finally { _proc = null; }
    }

    /// Asks the running bot for something: { do: "pause", guild, … }, as bot.py's _do lists them. False: it isn't on.
    public bool Tell(JsonNode ask)
    {
        if (Phase != "on" || _proc is not { } proc) return false;
        try
        {
            lock (_lock) { proc.StandardInput.WriteLine(ask.ToJsonString()); proc.StandardInput.Flush(); }
            return true;
        }
        catch (Exception ex) { Log.Quiet(ex); return false; }            // it ended this very moment
    }

    private void Hear(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        if (line.StartsWith("@grim-said ", StringComparison.Ordinal))
        {
            try { if (JsonNode.Parse(line[11..])?["text"]?.GetValue<string>() is { Length: > 0 } text) _ui(() => Said?.Invoke(text)); }
            catch (Exception ex) { Log.Quiet(ex); }
            return;
        }
        if (!line.StartsWith("@grim ", StringComparison.Ordinal)) { AddLog(line); return; }
        try
        {
            var first = Phase != "on";
            var state = JsonNode.Parse(line[6..]);
            _ui(() =>
            {
                if (_proc is null) return;
                State = state;
                Phase = "on";
                Detail = null;
                Failed = false;
                Changed?.Invoke();
            });
            if (first) Log.Info("discordbot", "online");
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    private void AddLog(string line)
    {
        // The bot writes colours for a console.
        line = Colours().Replace(line, "");
        lock (_lock)
        {
            _log.Add(line);
            if (_log.Count > 200) _log.RemoveRange(0, _log.Count - 200);
        }
        _ui(() => Changed?.Invoke());
    }

    [GeneratedRegex(@"\x1B\[[0-9;]*m")]
    private static partial Regex Colours();

    public void Dispose()
    {
        _disposed = true;
        _stop?.Cancel();
        try { _loop.Wait(TimeSpan.FromSeconds(3)); } catch (Exception ex) { Log.Quiet(ex); }    // long enough to leave the channel
    }

    /// Windows ends every process in it when it closes, also if Grim itself is ended.
    private sealed class Job : IDisposable
    {
        private readonly IntPtr _handle = CreateJobObject(IntPtr.Zero, null);

        public Job()
        {
            var limits = new ExtendedLimits { Basic = { LimitFlags = 0x2000 } };                 // KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(_handle, 9, ref limits, Marshal.SizeOf<ExtendedLimits>())) Log.Warn("discordbot", $"job limits: {Marshal.GetLastWin32Error()}");
        }

        public void Add(Process p)
        {
            if (!AssignProcessToJobObject(_handle, p.Handle)) Log.Warn("discordbot", $"job: {Marshal.GetLastWin32Error()}");
        }

        public void Dispose() => CloseHandle(_handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            public BasicLimits Basic;
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
            public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits info, int size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    }
}
