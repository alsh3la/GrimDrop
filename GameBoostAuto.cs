using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Drop;

/// A game Game Boost knows: found running full screen, or added by hand.
public sealed class GameProfile
{
    public required string Path { get; init; }
    public required string Name { get; set; }
    /// App ids (executable paths, lower case) to close for this game. null = the recommended apps.
    public List<string>? Close { get; set; }
}

/// Auto mode, per-game lists and the power plan.
public sealed partial class GameBoost
{
    private sealed class BoostSettings
    {
        public bool AutoBoost { get; set; }
        public bool AutoReopen { get; set; } = true;
        public bool HighPerformance { get; set; } = true;
        public List<GameProfile> Games { get; set; } = [];
        /// Apps you said aren't games (executable paths), so Grim doesn't ask again.
        public List<string> NotGames { get; set; } = [];
        /// The plan to go back to after playing (null = nothing to restore).
        public string? SavedPowerPlan { get; set; }
        public bool HighPriority { get; set; } = true;
        public bool KeepCoresAwake { get; set; } = true;
        /// Core parking value to put back: (plan GUID, minimum cores %), null = nothing changed.
        public string? SavedCoresPlan { get; set; }
        public int SavedMinCores { get; set; }
        /// Max performance: the apps to leave open, and what to bring back at the next start.
        public List<string> MaxKeep { get; set; } = [];
        public AfterMax? AfterMax { get; set; }
        public string? GamePreset { get; set; }          // display preset while playing ("game"), null = off
    }

    private BoostSettings _settings = new();
    private string _settingsFile = "";
    private Timer? _watch;
    private int _ticking;
    private int? _gamePid;

    /// Raised on the UI thread for things worth a notification (title, text).
    public event Action<string, string>? Notice;

    public bool AutoBoost
    {
        get => _settings.AutoBoost;
        set { _settings.AutoBoost = value; SaveSettings(); Set(() => { }); }
    }

    public bool AutoReopen
    {
        get => _settings.AutoReopen;
        set { _settings.AutoReopen = value; SaveSettings(); Set(() => { }); }
    }

    public bool HighPerformance
    {
        get => _settings.HighPerformance;
        set { _settings.HighPerformance = value; SaveSettings(); Set(() => { }); }
    }

    /// The detected game runs at high CPU priority (like Razer Cortex's CPU core priority).
    public bool HighPriority
    {
        get => _settings.HighPriority;
        set { _settings.HighPriority = value; SaveSettings(); Set(() => { }); }
    }

    /// While boosted, CPU cores aren't parked (Windows' minimum-cores setting at 100%); put back afterwards.
    public bool KeepCoresAwake
    {
        get => _settings.KeepCoresAwake;
        set { _settings.KeepCoresAwake = value; SaveSettings(); Set(() => { }); }
    }

    /// Display preset applied while a game is detected (null = off). The window applies it through DisplayPresetRequested.
    public string? GamePreset
    {
        get => _settings.GamePreset;
        set { _settings.GamePreset = value; SaveSettings(); Set(() => { }); }
    }

    /// (preset name or null to restore) — raised on the UI thread when a game starts or ends.
    public event Action<string?>? DisplayPresetRequested;

    public IReadOnlyList<GameProfile> Games => _settings.Games;

    /// An app in front that has used the GPU heavily for about 30 s and isn't known: "Is this a game?"
    public (int Pid, string Path, string Name)? Candidate { get; private set; }
    private string? _heavyPath;
    private int _heavyTicks;

    /// Answer to the "Is this a game?" question.
    public void AnswerCandidate(bool isGame)
    {
        if (Candidate is not { } c) return;
        Candidate = null;
        if (isGame)
        {
            AddGame(c.Path);
            if (ProcessPaths.IsRunning(c.Pid, System.IO.Path.GetFileNameWithoutExtension(c.Path))) _ = GameStartedAsync(c.Pid, c.Path);
        }
        else
        {
            _settings.NotGames.Add(c.Path);
            SaveSettings();
        }
        Set(() => { });
    }
    public string? ActiveGame { get; private set; }
    public string? ActiveGamePath { get; private set; }
    public bool PowerPlanSwitched => _settings.SavedPowerPlan is not null;
    public string? PowerNote { get; private set; }

    private void StartAuto()
    {
        _settingsFile = AppPaths.File("gameboost-settings.json");
        try { _settings = JsonSerializer.Deserialize<BoostSettings>(File.ReadAllText(_settingsFile)) ?? new(); }
        catch { _settings = new(); }
        _settings.MaxKeep ??= [];
        _after = _settings.AfterMax;
        _watch = new Timer(OnWatchTick, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(4));
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_settingsFile)!);
            File.WriteAllText(_settingsFile, JsonSerializer.Serialize(_settings));
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    // MARK: Games

    public GameProfile AddGame(string path)
    {
        var existing = _settings.Games.FirstOrDefault(g => string.Equals(g.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        var game = new GameProfile { Path = path, Name = Describe(path).Name };
        _settings.Games.Add(game);
        SaveSettings();
        Set(() => { });
        return game;
    }

    /// Adds an app from the last scan as a game.
    public void AddGameFromScan(string id)
    {
        if (Apps.FirstOrDefault(a => a.Id == id) is { } app) AddGame(app.Path);
    }

    public void RemoveGame(string path)
    {
        _settings.Games.RemoveAll(g => string.Equals(g.Path, path, StringComparison.OrdinalIgnoreCase));
        SaveSettings();
        Set(() => { });
    }

    /// null = close the recommended apps for this game.
    public void SetGameApps(string path, List<string>? ids)
    {
        if (_settings.Games.FirstOrDefault(g => string.Equals(g.Path, path, StringComparison.OrdinalIgnoreCase)) is not { } game) return;
        game.Close = ids?.Where(id => !string.Equals(id, path, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        SaveSettings();
        Set(() => { });
    }

    // MARK: Boost now (button, iPhone, auto mode)

    /// Scans, then closes the running game's list (or the recommended apps) and switches the power plan.
    public async Task<string> BoostNowAsync()
    {
        if (Busy is not null) return "Game Boost is busy, try again in a moment.";
        await ScanAsync();
        var game = ActiveGamePath is { } p
            ? _settings.Games.FirstOrDefault(g => string.Equals(g.Path, p, StringComparison.OrdinalIgnoreCase))
            : null;
        var ids = (game?.Close is { } list
                ? Apps.Where(a => list.Contains(a.Id) && a.Kind != BoostKind.Kept)
                : Apps.Where(a => a.Kind == BoostKind.Recommended))
            .Where(a => !string.Equals(a.Path, ActiveGamePath, StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Id)
            .ToList();
        if (HighPerformance) await EnterHighPerformanceAsync();
        if (KeepCoresAwake) await UnparkCoresAsync();
        if (ids.Count == 0)
        {
            Set(() => Result = "Nothing to close." + (PowerPlanSwitched ? " High performance power plan is on." : ""));
            return Result!;
        }
        await CloseAsync(ids, force: false);
        return Result ?? "Done.";
    }

    // MARK: Auto mode

    /// Every 4 s: is a game in front (one in the list, or a full-screen app from a game folder)? Has it quit?
    private void OnWatchTick(object? _)
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            CheckAfterMax();
            if (_gamePid is int pid)
            {
                if (!IsRunning(pid)) _ui.TryEnqueue(() => _ = GameEndedAsync());
                return;
            }
            if (Foreground() is not { } fg) return;
            var known = _settings.Games.Any(g => string.Equals(g.Path, fg.Path, StringComparison.OrdinalIgnoreCase));
            if (known || (fg.FullScreen && LooksLikeGame(fg.Path)))
            {
                _ui.TryEnqueue(() => _ = GameStartedAsync(fg.Pid, fg.Path));
                return;
            }
            WatchGpu(fg.Pid, fg.Path);
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        finally { Volatile.Write(ref _ticking, 0); }
    }

    private async Task GameStartedAsync(int pid, string path)
    {
        if (_gamePid is not null) return;
        _gamePid = pid;
        _gameExe = System.IO.Path.GetFileNameWithoutExtension(path);
        GameGuard.SetGame(path);
        var game = AddGame(path);
        Set(() => { ActiveGame = game.Name; ActiveGamePath = game.Path; });
        // Changing a protected game's priority means opening its process with write rights: never for anti-cheat titles.
        if (HighPriority && !GameGuard.IsProtected(path)) RaisePriority(pid, game.Name);
        if (_leaving) return;
        if (GamePreset is { } preset) DisplayPresetRequested?.Invoke(preset);
        if (!AutoBoost) return;
        var result = await BoostNowAsync();
        Notice?.Invoke($"Game Boost · {game.Name}", result);
    }

    private async Task GameEndedAsync()
    {
        if (_gamePid is null) return;
        _gamePid = null;
        _gameExe = null;
        GameGuard.SetGame(null);
        var name = ActiveGame;
        Set(() => { ActiveGame = null; ActiveGamePath = null; });
        if (GamePreset is not null) DisplayPresetRequested?.Invoke(null);
        if (!AutoBoost) return;
        if (AutoReopen && Closed.Count > 0)
        {
            await ReopenAsync();
            Notice?.Invoke("Game Boost", $"{name} closed. {Result}");
        }
        else if (PowerPlanSwitched || _settings.SavedCoresPlan is not null)
        {
            await RestorePowerPlanAsync();
            Notice?.Invoke("Game Boost", $"{name} closed. Power plan restored.");
        }
    }

    /// A game outside the usual folders (or windowed): the app in front keeps the GPU busy (40%+ for ~30 s).
    private void WatchGpu(int pid, string path)
    {
        var id = path.ToLowerInvariant();
        if (Candidate is not null || id.StartsWith(Windir) || id == Self
            || _settings.NotGames.Contains(path, StringComparer.OrdinalIgnoreCase))
        { _heavyTicks = 0; return; }
        var (kind, category, _) = Classify(id, null);
        if (kind == BoostKind.Kept || category is "Browser" or "Game launcher" or "Work app" or "Chat" or "Music") { _heavyTicks = 0; return; }

        var use = SystemMonitor.GpuUseByProcess().GetValueOrDefault(pid);
        if (use < 40 || _heavyPath != path) { _heavyPath = path; _heavyTicks = use >= 40 ? 1 : 0; return; }
        if (++_heavyTicks < 8) return;                                    // 8 × 4 s
        _heavyTicks = 0;
        var name = Describe(path).Name;
        _ui.TryEnqueue(() =>
        {
            Candidate = (pid, path, name);
            Set(() => { });
            CandidateFound?.Invoke(name);
        });
    }

    /// Raised on the UI thread with the app's name when Grim wants to ask "Is this a game?".
    public event Action<string>? CandidateFound;

    private static readonly string[] GameFolders =
    [
        "\\steamapps\\common\\", "\\epic games\\", "\\riot games\\", "\\xboxgames\\", "\\rockstar games\\",
        "\\ea games\\", "\\electronic arts\\", "\\ubisoft game launcher\\games\\", "\\gog galaxy\\games\\",
        "\\gog games\\", "\\call of duty\\", "\\battle.net\\games\\", "\\games\\", "\\windowsapps\\microsoft.minecraft",
    ];

    private static bool LooksLikeGame(string path)
    {
        var id = path.ToLowerInvariant();
        if (id.StartsWith(Windir) || id == Self) return false;
        if (!GameFolders.Any(id.Contains)) return false;
        var (kind, category, _) = Classify(id, null);
        return kind != BoostKind.Kept && category != "Game launcher";
    }

    /// From the system's process list: no handle is opened to the game (anti-cheats watch for that).
    private static bool IsRunning(int pid) => ProcessPaths.IsRunning(pid, _gameExe);

    private static string? _gameExe;

    /// Games are never opened by the scan (no CPU-time reads): known games, game folders, anti-cheat titles.
    private static bool IsGameOrProtected(string path) =>
        GameGuard.IsProtectedFolder(path)
        || string.Equals(path, GameGuard.GamePath, StringComparison.OrdinalIgnoreCase)
        || LooksLikeGame(path);

    private static (int Pid, string Path, bool FullScreen)? Foreground()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == Environment.ProcessId) return null;
        if (ImagePath((int)pid) is not { } path) return null;

        var full = false;
        if (GetWindowRect(hwnd, out var r))
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info))
            {
                var m = info.Monitor;
                full = r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
            }
        }
        return ((int)pid, path, full);
    }

    // MARK: Power plan

    private const string HighPerformanceGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    private const string UltimateGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";

    private async Task EnterHighPerformanceAsync()
    {
        if (PowerPlanSwitched) return;
        var note = await Task.Run(() =>
        {
            var current = ActivePlan();
            if (current is null) return "Couldn't read the power plan.";
            if (current is HighPerformanceGuid or UltimateGuid) return "Already on a high performance power plan.";
            if (!Powercfg("/setactive SCHEME_MIN", out _)) return "This PC has no High performance power plan.";
            _settings.SavedPowerPlan = current;
            SaveSettings();
            return "High performance power plan on until you reopen your apps.";
        });
        Set(() => PowerNote = note);
    }

    public async Task RestorePowerPlanAsync()
    {
        await RestoreCoresAsync();
        if (_settings.SavedPowerPlan is not { } saved) return;
        var ok = await Task.Run(() => Powercfg($"/setactive {saved}", out _));
        _settings.SavedPowerPlan = null;
        SaveSettings();
        Set(() => PowerNote = ok ? "Power plan restored." : "Couldn't restore the power plan; pick it in Control Panel › Power Options.");
    }

    // MARK: Game priority and core parking

    private static void RaisePriority(int pid, string name)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.PriorityClass is ProcessPriorityClass.Normal or ProcessPriorityClass.BelowNormal or ProcessPriorityClass.AboveNormal)
            {
                p.PriorityClass = ProcessPriorityClass.High;
                Log.Info("boost", $"{name} set to high priority");
            }
        }
        catch (Exception ex) { Log.Warn("boost", $"Couldn't raise {name}'s priority: {ex.Message}"); }   // e.g. protected by anti-cheat
    }

    /// Minimum unparked cores = 100% on the active plan (the processor-power setting CPMINCORES); old value saved.
    private async Task UnparkCoresAsync()
    {
        if (_settings.SavedCoresPlan is not null) return;
        await Task.Run(() =>
        {
            if (ActivePlan() is not { } plan) return;
            if (!Powercfg($"/query {plan} SUB_PROCESSOR CPMINCORES", out var output)) return;
            var m = Regex.Match(output, @"Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)");
            if (!m.Success) return;
            var current = Convert.ToInt32(m.Groups[1].Value, 16);
            if (current >= 100) return;                                  // nothing parked already
            if (!Powercfg($"/setacvalueindex {plan} SUB_PROCESSOR CPMINCORES 100", out _)) return;
            Powercfg($"/setactive {plan}", out _);
            _settings.SavedCoresPlan = plan;
            _settings.SavedMinCores = current;
            SaveSettings();
            Log.Info("boost", $"Core parking off (was {current}% minimum cores)");
        });
    }

    private async Task RestoreCoresAsync()
    {
        if (_settings.SavedCoresPlan is not { } plan) return;
        var value = _settings.SavedMinCores;
        await Task.Run(() =>
        {
            Powercfg($"/setacvalueindex {plan} SUB_PROCESSOR CPMINCORES {value}", out _);
            if (ActivePlan() == plan) Powercfg($"/setactive {plan}", out _);
        });
        _settings.SavedCoresPlan = null;
        SaveSettings();
        Log.Info("boost", $"Core parking restored ({value}% minimum cores)");
    }

    private static string? ActivePlan()
    {
        if (!Powercfg("/getactivescheme", out var output)) return null;
        var m = Regex.Match(output, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        return m.Success ? m.Value.ToLowerInvariant() : null;
    }

    private static bool Powercfg(string args, out string output)
    {
        output = "";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powercfg.exe", args)
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            if (p is null) return false;
            output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(5000)) return false;
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    // MARK: Win32

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
