using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Drop;

/// A folder that looks like it belonged to a program that's no longer installed.
public sealed class Leftover
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public required string Where { get; init; }       // "AppData › Roaming", "Program Files"…
    public long Size { get; set; }
    public DateTime LastUsed { get; set; }
    public bool NeedsAdmin { get; init; }
}

/// Finds leftovers of uninstalled programs: top-level folders in AppData, ProgramData and Program Files whose name
/// matches no installed program or publisher, that no running app uses and that haven't changed for 30 days.
/// Grim can't be sure what a folder is, so nothing is ticked by default and deleting sends it to the Recycle Bin.
public static class Leftovers
{
    private static readonly HashSet<string> NeverFlag = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Packages", "Temp", "Programs", "Comms", "ConnectedDevicesPlatform", "D3DSCache",
        "CrashDumps", "Grim", "Drop", "PackageManagement", "NuGet", "dotnet", ".NET", "Common Files", "WindowsApps",
        "ModifiableWindowsApps", "Windows Defender", "Windows Defender Advanced Threat Protection", "Windows Mail",
        "Windows Media Player", "Windows NT", "Windows Photo Viewer", "Windows Portable Devices", "Windows Security",
        "Windows Sidebar", "WindowsPowerShell", "Internet Explorer", "Reference Assemblies", "MSBuild", "IIS",
        "IIS Express", "Package Cache", "ssh", "regid.1991-06.com.microsoft", "USOShared", "USOPrivate", "Application Data",
        "Desktop", "Documents", "Start Menu", "Templates", "Favorites", "History", "SoftwareDistribution", "Intel",
        "NVIDIA", "NVIDIA Corporation", "AMD", "Realtek", "Package", "Publishers", "Adobe", "Mozilla", "Google",
        "Apple", "Apple Computer", "Sun", "Oracle", "Java", "WinRAR", "7-Zip", "Uninstall Information", "Installer",
        "VirtualStore", "PeerDistRepub", "DiagnosticsHub", "Comms", "speech", "IsolatedStorage", "fontconfig",
        "npm", "npm-cache", "pip", "Python", "nvm", "pnpm", "yarn", "Yarn", "node-gyp", "JetBrains", "GitHubDesktop",
        "SquirrelTemp", "CEF", "cache", "Cache", "Logs", "Local Settings", "Steam", "Epic", "EpicGamesLauncher",
        "Battle.net", "Blizzard Entertainment", "Riot Games", "Rockstar Games", "Ubisoft", "Electronic Arts", "EA Games",
        "My Games", "Saved Games", "Unity", "UnrealEngine", "CrashReportClient", "Kopia", "Tailscale", "Sunshine",
    };

    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "inc", "ltd", "llc", "corp", "corporation", "software", "for", "and", "windows", "x64", "x86", "64bit",
        "32bit", "version", "update", "edition", "app", "application", "technologies", "limited", "gmbh", "co", "company",
    };

    public static List<Leftover> Scan()
    {
        var installed = InstalledNames(out var installPaths);
        var running = RunningFolders();
        var cutoff = DateTime.Now.AddDays(-30);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var places = new List<(string Root, string Where, bool Admin)>
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppData › Roaming", false),
            (local, "AppData › Local", false),
            (local + "Low", "AppData › LocalLow", false),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ProgramData", true),
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Program Files", true),
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Program Files (x86)", true),
        };

        var result = new List<Leftover>();
        foreach (var (root, where, admin) in places.Where(p => Directory.Exists(p.Root)).DistinctBy(p => p.Root))
        {
            foreach (var dir in SafeDirs(root))
            {
                var name = System.IO.Path.GetFileName(dir);
                if (NeverFlag.Contains(name) || name.StartsWith('.') || name.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) || name.StartsWith('{')) continue;
                if (Matches(name, installed)) continue;
                if (installPaths.Any(p => p.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)
                                       || string.Equals(p, dir, StringComparison.OrdinalIgnoreCase))) continue;
                if (running.Any(r => r.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase))) continue;

                var (size, newest) = Measure(dir);
                if (newest > cutoff) continue;                       // used lately: probably still in use
                if (size < 64 * 1024) continue;                      // too small to matter
                result.Add(new Leftover { Path = dir, Name = name, Where = where, Size = size, LastUsed = newest, NeedsAdmin = admin });
            }
        }
        return result.OrderByDescending(l => l.Size).ToList();
    }

    /// Sends the folders to the Recycle Bin. Folders in ProgramData / Program Files need administrator rights:
    /// those go through Scripts\RecycleFolders.ps1 after Windows asks. Returns (deleted, failed).
    public static async Task<(int Deleted, List<string> Failed)> RecycleAsync(IReadOnlyList<Leftover> items)
    {
        var failed = new List<string>();
        var deleted = 0;
        foreach (var item in items.Where(i => !i.NeedsAdmin))
            if (await Task.Run(() => Recycle(item.Path))) deleted++; else failed.Add(item.Name);

        var admin = items.Where(i => i.NeedsAdmin).ToList();
        if (admin.Count > 0)
        {
            var script = System.IO.Path.Combine(AppContext.BaseDirectory, "Scripts", "RecycleFolders.ps1");
            var list = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"grim-recycle-{Guid.NewGuid():N}.txt");
            await File.WriteAllLinesAsync(list, admin.Select(a => a.Path), Encoding.UTF8);
            try
            {
                var code = await Task.Run(() =>
                {
                    using var p = Process.Start(new ProcessStartInfo("powershell.exe",
                        $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\" -ListFile \"{list}\"")
                    { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                    if (p is null) return -1;
                    p.WaitForExit(TimeSpan.FromMinutes(5));
                    return p.HasExited ? p.ExitCode : -1;
                });
                foreach (var a in admin)
                    if (!Directory.Exists(a.Path)) deleted++; else failed.Add(a.Name);
                if (code != 0) Log.Warn("leftovers", $"Recycle script exit code {code}");
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                failed.AddRange(admin.Select(a => a.Name + " (cancelled)"));
            }
            finally { try { File.Delete(list); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); } }
        }
        Log.Info("leftovers", $"Moved {deleted} folder(s) to the Recycle Bin" + (failed.Count > 0 ? $"; failed: {string.Join(", ", failed)}" : ""));
        return (deleted, failed);
    }

    // MARK: Installed programs

    private static List<string> InstalledNames(out List<string> installPaths)
    {
        var names = new List<string>();
        var paths = new List<string>();
        var views = new[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        };
        foreach (var (root, path) in views)
        {
            try
            {
                using var key = root.OpenSubKey(path);
                if (key is null) continue;
                foreach (var sub in key.GetSubKeyNames())
                {
                    using var app = key.OpenSubKey(sub);
                    if (app is null) continue;
                    foreach (var field in new[] { "DisplayName", "Publisher" })
                        if (app.GetValue(field) is string s && s.Length > 1) names.Add(s);
                    names.Add(sub);
                    foreach (var field in new[] { "InstallLocation", "DisplayIcon", "UninstallString" })
                        if (app.GetValue(field) is string s && ExtractPath(s) is { } p) paths.Add(p);
                }
            }
            catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        }
        // Store / MSIX apps keep data under their package names; their families count as installed too.
        try
        {
            var packages = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
            names.AddRange(SafeDirs(packages).Select(d => System.IO.Path.GetFileName(d))
                .Select(n => n.Split('_')[0].Split('.').Last()));
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        installPaths = paths.Where(p => p.Length > 3).Select(p => System.IO.Path.TrimEndingDirectorySeparator(p)).Distinct().ToList();
        return names;
    }

    private static string? ExtractPath(string value)
    {
        var v = Environment.ExpandEnvironmentVariables(value.Trim());
        var m = Regex.Match(v, "^\"([^\"]+)\"");
        var path = m.Success ? m.Groups[1].Value : v.Split(',')[0];
        var exe = path.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) path = path[..(exe + 4)];
        try
        {
            if (Directory.Exists(path)) return path;
            return System.IO.Path.GetDirectoryName(path);
        }
        catch { return null; }
    }

    /// True when the folder name looks like an installed program or publisher ("obs-studio" ~ "OBS Studio").
    private static bool Matches(string folder, List<string> installed)
    {
        var f = Norm(folder);
        if (f.Length < 3) return true;                                      // too short to judge: leave it
        foreach (var name in installed)
        {
            var n = Norm(name);
            if (n.Length < 3) continue;
            if (n.Contains(f) || (f.Contains(n) && n.Length >= 4)) return true;
            foreach (var word in Regex.Split(name, @"[^\p{L}\p{N}]+"))
                if (word.Length >= 4 && !Stop.Contains(word) && f.Contains(Norm(word))) return true;
        }
        return false;
    }

    private static string Norm(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static List<string> RunningFolders()
    {
        var list = new List<string>();
        foreach (var p in Process.GetProcesses())
            using (p)
                try { if (ProcessPaths.ImagePath(p.Id) is { } f) list.Add(f); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }   // no process is opened (MainModule reads its memory)
        return list;
    }

    private static (long Size, DateTime Newest) Measure(string dir)
    {
        long size = 0;
        var newest = Directory.GetLastWriteTime(dir);
        var count = 0;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions
                     { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                size += f.Length;
                if (f.LastWriteTime > newest) newest = f.LastWriteTime;
                if (++count > 20000) break;                                   // big enough to show; stop counting
            }
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        return (size, newest);
    }

    private static IEnumerable<string> SafeDirs(string folder)
    {
        try
        {
            return Directory.EnumerateDirectories(folder, "*", new EnumerationOptions
                { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System }).ToList();
        }
        catch { return []; }
    }

    // MARK: Recycle Bin

    private static bool Recycle(string path)
    {
        var op = new ShFileOp
        {
            Func = 3,                                             // FO_DELETE
            From = path + "\0\0",
            Flags = 0x40 | 0x10 | 0x400 | 0x4,                    // ALLOWUNDO | NOCONFIRMATION | NOERRORUI | SILENT
        };
        return SHFileOperation(ref op) == 0 && !op.Aborted && !Directory.Exists(path);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOp
    {
        public IntPtr Hwnd;
        public uint Func;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref ShFileOp op);
}
