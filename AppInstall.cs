using System.Diagnostics;
using System.Reflection;
using Microsoft.Win32;

namespace Drop;

/// One place for Grim.exe: %LOCALAPPDATA%\Programs\Grim. Without it every download was its own Grim: "start with Windows",
/// a pinned icon or a shortcut kept opening the file it was made for, so Grim seemed to go back to an old version.
/// A release Grim.exe opened from anywhere else puts itself there when it's newer, or hands over to the newer one there.
/// Builds made on this PC (Visual Studio, a folder build, a local publish) don't take part and never replace the installed one.
public static class AppInstall
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string QuitEvent = @"Local\Grim.Drop.Quit";

    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Grim");
    public static string Exe { get; } = Path.Combine(Folder, "Grim.exe");

    /// Built by the Release workflow (-p:GrimRelease=true) as the one-file Grim.exe.
    public static bool IsRelease { get; } = Updater.CanSelfUpdate
        && Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().Any(a => a is { Key: "GrimRelease", Value: "true" });

    public static bool IsInstalled { get; } = IsRelease && Same(Environment.ProcessPath, Exe);

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // MARK: At start, before the window

    /// True when another Grim.exe was started in place of this one, so this one should end.
    public static bool HandOver(string[] args)
    {
        if (!IsRelease || Environment.ProcessPath is not { } me) return false;
        try
        {
            if (!IsInstalled)
            {
                // Left next to it by an update of Grim 2.5 or older.
                var leftover = Path.Combine(Path.GetDirectoryName(me)!, "Grim.old.exe");
                if (VersionOf(leftover) is not null) try { File.Delete(leftover); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
                var mine = VersionOf(me);
                var installed = VersionOf(Exe);
                if (mine is null) return false;
                if (installed is null || mine > installed)
                {
                    CloseOlder(mine);
                    Install(me);
                    Log.Info("install", $"Grim {mine} is now in {Folder}{(installed is null ? "" : $" (was {installed})")}");
                }
                else Log.Info("install", $"{me} is Grim {mine}; opening the installed {installed}");
                Start(Exe, args);
                return true;
            }
            if (Updater.ApplyDownloaded()) { Start(Exe, args); return true; }
            CloseOlder(VersionOf(me)!);
        }
        catch (Exception ex) { Log.Error("install", "Grim runs from where it is", ex); }
        return false;
    }

    private static void Start(string exe, string[] args)
    {
        var tray = args.Contains("--tray") ? " --tray" : "";
        Process.Start(new ProcessStartInfo(exe, $"--after-update {Environment.ProcessId}{tray}") { UseShellExecute = false });
    }

    private static void Install(string source)
    {
        Directory.CreateDirectory(Folder);
        var fresh = Path.Combine(Folder, "Grim.new.exe");
        File.Copy(source, fresh, overwrite: true);
        Swap(fresh);
    }

    /// Puts `fresh` in the place of the installed exe. A running exe can be renamed but not overwritten, so the old one moves aside.
    public static void Swap(string fresh, string? target = null)
    {
        target ??= Exe;
        var old = Path.Combine(Path.GetDirectoryName(target)!, "Grim.old.exe");
        if (File.Exists(old))
            try { File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A Grim from before the last update still runs from it. It can be renamed; CleanUpAfterUpdate removes it later.
                Move(old, Path.Combine(Path.GetDirectoryName(target)!, $"Grim.old-{Guid.NewGuid():N}.exe"));
            }
        var had = File.Exists(target);
        if (had) Move(target, old);
        try { Move(fresh, target); }
        catch { if (had) Move(old, target); throw; }
    }

    /// Moves a file. A virus scanner or a Grim that is just closing can hold it for a moment, so that is waited out, for up to 10 seconds.
    private static void Move(string from, string to)
    {
        for (var tries = 0; ; tries++)
            try { File.Move(from, to); return; }
            catch (IOException ex) when (tries < 40 && (ex.HResult & 0xFFFF) is (32 or 33))     // in use, or locked
            {
                if (tries == 0) Log.Info("install", $"Waiting for {Path.GetFileName(from)}, another program is using it");
                Thread.Sleep(250);
            }
    }

    /// Ends a running Grim that is older than `mine`; otherwise opening the new file would only show the old one's window.
    private static void CloseOlder(Version mine)
    {
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var process in Process.GetProcesses())
            using (process)
                try
                {
                    if (process.Id == Environment.ProcessId || process.SessionId != session
                        || !process.ProcessName.StartsWith("Grim", StringComparison.OrdinalIgnoreCase)) continue;
                    if (process.MainModule?.FileName is not { } path || VersionOf(path) is not { } version || version >= mine) continue;
                    Log.Info("install", $"Closing the older Grim {version} ({path})");
                    // Grim 2.6 and newer quits by itself when asked; older ones can only be ended.
                    var asked = false;
                    if (EventWaitHandle.TryOpenExisting(QuitEvent, out var quit)) using (quit) asked = quit.Set();
                    if (!asked || !process.WaitForExit(10_000)) { process.Kill(); process.WaitForExit(5_000); }
                }
                catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }             // another user's, or already gone
    }

    /// After an update: the Grim that was replaced gets time to close, and is ended when it hangs. It can't be left to CloseOlder: its file
    /// was renamed while it ran, so its path now leads to the new version. As long as it runs, every new Grim would only try to show its window.
    public static void WaitForOld(int pid)
    {
        try
        {
            using var old = Process.GetProcessById(pid);
            if (!old.ProcessName.StartsWith("Grim", StringComparison.OrdinalIgnoreCase) || old.WaitForExit(15_000)) return;
            Log.Warn("install", "The old Grim didn't close by itself, so it was ended");
            old.Kill();
            old.WaitForExit(5_000);
        }
        catch (ArgumentException) { }                                              // already gone
        catch (Exception ex) { Log.Warn("install", $"The old Grim couldn't be ended: {ex.Message}"); }
    }

    /// Calls `quit` when a newer Grim asks this one to close.
    public static void OnQuitRequest(Action quit)
    {
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEvent);
        ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => quit(), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    /// The version of a Grim.exe, or null when the file isn't one (Grim PC Health and other programs have their own names inside).
    public static Version? VersionOf(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!Same(info.OriginalFilename, "Grim.dll") && !Same(info.InternalName, "Grim.dll")) return null;
            return Version.TryParse((info.ProductVersion ?? "").Split('+', '-')[0], out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
        }
        catch { return null; }
    }

    // MARK: What opens Grim

    /// Points "start with Windows" and the shortcuts to the installed exe. Runs in the background after start.
    public static void RepairLinks()
    {
        if (!IsInstalled) return;
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (run?.GetValue("Grim") is string entry && !entry.StartsWith($"\"{Exe}\"", StringComparison.OrdinalIgnoreCase))
            {
                Log.Info("install", $"Start with Windows opened {entry}; now it opens the installed Grim");
                run.SetValue("Grim", $"\"{Exe}\" --tray");
            }
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }

        try
        {
            if (Type.GetTypeFromProgID("WScript.Shell") is not { } type || Activator.CreateInstance(type) is not { } shellObject) return;
            dynamic shell = shellObject;
            string Known(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
            var menu = Path.Combine(Known(Environment.SpecialFolder.Programs), "Grim.lnk");
            string[] folders =
            [
                Known(Environment.SpecialFolder.DesktopDirectory), Known(Environment.SpecialFolder.Programs), Known(Environment.SpecialFolder.Startup),
                Path.Combine(Known(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"),
            ];
            foreach (var link in folders.Where(Directory.Exists).Distinct().SelectMany(f => Directory.EnumerateFiles(f, "*.lnk")))
                try
                {
                    dynamic shortcut = shell.CreateShortcut(link);
                    string target = shortcut.TargetPath ?? "";
                    // Only shortcuts that open a one-file Grim somewhere else; a folder build keeps its own (its Grim.dll is next to it).
                    if (Same(target, Exe) || VersionOf(target) is null || File.Exists(Path.Combine(Path.GetDirectoryName(target)!, "Grim.dll"))) continue;
                    shortcut.TargetPath = Exe;
                    shortcut.WorkingDirectory = Folder;
                    shortcut.IconLocation = $"{Exe},0";
                    shortcut.Save();
                    Log.Info("install", $"The shortcut {Path.GetFileName(link)} opened {target}; now it opens the installed Grim");
                }
                catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
            if (!File.Exists(menu))
            {
                dynamic shortcut = shell.CreateShortcut(menu);
                shortcut.TargetPath = Exe;
                shortcut.WorkingDirectory = Folder;
                shortcut.Save();
            }
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }
}
