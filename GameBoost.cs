using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace Drop;

/// One app in the Game Boost list: every process of one executable in this user's session, added up.
public sealed class BoostApp
{
    public required string Id { get; init; }            // executable path, lower case
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required string Category { get; init; }
    public BoostKind Kind { get; init; }
    public string? Note { get; init; }
    public long Memory { get; set; }                     // working set, bytes
    public double Cpu { get; set; }                      // % of the whole CPU
    public int Processes { get; set; }
    public bool HasWindow { get; set; }
    public string? Icon { get; set; }                    // data: URL
}

public enum BoostKind { Recommended, Optional, Kept }

/// An app Game Boost closed, so it can be reopened later.
public sealed class ClosedApp
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public string? Arguments { get; init; }
    public bool CanReopen { get; init; }
    public long Memory { get; init; }
}

/// Scans running apps, closes the ones that aren't needed while gaming, and reopens them afterwards.
/// Only apps in the signed-in user's session are touched. Windows, services, security software,
/// drivers and hardware utilities, anti-cheat and remote-access tools are never closed.
public sealed class GameBoost
{
    private readonly DispatcherQueue _ui;
    private readonly string _closedFile;
    private readonly Dictionary<string, string?> _icons = new();
    private static readonly string Windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant() + "\\";
    private static readonly string Self = Environment.ProcessPath?.ToLowerInvariant() ?? "";

    public GameBoost(DispatcherQueue ui)
    {
        _ui = ui;
        _closedFile = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Drop", "gameboost.json");
        Closed = LoadClosed();
    }

    public event Action? Changed;

    public string? Busy { get; private set; }
    public IReadOnlyList<BoostApp> Apps { get; private set; } = [];
    public int SystemCount { get; private set; }
    public IReadOnlyList<ClosedApp> Closed { get; private set; }
    public IReadOnlyList<string> StillOpen { get; private set; } = [];
    public string? Result { get; private set; }
    public DateTime? ScannedAt { get; private set; }
    public long RamUsed { get; private set; }
    public long RamTotal { get; private set; }

    // MARK: Scan

    public async Task ScanAsync()
    {
        if (Busy is not null) return;
        Set(() => { Busy = "Scanning…"; Result = null; });
        try
        {
            var (apps, system) = await Task.Run(Scan);
            await LoadIconsAsync(apps);
            var (used, total) = Ram();
            Set(() =>
            {
                Apps = apps;
                SystemCount = system;
                StillOpen = StillOpen.Where(id => apps.Any(a => a.Id == id)).ToList();
                ScannedAt = DateTime.Now;
                RamUsed = used;
                RamTotal = total;
            });
        }
        catch (Exception ex) { Set(() => Result = $"Scan failed: {ex.Message}"); }
        finally { Set(() => Busy = null); }
    }

    private static (List<BoostApp> Apps, int System) Scan()
    {
        var session = Process.GetCurrentProcess().SessionId;
        var processes = Process.GetProcesses();
        var before = new Dictionary<int, TimeSpan>();
        foreach (var p in processes)
            try { before[p.Id] = p.TotalProcessorTime; } catch { }
        var clock = Stopwatch.StartNew();
        Thread.Sleep(700);
        var elapsed = clock.Elapsed.TotalMilliseconds * Environment.ProcessorCount;

        var groups = new Dictionary<string, BoostApp>();
        var system = 0;
        foreach (var p in processes)
        {
            using (p)
            {
                string? path;
                try
                {
                    if (p.SessionId != session || p.Id == 0 || p.Id == 4) { system++; continue; }
                    path = ImagePath(p.Id);
                }
                catch { system++; continue; }
                if (path is null) { system++; continue; }

                var id = path.ToLowerInvariant();
                if (!groups.TryGetValue(id, out var app))
                {
                    var info = Describe(path);
                    var (kind, category, note) = Classify(id, info.Company);
                    app = new BoostApp { Id = id, Name = info.Name, Path = path, Category = category, Kind = kind, Note = note };
                    groups[id] = app;
                }

                app.Processes++;
                try { app.Memory += p.WorkingSet64; } catch { }
                try
                {
                    if (before.TryGetValue(p.Id, out var start) && elapsed > 0)
                        app.Cpu += (p.TotalProcessorTime - start).TotalMilliseconds / elapsed * 100;
                }
                catch { }
                try { if (p.MainWindowHandle != IntPtr.Zero) app.HasWindow = true; } catch { }
            }
        }

        foreach (var a in groups.Values) a.Cpu = Math.Round(Math.Clamp(a.Cpu, 0, 100), 1);
        var list = groups.Values
            .OrderBy(a => a.Kind)
            .ThenByDescending(a => a.Memory)
            .ToList();
        return (list, system);
    }

    // MARK: Rules

    private static readonly HashSet<string> Security = Names(
        "msmpeng", "mpdefendercoreservice", "nissrv", "securityhealthsystray", "securityhealthservice",
        "avp", "avpui", "avgui", "avgsvc", "avastui", "avastsvc", "ekrn", "egui", "bdagent", "bdservicehost",
        "mbam", "mbamtray", "mbamservice", "nortonsecurity", "nswscsvc", "mcuicnt", "mfemms", "sophosui",
        "wrsa", "360tray", "avira.systray", "avguard", "hitmanpro", "zaprivacyservice");

    private static readonly string[] SecurityVendors =
        ["kaspersky", "eset", "bitdefender", "malwarebytes", "avast", "avg technologies", "norton", "gen digital",
         "mcafee", "sophos", "trend micro", "webroot", "avira", "check point", "f-secure", "comodo", "panda security"];

    private static readonly string[] HardwareVendors =
        ["nvidia", "realtek", "intel", "advanced micro devices", "amd ", "asustek", "asus", "logitech", "razer",
         "corsair", "steelseries", "micro-star", "msi", "elgato", "synaptics", "dolby", "a-volute", "nahimic",
         "wacom", "gigabyte", "hyperx", "roccat", "creative technology", "focusrite", "elan microelectronics"];

    private static readonly HashSet<string> AntiCheat = Names(
        "easyanticheat", "easyanticheat_eos", "beservice", "vgc", "vgtray", "faceit", "faceitclient",
        "eaanticheat.gameservice", "ricochet", "xigncode", "gameguard", "ace-tray", "nprotect");

    private static readonly HashSet<string> GamingTools = Names(
        "msiafterburner", "rtss", "rtsshooksloader64", "encoderserver", "losslessscaling", "obs64", "obs32",
        "streamlabs obs", "nvidia overlay", "nvidia app", "gamebar", "gamebarftserver", "xboxpcapp",
        "special k", "fpsmonitor", "hwinfo64", "hwmonitor");

    private static readonly HashSet<string> Remote = Names(
        "sunshine", "sunshinesvc", "tailscale", "tailscale-ipn", "tailscaled", "parsecd", "parsec",
        "anydesk", "teamviewer", "teamviewer_service", "rustdesk", "moonlight", "zerotier_desktop_ui", "cloudflared");

    private static readonly Dictionary<string, string> RecommendedApps = Map(
        ("Browser", ["chrome", "msedge", "firefox", "opera", "opera_gx", "brave", "vivaldi", "arc", "yandex"]),
        ("Cloud sync", ["onedrive", "dropbox", "googledrivefs", "icloud", "iclouddrive", "icloudservices", "icloudphotos",
                        "icloudhome", "megasync", "box", "pcloud", "nextcloud", "synologydrive"]),
        ("Work app", ["ms-teams", "teams", "skype", "zoom", "slack", "webex", "notion", "figma", "clickup", "asana"]),
        ("Background helper", ["adobecollabsync", "ccxprocess", "creative cloud", "adobeipcbroker", "coresync",
                               "acrotray", "jusched", "adobe desktop service", "acrobat_sl", "officeclicktorun",
                               "msoia", "lghub_updater", "cortana", "copilot", "microsoft.media.player"]),
        ("Windows extra", ["widgets", "widgetservice", "phoneexperiencehost", "yourphone", "crossdeviceresume",
                           "microsoft.photos", "photosapp", "hxoutlook", "hxtsr"]));

    private static readonly Dictionary<string, string> OptionalApps = Map(
        ("Chat", ["discord", "whatsapp", "telegram", "signal", "messenger", "viber", "line"]),
        ("Music", ["spotify", "applemusic", "itunes", "tidal", "deezer", "amazon music"]),
        ("Game launcher", ["steam", "steamwebhelper", "epicgameslauncher", "eadesktop", "eabackgroundservice", "ealauncher",
                           "upc", "ubisoftconnect", "galaxyclient", "battle.net", "riotclientservices", "riotclientux",
                           "launcher", "rockstarservice", "socialclubhelper", "playnite.desktopapp", "xboxapp"]));

    private static (BoostKind Kind, string Category, string? Note) Classify(string path, string? company)
    {
        var exe = System.IO.Path.GetFileNameWithoutExtension(path);
        var vendor = company?.ToLowerInvariant() ?? "";

        if (path == Self || exe == "msedgewebview2") return (BoostKind.Kept, "Drop / shared component", null);
        if (path.StartsWith(Windir)) return (BoostKind.Kept, "Windows", null);
        if (Security.Contains(exe) || SecurityVendors.Any(vendor.Contains)) return (BoostKind.Kept, "Security", null);
        if (AntiCheat.Contains(exe)) return (BoostKind.Kept, "Anti-cheat", null);
        if (Remote.Contains(exe)) return (BoostKind.Kept, "Remote access", null);
        if (GamingTools.Contains(exe)) return (BoostKind.Kept, "Gaming tool", null);
        if (HardwareVendors.Any(vendor.StartsWith) || HardwareVendors.Any(v => vendor.Contains(v + " ")))
            return (BoostKind.Kept, "Drivers & hardware", null);

        var store = path.Contains("\\windowsapps\\");
        if (RecommendedApps.TryGetValue(exe, out var category))
        {
            var note = category == "Browser" ? "Open tabs come back if the browser restores your last session."
                : store ? "Windows starts it again when needed." : null;
            return (BoostKind.Recommended, category, note);
        }
        if (OptionalApps.TryGetValue(exe, out category)) return (BoostKind.Optional, category, null);
        // Anything else in Windows' own app folder (Store system apps): leave alone.
        if (store && vendor.Contains("microsoft")) return (BoostKind.Kept, "Windows", null);
        return (BoostKind.Optional, "App", null);
    }

    // MARK: Close

    /// Closes the chosen apps: a normal close first (like clicking ✕), then background-only processes are ended.
    /// Apps with a window that stay open (maybe asking to save) are left alone unless `force` is set.
    public async Task CloseAsync(IReadOnlyCollection<string> ids, bool force)
    {
        if (Busy is not null || ids.Count == 0) return;
        var chosen = Apps.Where(a => ids.Contains(a.Id) && a.Kind != BoostKind.Kept).ToList();
        if (chosen.Count == 0) return;
        Set(() => { Busy = force ? "Force closing…" : "Closing apps…"; Result = null; });

        var (ramBefore, _) = Ram();
        var closed = new List<ClosedApp>();
        var stillOpen = new List<string>();
        var failed = new List<string>();
        try
        {
            await Task.Run(async () =>
            {
                foreach (var app in chosen)
                {
                    var outcome = await CloseOneAsync(app, force);
                    if (outcome == CloseOutcome.Closed)
                    {
                        if (!Closed.Any(c => string.Equals(c.Path, app.Path, StringComparison.OrdinalIgnoreCase))
                            && !closed.Any(c => c.Path == app.Path))
                        {
                            var store = app.Id.Contains("\\windowsapps\\");
                            closed.Add(new ClosedApp
                            {
                                Name = app.Name, Path = app.Path, Memory = app.Memory,
                                Arguments = store ? null : StartupArguments(app.Path),
                                CanReopen = !store,
                            });
                        }
                    }
                    else if (outcome == CloseOutcome.StillOpen) stillOpen.Add(app.Id);
                    else failed.Add(app.Name);
                }
            });
        }
        finally
        {
            await Task.Delay(800);
            var (ramAfter, total) = Ram();
            var freed = Math.Max(0, ramBefore - ramAfter);
            var all = Closed.Concat(closed).ToList();
            SaveClosed(all);

            var parts = new List<string>();
            if (closed.Count > 0) parts.Add($"Closed {closed.Count} app{(closed.Count > 1 ? "s" : "")}, freed {Gb(freed)} of RAM.");
            if (stillOpen.Count > 0) parts.Add($"{stillOpen.Count} still open (may be asking to save). Use Force close if you're sure.");
            if (failed.Count > 0) parts.Add($"Couldn't close {string.Join(", ", failed)} (it may run as administrator).");
            Set(() =>
            {
                Closed = all;
                StillOpen = stillOpen;
                Result = parts.Count > 0 ? string.Join(" ", parts) : "Nothing to close.";
                RamUsed = ramAfter;
                RamTotal = total;
                Busy = null;
            });
        }
        await ScanAsync();
    }

    private enum CloseOutcome { Closed, StillOpen, Failed }

    private static async Task<CloseOutcome> CloseOneAsync(BoostApp app, bool force)
    {
        var processes = Running(app.Id);
        if (processes.Count == 0) return CloseOutcome.Closed;
        try
        {
            if (!force)
            {
                foreach (var p in processes)
                    try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }

                // Up to 6 s for a normal close.
                for (var i = 0; i < 24 && processes.Any(Alive); i++) await Task.Delay(250);
                if (!processes.Any(Alive)) return CloseOutcome.Closed;

                // A window is still up: it may be asking to save. Don't end it without Force.
                if (processes.Where(Alive).Any(p => { try { return p.MainWindowHandle != IntPtr.Zero; } catch { return false; } }))
                    return CloseOutcome.StillOpen;
            }

            foreach (var p in processes.Where(Alive))
                try { p.Kill(); } catch { }             // not the tree: a launcher's game must survive
            for (var i = 0; i < 20 && processes.Any(Alive); i++) await Task.Delay(150);
            return processes.Any(Alive) ? CloseOutcome.Failed : CloseOutcome.Closed;
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }

        static bool Alive(Process p) { try { return !p.HasExited; } catch { return false; } }
    }

    private static List<Process> Running(string id)
    {
        var session = Process.GetCurrentProcess().SessionId;
        var result = new List<Process>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.SessionId == session && string.Equals(ImagePath(p.Id), id, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(p);
                    continue;
                }
            }
            catch { }
            p.Dispose();
        }
        return result;
    }

    // MARK: Reopen

    public async Task ReopenAsync()
    {
        if (Busy is not null || Closed.Count == 0) return;
        Set(() => { Busy = "Reopening apps…"; Result = null; });
        var opened = 0;
        var skipped = new List<string>();
        var list = Closed.ToList();
        await Task.Run(async () =>
        {
            foreach (var app in list)
            {
                if (!app.CanReopen) continue;             // Windows starts these itself
                if (Running(app.Path.ToLowerInvariant()) is { Count: > 0 } running)
                {
                    foreach (var p in running) p.Dispose();
                    continue;                             // already back
                }
                try
                {
                    Process.Start(new ProcessStartInfo(app.Path, app.Arguments ?? "")
                    {
                        UseShellExecute = true,
                        WorkingDirectory = System.IO.Path.GetDirectoryName(app.Path) ?? "",
                    });
                    opened++;
                    await Task.Delay(400);                // don't start everything in the same instant
                }
                catch { skipped.Add(app.Name); }
            }
        });
        SaveClosed([]);
        Set(() =>
        {
            Closed = [];
            StillOpen = [];
            Result = $"Reopened {opened} app{(opened == 1 ? "" : "s")}."
                     + (skipped.Count > 0 ? $" Couldn't start {string.Join(", ", skipped)}." : "");
            Busy = null;
        });
        await Task.Delay(1500);
        await ScanAsync();
    }

    public void ForgetClosed()
    {
        SaveClosed([]);
        Set(() => { Closed = []; Result = null; });
    }

    /// Apps that start with Windows usually have flags (e.g. "/background") in the Run key; reuse them.
    private static string? StartupArguments(string path)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (key is null) continue;
                foreach (var name in key.GetValueNames())
                {
                    if (key.GetValue(name) is not string command) continue;
                    var (exe, args) = SplitCommand(Environment.ExpandEnvironmentVariables(command));
                    if (string.Equals(exe, path, StringComparison.OrdinalIgnoreCase)) return args;
                }
            }
            catch { }
        }
        return null;
    }

    private static (string Exe, string? Args) SplitCommand(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            if (end > 0) return (command[1..end], command[(end + 1)..].Trim() is { Length: > 0 } a ? a : null);
        }
        var exeEnd = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeEnd > 0)
        {
            exeEnd += 4;
            return (command[..exeEnd], command[exeEnd..].Trim() is { Length: > 0 } a ? a : null);
        }
        return (command, null);
    }

    // MARK: Helpers

    private void Set(Action change)
    {
        void Apply() { change(); Changed?.Invoke(); }
        if (_ui.HasThreadAccess) Apply();
        else _ui.TryEnqueue(Apply);
    }

    private async Task LoadIconsAsync(List<BoostApp> apps)
    {
        foreach (var app in apps.Where(a => a.Kind != BoostKind.Kept))
        {
            if (!_icons.TryGetValue(app.Id, out var icon))
            {
                icon = await IconAsync(app.Path);
                _icons[app.Id] = icon;
            }
            app.Icon = icon;
        }
    }

    private static async Task<string?> IconAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumb = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 32, ThumbnailOptions.UseCurrentScale);
            if (thumb is null || thumb.Size == 0) return null;
            using var stream = thumb.AsStreamForRead();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            var type = string.IsNullOrEmpty(thumb.ContentType) ? "image/png" : thumb.ContentType;
            return $"data:{type};base64,{Convert.ToBase64String(memory.ToArray())}";
        }
        catch { return null; }
    }

    private static (string Name, string? Company) Describe(string path)
    {
        var fallback = System.IO.Path.GetFileNameWithoutExtension(path);
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            var name = !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription
                : !string.IsNullOrWhiteSpace(info.ProductName) ? info.ProductName : fallback;
            return (name.Trim(), info.CompanyName);
        }
        catch { return (fallback, null); }
    }

    private static string? ImagePath(int pid)
    {
        var handle = OpenProcess(QueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            var size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally { CloseHandle(handle); }
    }

    private static (long Used, long Total) Ram() => SystemMonitor.Memory();

    private static string Gb(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{bytes >> 20} MB";

    private List<ClosedApp> LoadClosed()
    {
        try { return JsonSerializer.Deserialize<List<ClosedApp>>(File.ReadAllText(_closedFile)) ?? []; }
        catch { return []; }
    }

    private void SaveClosed(List<ClosedApp> apps)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_closedFile)!);
            File.WriteAllText(_closedFile, JsonSerializer.Serialize(apps));
        }
        catch { }
    }

    private static HashSet<string> Names(params string[] names) => new(names, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string> Map(params (string Category, string[] Names)[] groups)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (category, names) in groups)
            foreach (var n in names) map[n] = category;
        return map;
    }

    private const uint QueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
