using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace Drop;

/// Keeps chosen programs off the internet with Windows Firewall's own rules, so a block holds when Grim is closed.
/// The list is read from the firewall itself (no permission needed), so blocks made by another tool or script show up too.
/// Changes go through Scripts\BlockInternet.ps1 after Windows asks. Knows nothing about WinUI: tests\netblock runs this file.
public sealed class NetBlock(Action<Action> ui)
{
    private const string Firewall = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy";
    private const int MostPrograms = 300;

    /// A firewall rule that blocks a program completely. Folder: the folder it was blocked with, if any.
    private sealed record Rule(string Id, string App, bool Out, bool Grim, string? Folder);

    /// A row on the page: one program, or a folder with the programs in it.
    public sealed record Blocked(string Path, string Name, int Programs, bool Folder, bool Grim);

    public event Action? Changed;
    public string? Busy { get; private set; }
    public string? Result { get; private set; }
    public bool Failed { get; private set; }

    // ---- what's blocked ------------------------------------------------------------------------------------

    public static IReadOnlyList<Blocked> List() => Rules().Where(r => r.Out)
        .GroupBy(r => r.Folder ?? r.App, StringComparer.OrdinalIgnoreCase)
        .Select(g => new Blocked(g.Key, Path.GetFileName(g.Key.TrimEnd('\\')),
            g.Select(r => r.App).Distinct(StringComparer.OrdinalIgnoreCase).Count(), g.First().Folder is not null, g.All(r => r.Grim)))
        .OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// Windows Firewall is off for some kind of network, so blocks don't work there.
    public static bool FirewallOff() => new[] { "StandardProfile", "PublicProfile" }.Any(profile =>
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"{Firewall}\{profile}");
        return key?.GetValue("EnableFirewall") is 0;
    });

    private static List<Rule> Rules()
    {
        var rules = new List<Rule>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"{Firewall}\FirewallRules");
            foreach (var id in key?.GetValueNames() ?? [])
                if (key!.GetValue(id) is string text && Parse(id, text) is { } rule) rules.Add(rule);
        }
        catch (Exception ex) { Log.Quiet(ex); }
        return rules;
    }

    /// "v2.31|Action=Block|Active=TRUE|Dir=Out|App=C:\x.exe|Name=…|". Null unless it blocks the whole program: a rule for
    /// one port, address, service or kind of network is something else, and not Grim's to show or remove.
    private static Rule? Parse(string id, string text)
    {
        string? app = null, folder = null;
        bool block = false, active = false, grim = false, way = false, output = false;
        var profiles = 0;
        foreach (var part in text.Split('|', StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var cut = part.IndexOf('=');
            if (cut < 0) continue;
            var value = part[(cut + 1)..];
            switch (part[..cut])
            {
                case "Action": block = value == "Block"; break;
                case "Active": active = value == "TRUE"; break;
                case "Dir": way = true; output = value == "Out"; break;
                case "App": app = Environment.ExpandEnvironmentVariables(value); break;
                case "Desc": folder = value; break;
                case "EmbedCtxt": grim = value == "Grim"; break;
                case "Profile": profiles++; break;
                case "Name" or "Edge": break;
                default: return null;
            }
        }
        if (!block || !active || !way || profiles is 1 or 2 || app is null || !Path.IsPathFullyQualified(app)) return null;
        return new Rule(id, app, output, grim, grim && folder is not null && Path.IsPathFullyQualified(folder) ? folder : null);
    }

    // ---- changes -------------------------------------------------------------------------------------------

    /// Blocks a program, or every program in a folder and the folders inside it.
    public async Task BlockAsync(string path)
    {
        if (Busy is not null) return;
        path = Path.GetFullPath(path);
        var name = Path.GetFileName(path.TrimEnd('\\'));
        var isFolder = Directory.Exists(path);
        Set(isFolder ? $"Looking for programs in {name}…" : "Blocking… (accept the Windows prompt)");
        try
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (Inside(path, windows) || isFolder && Inside(windows, path))
            {
                Done("Windows' own programs can't be blocked here: Windows needs them to work.", failed: true);
                return;
            }
            List<string> programs = isFolder ? await Task.Run(() => Programs(path)) : [path];
            programs.RemoveAll(p => p.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase));
            if (programs.Count == 0) { Done(isFolder ? $"No programs (.exe) in {name}." : "Grim doesn't block itself.", failed: true); return; }
            if (programs.Count > MostPrograms) { Done($"{name} has more than {MostPrograms} programs. Choose a smaller folder.", failed: true); return; }

            var already = Rules().Where(r => r.Out).Select(r => r.App).ToHashSet(StringComparer.OrdinalIgnoreCase);
            programs.RemoveAll(already.Contains);
            if (programs.Count == 0) { Done($"{name} is already blocked."); return; }

            Set("Blocking… (accept the Windows prompt)");
            await RunAsync("Block", programs.Select(p => isFolder ? $"{p}|{path}" : p));
            bool AllIn() { var now = Rules().Where(r => r.Out).Select(r => r.App).ToHashSet(StringComparer.OrdinalIgnoreCase); return programs.All(now.Contains); }
            if (!await SettledAsync(AllIn)) { Done($"Windows Firewall didn't take every rule for {name}. Try again.", failed: true); return; }
            Done((programs.Count == 1 ? $"{name} is off the internet." : $"{name}: {programs.Count} programs are off the internet.")
                + (FirewallOff() ? " Windows Firewall is off, so it only works once you turn that on." : ""), failed: FirewallOff());
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { Done("Cancelled."); }
        catch (Exception ex) { Log.Error("netblock", "block failed", ex); Done(ex.Message, failed: true); }
    }

    /// Lets a row of the list back on the internet.
    public async Task AllowAsync(string path)
    {
        if (Busy is not null) return;
        var name = Path.GetFileName(path.TrimEnd('\\'));
        Set("Allowing… (accept the Windows prompt)");
        try
        {
            List<Rule> Left() => Rules().Where(r => (r.Folder ?? r.App).Equals(path, StringComparison.OrdinalIgnoreCase)).ToList();
            var rules = Left();
            if (rules.Count > 0) await RunAsync("Allow", rules.Select(r => r.Id));
            if (await SettledAsync(() => Left().Count == 0)) Done($"{name} can use the internet again.");
            else Done($"Some rules for {name} are still there. Try again.", failed: true);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { Done("Cancelled."); }
        catch (Exception ex) { Log.Error("netblock", "allow failed", ex); Done(ex.Message, failed: true); }
    }

    private static bool Inside(string path, string folder) =>
        (path.TrimEnd('\\') + "\\").StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    private static List<string> Programs(string folder) => Directory.EnumerateFiles(folder, "*.exe", new EnumerationOptions
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
    }).Take(MostPrograms + 2).ToList();

    private static async Task<bool> SettledAsync(Func<bool> ok)
    {
        for (var n = 0; n < 15; n++)
        {
            if (ok()) return true;
            await Task.Delay(200);
        }
        return false;
    }

    private static async Task RunAsync(string action, IEnumerable<string> lines)
    {
        var script = Path.Combine(AppContext.BaseDirectory, "Scripts", "BlockInternet.ps1");
        if (!File.Exists(script)) throw new FileNotFoundException("The firewall script is missing from Grim's folder. Reinstall Grim.");
        var list = Path.Combine(Path.GetTempPath(), $"grim-netblock-{Guid.NewGuid():N}.txt");
        await File.WriteAllLinesAsync(list, lines, Encoding.UTF8);
        try
        {
            var code = await Task.Run(() =>
            {
                using var p = Process.Start(new ProcessStartInfo("powershell.exe",
                    $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\" -Action {action} -ListFile \"{list}\"")
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                if (p is null) return -1;
                p.WaitForExit(TimeSpan.FromMinutes(5));
                return p.HasExited ? p.ExitCode : -1;
            });
            if (code != 0) Log.Warn("netblock", $"{action} script exit code {code}");
        }
        finally { try { File.Delete(list); } catch (Exception ex) { Log.Quiet(ex); } }
    }

    private void Set(string busy) => ui(() => { Busy = busy; Result = null; Failed = false; Changed?.Invoke(); });
    private void Done(string result, bool failed = false) => ui(() => { Busy = null; Result = result; Failed = failed; Changed?.Invoke(); });
}
