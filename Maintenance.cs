using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;

namespace Drop;

/// One thing Maintenance can clean, with what the last scan found.
public sealed class CleanItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public string? Note { get; init; }
    /// Ticked by default and included in automatic cleaning.
    public bool Safe { get; init; }
    /// Processes that must be closed first (their files are in use otherwise).
    public string[] BlockedBy { get; init; } = [];
    public long Size { get; set; }
    public int Files { get; set; }
    /// Set when the item can't be cleaned right now ("Close Chrome first").
    public string? Blocked { get; set; }
    /// Has a size (false for actions like flushing DNS).
    public bool HasSize { get; init; } = true;

    internal Func<IEnumerable<CleanTarget>> Targets { get; init; } = () => [];
}

/// A folder whose contents (not the folder itself) can be deleted; files newer than `MinAge` are kept.
internal readonly record struct CleanTarget(string Folder, TimeSpan MinAge, string Pattern = "*");

/// Periodic upkeep: temp files, browser and app caches, crash dumps, shader caches, DNS, Recycle Bin,
/// restore points and shortcuts to Windows' own tools. Only deletes caches and temporary files —
/// never cookies, passwords, history, downloads or settings.
public sealed class Maintenance
{
    private readonly DispatcherQueue _ui;
    private readonly Func<bool> _isGaming;
    private readonly string _file;
    private readonly Timer _timer;
    private State _state;

    private sealed class State
    {
        public int AutoDays { get; set; }                 // 0 = off
        public DateTime? LastRun { get; set; }
        public DateTime? LastRestorePoint { get; set; }
        public List<string>? Selected { get; set; }       // null = the safe items
        public long FreedTotal { get; set; }
    }

    public Maintenance(DispatcherQueue ui, Func<bool> isGaming)
    {
        _ui = ui;
        _isGaming = isGaming;
        _file = AppPaths.File("maintenance.json");
        try { _state = JsonSerializer.Deserialize<State>(File.ReadAllText(_file)) ?? new(); }
        catch { _state = new(); }
        Items = BuildItems();
        // Automatic cleaning: checked 3 minutes after start, then every 6 hours.
        _timer = new Timer(_ => _ui.TryEnqueue(() => _ = AutoRunAsync()), null, TimeSpan.FromMinutes(3), TimeSpan.FromHours(6));
    }

    public event Action? Changed;
    /// Raised on the UI thread for a notification (title, text).
    public event Action<string, string>? Notice;

    public IReadOnlyList<CleanItem> Items { get; }

    // MARK: Leftovers of removed programs

    public IReadOnlyList<Leftover> LeftoverList { get; private set; } = [];
    public string? LeftoverStatus { get; private set; }
    public bool LeftoversScanned { get; private set; }

    public async Task ScanLeftoversAsync()
    {
        if (Busy is not null) return;
        Set(() => { Busy = "Looking for leftovers…"; LeftoverStatus = null; });
        try
        {
            var found = await Task.Run(Leftovers.Scan);
            Set(() =>
            {
                LeftoverList = found;
                LeftoversScanned = true;
                LeftoverStatus = found.Count == 0 ? "No leftovers found." : null;
            });
        }
        catch (Exception ex) { Set(() => LeftoverStatus = ex.Message); }
        finally { Set(() => Busy = null); }
    }

    public async Task RecycleLeftoversAsync(IReadOnlyCollection<string> paths)
    {
        var chosen = LeftoverList.Where(l => paths.Contains(l.Path)).ToList();
        if (Busy is not null || chosen.Count == 0) return;
        Set(() => Busy = chosen.Any(c => c.NeedsAdmin) ? "Moving to the Recycle Bin… (accept the Windows prompt)" : "Moving to the Recycle Bin…");
        try
        {
            var (deleted, failed) = await Leftovers.RecycleAsync(chosen);
            var freed = chosen.Where(c => !Directory.Exists(c.Path)).Sum(c => c.Size);
            Set(() =>
            {
                LeftoverList = LeftoverList.Where(l => Directory.Exists(l.Path)).ToList();
                LeftoverStatus = $"Moved {deleted} folder{(deleted == 1 ? "" : "s")} ({Size(freed)}) to the Recycle Bin."
                    + (failed.Count > 0 ? $" Couldn't move: {string.Join(", ", failed)} (in use or protected)." : "")
                    + " Empty the Recycle Bin to free the space, or restore from it if something was still needed.";
            });
        }
        finally { Set(() => Busy = null); }
    }
    public string? Busy { get; private set; }
    public string? Result { get; private set; }
    public DateTime? ScannedAt { get; private set; }
    public int AutoDays => _state.AutoDays;
    public DateTime? LastRun => _state.LastRun;
    public DateTime? LastRestorePoint => _state.LastRestorePoint;
    public long FreedTotal => _state.FreedTotal;
    public IReadOnlyCollection<string> Selected =>
        _state.Selected ?? Items.Where(i => i.Safe).Select(i => i.Id).ToList();

    public void SetAutoDays(int days)
    {
        _state.AutoDays = days is 7 or 14 or 30 ? days : 0;
        Save();
        Set(() => { });
    }

    public void SetSelected(IEnumerable<string> ids)
    {
        _state.Selected = ids.Where(id => Items.Any(i => i.Id == id)).Distinct().ToList();
        Save();
        Set(() => { });
    }

    // MARK: Items

    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static readonly TimeSpan Now0 = TimeSpan.Zero, Day = TimeSpan.FromHours(24);

    private static readonly string[] ChromiumCaches =
        ["Cache", "Code Cache", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache",
         @"Service Worker\CacheStorage", @"Service Worker\ScriptCache"];

    private static readonly string[] ChromiumShared = ["ShaderCache", "GrShaderCache", "GraphiteDawnCache"];

    /// Profile folders of a Chromium browser: Default, Profile 1, Guest Profile…
    private static IEnumerable<CleanTarget> Chromium(string userData, string? cacheRoot = null)
    {
        if (!Directory.Exists(userData)) yield break;
        foreach (var dir in ChromiumShared) yield return new(Path.Combine(userData, dir), Now0);
        var profiles = SafeDirs(userData)
            .Where(d => Path.GetFileName(d) is "Default" or "Guest Profile" || Path.GetFileName(d).StartsWith("Profile "))
            .ToList();
        if (profiles.Count == 0) profiles.Add(userData);  // Opera keeps one profile in the root
        foreach (var profile in profiles)
            foreach (var cache in ChromiumCaches)
            {
                yield return new(Path.Combine(profile, cache), Now0);
                if (cacheRoot is not null) yield return new(Path.Combine(cacheRoot, cache), Now0);
            }
    }

    private static List<CleanItem> BuildItems()
    {
        var items = new List<CleanItem>
        {
            new()
            {
                Id = "temp", Name = "Temporary files", Safe = true,
                Description = "Your temp folder, and Windows' temp folder where allowed. Files from the last 24 hours stay (installers may still use them).",
                Targets = () => [new(Path.GetTempPath(), Day), new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), Day)],
            },
            new()
            {
                Id = "crash", Name = "Crash dumps and error reports", Safe = true,
                Description = "Saved app crash dumps and Windows Error Reporting files.",
                Targets = () =>
                [
                    new(Path.Combine(Local, "CrashDumps"), Now0),
                    new(Path.Combine(Local, @"Microsoft\Windows\WER\ReportArchive"), Now0),
                    new(Path.Combine(Local, @"Microsoft\Windows\WER\ReportQueue"), Now0),
                ],
            },
        };

        (string Id, string Name, string UserData, string? CacheRoot, string Process)[] browsers =
        [
            ("chrome", "Google Chrome", Path.Combine(Local, @"Google\Chrome\User Data"), null, "chrome"),
            ("edge", "Microsoft Edge", Path.Combine(Local, @"Microsoft\Edge\User Data"), null, "msedge"),
            ("brave", "Brave", Path.Combine(Local, @"BraveSoftware\Brave-Browser\User Data"), null, "brave"),
            ("vivaldi", "Vivaldi", Path.Combine(Local, @"Vivaldi\User Data"), null, "vivaldi"),
            ("opera", "Opera", Path.Combine(Roaming, @"Opera Software\Opera Stable"), Path.Combine(Local, @"Opera Software\Opera Stable"), "opera"),
            ("operagx", "Opera GX", Path.Combine(Roaming, @"Opera Software\Opera GX Stable"), Path.Combine(Local, @"Opera Software\Opera GX Stable"), "opera"),
        ];
        foreach (var b in browsers)
        {
            if (!Directory.Exists(b.UserData)) continue;
            items.Add(new()
            {
                Id = "browser-" + b.Id, Name = $"{b.Name} cache", Safe = true, BlockedBy = [b.Process],
                Description = "Cached pages, images and scripts. Cookies, logins, history and tabs stay.",
                Targets = () => Chromium(b.UserData, b.CacheRoot),
            });
        }

        var firefox = Path.Combine(Local, @"Mozilla\Firefox\Profiles");
        if (Directory.Exists(firefox))
            items.Add(new()
            {
                Id = "browser-firefox", Name = "Firefox cache", Safe = true, BlockedBy = ["firefox"],
                Description = "Cached pages, images and scripts. Cookies, logins, history and tabs stay.",
                Targets = () => SafeDirs(firefox).SelectMany(p => new CleanTarget[]
                    { new(Path.Combine(p, "cache2"), Now0), new(Path.Combine(p, "startupCache"), Now0), new(Path.Combine(p, "thumbnails"), Now0) }),
            });

        var discord = new[] { "discord", "discordptb", "discordcanary" }.Select(d => Path.Combine(Roaming, d)).Where(Directory.Exists).ToList();
        if (discord.Count > 0)
            items.Add(new()
            {
                Id = "discord", Name = "Discord cache", Safe = true, BlockedBy = ["Discord", "DiscordPTB", "DiscordCanary"],
                Description = "Cached images and media. Your login and settings stay.",
                Targets = () => discord.SelectMany(d => new CleanTarget[]
                    { new(Path.Combine(d, "Cache"), Now0), new(Path.Combine(d, "Code Cache"), Now0), new(Path.Combine(d, "GPUCache"), Now0) }),
            });

        items.Add(new()
        {
            Id = "shaders", Name = "Shader caches (DirectX, NVIDIA)", Safe = false,
            Description = "Compiled game shaders.",
            Note = "Games rebuild them on the next launch, so the first minutes can stutter. Useful after a driver update or when a game glitches.",
            Targets = () =>
            [
                new(Path.Combine(Local, "D3DSCache"), Now0),
                new(Path.Combine(Local, @"NVIDIA\DXCache"), Now0),
                new(Path.Combine(Local, @"NVIDIA\GLCache"), Now0),
                new(Path.Combine(Local + "Low", @"NVIDIA\PerDriverVersion\DXCache"), Now0),
            ],
        });

        items.Add(new()
        {
            Id = "dns", Name = "DNS cache", Safe = true, HasSize = false,
            Description = "Forgets cached website addresses (ipconfig /flushdns). Helps when a site or game server won't load.",
        });

        items.Add(new()
        {
            Id = "recycle", Name = "Recycle Bin", Safe = false,
            Description = "Empties the Recycle Bin on every drive.",
            Note = "Can't be undone. Never part of automatic cleaning.",
        });
        return items;
    }

    // MARK: Scan

    public async Task ScanAsync()
    {
        if (Busy is not null) return;
        Set(() => { Busy = "Scanning…"; Result = null; });
        try
        {
            var running = RunningNames();
            await Task.Run(() =>
            {
                foreach (var item in Items)
                {
                    item.Blocked = Blocker(item, running);
                    if (item.Id == "recycle")
                    {
                        var (size, count) = RecycleBin();
                        item.Size = size;
                        item.Files = (int)Math.Min(count, int.MaxValue);
                        continue;
                    }
                    long total = 0;
                    var files = 0;
                    foreach (var t in item.Targets())
                        foreach (var f in Files(t))
                        {
                            try { total += f.Length; files++; } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
                        }
                    item.Size = total;
                    item.Files = files;
                }
            });
            Set(() => ScannedAt = DateTime.Now);
        }
        catch (Exception ex) { Set(() => Result = $"Scan failed: {ex.Message}"); }
        finally { Set(() => Busy = null); }
    }

    // MARK: Clean

    public async Task CleanAsync(IReadOnlyCollection<string> ids, bool automatic = false)
    {
        if (Busy is not null || ids.Count == 0) return;
        Set(() => { Busy = "Cleaning…"; Result = null; });
        long freed = 0;
        var notes = new List<string>();
        try
        {
            var running = RunningNames();
            await Task.Run(() =>
            {
                foreach (var item in Items.Where(i => ids.Contains(i.Id)))
                {
                    if (automatic && !item.Safe) continue;
                    if (Blocker(item, running) is { } blocked) { notes.Add(blocked); continue; }
                    switch (item.Id)
                    {
                        case "dns":
                            if (!Run("ipconfig.exe", "/flushdns")) notes.Add("Couldn't flush the DNS cache.");
                            break;
                        case "recycle":
                            var (size, _) = RecycleBin();
                            if (SHEmptyRecycleBin(IntPtr.Zero, null, 0x7 /* no confirmation, progress or sound */) == 0) freed += size;
                            break;
                        default:
                            foreach (var t in item.Targets()) freed += Clean(t);
                            break;
                    }
                }
            });
        }
        catch (Exception ex) { notes.Add(ex.Message); }

        _state.LastRun = DateTime.Now;
        _state.FreedTotal += freed;
        Save();
        var result = $"Freed {Size(freed)}." + (notes.Count > 0 ? " " + string.Join(" ", notes.Distinct()) : "");
        Log.Info("maintenance", (automatic ? "Automatic cleaning: " : "Cleaning: ") + result);
        Set(() => { Result = result; Busy = null; });
        if (automatic && freed > 0) Notice?.Invoke("Grim maintenance", $"Automatic cleaning freed {Size(freed)}.");
        await ScanAsync();
    }

    private async Task AutoRunAsync()
    {
        if (_state.AutoDays <= 0 || Busy is not null || _isGaming()) return;
        if (_state.LastRun is { } last && DateTime.Now - last < TimeSpan.FromDays(_state.AutoDays)) return;
        var ids = Selected.Where(id => Items.FirstOrDefault(i => i.Id == id)?.Safe == true).ToList();
        await CleanAsync(ids, automatic: true);
    }

    /// Deletes the files in a folder (older than MinAge), then the folders left empty. Never follows links.
    private static long Clean(CleanTarget target)
    {
        long freed = 0;
        foreach (var f in Files(target))
        {
            try
            {
                var size = f.Length;
                if (f.IsReadOnly) f.IsReadOnly = false;
                f.Delete();
                freed += size;
            }
            catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }                                  // in use or not allowed: leave it
        }
        try
        {
            var dirs = Directory.EnumerateDirectories(target.Folder, "*", Options(true))
                .OrderByDescending(d => d.Length).ToList();
            foreach (var d in dirs)
                try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        return freed;
    }

    private static IEnumerable<FileInfo> Files(CleanTarget target)
    {
        if (!Directory.Exists(target.Folder)) yield break;
        var cutoff = DateTime.Now - target.MinAge;
        IEnumerable<string> paths;
        try { paths = Directory.EnumerateFiles(target.Folder, target.Pattern, Options(true)); }
        catch { yield break; }
        using var e = paths.GetEnumerator();
        while (true)
        {
            FileInfo? file = null;
            try
            {
                if (!e.MoveNext()) yield break;
                file = new FileInfo(e.Current);
                if (target.MinAge > TimeSpan.Zero && file.LastWriteTime > cutoff) file = null;
            }
            catch { yield break; }
            if (file is not null) yield return file;
        }
    }

    private static EnumerationOptions Options(bool recurse) => new()
    {
        RecurseSubdirectories = recurse,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,     // never follow junctions or symlinks
        ReturnSpecialDirectories = false,
    };

    private static IEnumerable<string> SafeDirs(string folder)
    {
        try { return Directory.EnumerateDirectories(folder, "*", Options(false)).ToList(); }
        catch { return []; }
    }

    private static HashSet<string> RunningNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcesses())
            using (p)
                try { if (p.SessionId == session) names.Add(p.ProcessName); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        return names;
    }

    private static string? Blocker(CleanItem item, HashSet<string> running) =>
        item.BlockedBy.FirstOrDefault(running.Contains) is { } _
            ? $"Close {item.Name.Replace(" cache", "")} to clean its cache."
            : null;

    // MARK: Restore point

    /// Creates a restore point of C: through an elevated PowerShell (Windows asks for permission).
    /// Windows normally allows one restore point per 24 h; that limit is lifted for this one point and put back.
    public async Task CreateRestorePointAsync()
    {
        if (Busy is not null) return;
        Set(() => { Busy = "Creating a restore point… (accept the Windows prompt)"; Result = null; });
        // A plain script file next to Grim.exe (Scripts\CreateRestorePoint.ps1), so anyone can read what runs as admin.
        var script = Path.Combine(AppContext.BaseDirectory, "Scripts", "CreateRestorePoint.ps1");
        if (!File.Exists(script))
        {
            Set(() => { Result = "The restore-point script is missing from Grim's folder. Reinstall or rebuild Grim."; Busy = null; });
            return;
        }
        string result;
        try
        {
            var code = await Task.Run(() =>
            {
                using var p = Process.Start(new ProcessStartInfo("powershell.exe",
                    $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\"")
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                });
                if (p is null) return -1;
                p.WaitForExit(TimeSpan.FromMinutes(5));
                return p.HasExited ? p.ExitCode : -1;
            });
            result = code switch
            {
                0 => "Restore point created.",
                2 => "System Protection is off for drive C:. Turn it on in System Protection, then try again.",
                _ => "Couldn't create the restore point. Check that System Protection is on for drive C:.",
            };
            if (code == 0)
            {
                _state.LastRestorePoint = DateTime.Now;
                Save();
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { result = "Cancelled."; }
        catch (Exception ex) { result = ex.Message; }
        Log.Info("maintenance", $"Restore point: {result}");
        Set(() => { Result = result; Busy = null; });
    }

    // MARK: Windows tools

    public static void OpenTool(string name)
    {
        var (file, args) = name switch
        {
            "restore" => ("rstrui.exe", ""),
            "protection" => ("SystemPropertiesProtection.exe", ""),
            "diskcleanup" => ("cleanmgr.exe", "/d C:"),
            "storage" => ("ms-settings:storagesense", ""),
            "update" => ("ms-settings:windowsupdate", ""),
            "optimize" => ("dfrgui.exe", ""),
            "startup" => ("ms-settings:startupapps", ""),
            _ => ("", ""),
        };
        if (file.Length == 0) return;
        Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
    }

    // MARK: Helpers

    private static (long Size, long Count) RecycleBin()
    {
        var info = new ShQueryRbInfo { Size = Marshal.SizeOf<ShQueryRbInfo>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? (info.TotalSize, info.Items) : (0, 0);
    }

    private static bool Run(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args) { CreateNoWindow = true, UseShellExecute = false });
            if (p is null) return false;
            p.WaitForExit(10000);
            return p.HasExited && p.ExitCode == 0;
        }
        catch { return false; }
    }

    public static string Size(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB"
        : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0} MB"
        : $"{bytes / 1024.0:0} KB";

    private void Set(Action change)
    {
        void Apply() { change(); Changed?.Invoke(); }
        if (_ui.HasThreadAccess) Apply();
        else _ui.TryEnqueue(Apply);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(_state));
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    [StructLayout(LayoutKind.Sequential)]                // natural (8-byte) packing on x64/ARM64
    private struct ShQueryRbInfo { public int Size; public long TotalSize; public long Items; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? rootPath, ref ShQueryRbInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);
}
