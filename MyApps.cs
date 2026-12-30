using System.ComponentModel;
using System.Diagnostics;

namespace Drop;

/// Your own categories on the Apps page (AppCategories.cs), with what Windows knows: which apps Start has, their icons,
/// opening them, and whether they are still there. Apps that Start doesn't have, such as portable ones, are added by their .exe.
public sealed class MyApps(SpotlightSearch start, string file, Action<Action> ui)
{
    public AppCategories Categories { get; } = new(file);

    private readonly Dictionary<string, string> _icons = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);

    /// Icons arrived, or an app is gone or back.
    public event Action? Looked;

    public string? Icon(string target) => _icons.GetValueOrDefault(target);
    public bool Missing(string target) => _missing.Contains(target);
    public static bool IsProgram(string target) => !target.StartsWith(AppCategories.Start, StringComparison.Ordinal);

    /// Every app in Start, by name.
    public async Task<List<(string Name, string Target)>> StartAppsAsync()
    {
        try { await start.RefreshAppsAsync(force: true); }
        catch (Exception ex) { Log.Error("apps", "Start's apps couldn't be read", ex); }
        return [.. start.AllApps.Select(a => (a.Name, AppCategories.Start + a.Path)).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// Looks whether the apps are still there and gets the icons that are missing.
    public async Task LookAsync()
    {
        var targets = Categories.All.SelectMany(c => c.Apps).Select(a => a.Target).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (targets.Count == 0) return;
        try
        {
            if (targets.Any(t => !IsProgram(t))) await start.RefreshAppsAsync();
            // Not on the window's thread: a drive that sleeps or a network folder can take seconds.
            var gone = await Task.Run(() => targets.Where(t => IsProgram(t) ? !File.Exists(t) : !start.HasApp(t[AppCategories.Start.Length..])).ToHashSet(StringComparer.OrdinalIgnoreCase));
            ui(() => { _missing = gone; Looked?.Invoke(); });
            await IconsAsync(targets.Where(t => !gone.Contains(t)), _ => Looked?.Invoke());
        }
        catch (Exception ex) { Log.Error("apps", "Looking at your apps failed", ex); }
    }

    /// Gets icons and hands them over a few at a time.
    public async Task IconsAsync(IEnumerable<string> targets, Action<Dictionary<string, string>> some)
    {
        var fresh = new Dictionary<string, string>();
        void Give()
        {
            if (fresh.Count == 0) return;
            var batch = fresh;
            fresh = [];
            ui(() =>
            {
                foreach (var (target, icon) in batch) _icons[target] = icon;
                some(batch);
            });
        }
        foreach (var target in targets.Where(t => !_icons.ContainsKey(t)).ToList())
        {
            if (await start.IconAsync(IsProgram(target) ? target : @"shell:AppsFolder\" + target[AppCategories.Start.Length..]) is { } icon) fresh[target] = icon;
            if (fresh.Count >= 20) Give();
        }
        Give();
    }

    /// What a program calls itself, otherwise its file's name.
    public static string NameOf(string exe)
    {
        try { if (FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim() is { Length: > 1 } name) return name; }
        catch (Exception ex) { Log.Quiet(ex); }
        return Path.GetFileNameWithoutExtension(exe);
    }

    /// Opens an app. Returns what went wrong, or null.
    public async Task<string?> OpenAsync(string id, bool asAdministrator)
    {
        if (Categories.FindApp(id) is not var (_, app)) return null;
        try
        {
            var target = app.Target;
            var info = new ProcessStartInfo(IsProgram(target) ? target : @"shell:AppsFolder\" + target[AppCategories.Start.Length..]) { UseShellExecute = true };
            if (IsProgram(target))
            {
                info.WorkingDirectory = Path.GetDirectoryName(target)!;              // portable apps keep their files next to them
                if (asAdministrator) info.Verb = "runas";
            }
            await Task.Run(() => Process.Start(info)?.Dispose());
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return null; }  // "No" to Windows' permission question
        catch (Exception ex)
        {
            Log.Warn("apps", $"An app in a category couldn't be opened: {ex.Message}");
            await LookAsync();
            return $"{app.Name} couldn't be opened. If it was moved, right-click it and pick its .exe again.";
        }
    }
}
