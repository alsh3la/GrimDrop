using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Windows.ApplicationModel;

namespace Drop;

/// Every app on this PC, from Windows' own list and the Store's: what it is, how big, and removing it with its own uninstaller.
/// Updates come from AppUpdates.cs. Grim never deletes an app's files itself.
public sealed partial class AppManager(Action<Action> ui)
{
    public sealed class App
    {
        /// "win:HKLM64:{key}" or "store:{family}".
        public required string Key { get; init; }
        public required string Name { get; init; }
        /// The name of its key in Windows' list, or the Store's family name: how winget says which app it means.
        public required string Code { get; init; }
        public string? Publisher { get; init; }
        public string? Version { get; init; }
        public long Size { get; init; }
        public DateOnly? Installed { get; init; }
        public string? Folder { get; init; }
        public string? Picture { get; init; }               // a file with its icon
        public string? Icon { get; set; }
        public bool CanRemove { get; init; }
        internal string? Command { get; init; }             // its uninstaller, as Windows has it
        internal string? Package { get; init; }             // the Store's full name
    }

    private readonly Dictionary<string, string?> _icons = new(StringComparer.OrdinalIgnoreCase);

    public event Action? Changed;
    public IReadOnlyList<App> Apps { get; private set; } = [];
    public string? Busy { get; private set; }
    public string? Result { get; private set; }
    public bool Failed { get; private set; }
    public DateTime? ScannedAt { get; private set; }
    public AppUpdates Updates { get; } = new(ui);

    // ---- the list ------------------------------------------------------------------------------------------

    public async Task ScanAsync()
    {
        if (Busy is not null) return;
        Set("Looking at your apps…");
        await ReadAsync();
        ui(() => { Busy = null; Changed?.Invoke(); });
        await IconsAsync();
    }

    private async Task ReadAsync()
    {
        try
        {
            var apps = await Task.Run(() => (List<App>)[.. Windows(), .. Store()]);
            apps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            foreach (var app in apps) if (app.Picture is { } picture) app.Icon = _icons.GetValueOrDefault(picture);
            ui(() => { Apps = apps; ScannedAt = DateTime.Now; });
        }
        catch (Exception ex) { Log.Error("apps", "The list couldn't be read", ex); }
    }

    private async Task IconsAsync()
    {
        var added = 0;
        foreach (var app in Apps)
        {
            if (app.Icon is not null || app.Picture is not { } picture) continue;
            if (!_icons.TryGetValue(picture, out var icon))
                try { _icons[picture] = icon = File.Exists(picture) ? await Thumbnails.ForFileAsync(picture, 32) : null; } catch (Exception ex) { Log.Quiet(ex); }
            app.Icon = icon;
            if (icon is not null && ++added % 25 == 0) ui(() => Changed?.Invoke());
        }
        if (added > 0) ui(() => Changed?.Invoke());
    }

    private static readonly (RegistryHive Hive, RegistryView View, string Name)[] Lists =
        [(RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM64"), (RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM32"), (RegistryHive.CurrentUser, RegistryView.Default, "HKCU")];
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// What Windows shows in Settings › Apps: without parts of other apps, updates and hidden components.
    private static List<App> Windows()
    {
        var apps = new List<App>();
        foreach (var (hive, view, list) in Lists)
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var all = root.OpenSubKey(Uninstall);
                foreach (var code in all?.GetSubKeyNames() ?? [])
                    try
                    {
                        using var key = all!.OpenSubKey(code);
                        string? Text(string name) => key?.GetValue(name) is string s && s.Trim() is { Length: > 0 } t ? t : null;
                        bool Is(string name) => key?.GetValue(name) is 1;
                        if (Text("DisplayName") is not { } name || Is("SystemComponent") || Text("ParentKeyName") is not null
                            || Text("ReleaseType") is "Security Update" or "Update Rollup" or "Hotfix" or "Update") continue;
                        var command = Is("WindowsInstaller") && Guid.TryParse(code, out _) ? $"msiexec.exe /x {code}" : Text("UninstallString");
                        var folder = Text("InstallLocation")?.Trim('"');
                        var app = new App
                        {
                            Key = $"win:{list}:{code}", Code = code, Name = name, Publisher = Text("Publisher"), Version = Text("DisplayVersion"),
                            Size = key?.GetValue("EstimatedSize") is int kb ? (long)(uint)kb * 1024 : 0,
                            Installed = DateOnly.TryParseExact(Text("InstallDate"), "yyyyMMdd", out var day) ? day : null,
                            Folder = folder is not null && Directory.Exists(folder) ? folder : null,
                            Picture = IconFile(Text("DisplayIcon")),
                            Command = command, CanRemove = command is not null && !Is("NoRemove"),
                        };
                        // Some installers write themselves in both lists.
                        if (!apps.Any(a => a.Name == app.Name && a.Version == app.Version && a.Command == app.Command)) apps.Add(app);
                    }
                    catch (Exception ex) { Log.Quiet(ex); }
            }
            catch (Exception ex) { Log.Quiet(ex); }
        return apps;
    }

    private static List<App> Store()
    {
        var apps = new List<App>();
        try
        {
            foreach (var package in new global::Windows.Management.Deployment.PackageManager().FindPackagesForUser(""))
                try
                {
                    // Parts of other apps, and what belongs to Windows itself.
                    if (package.IsFramework || package.IsResourcePackage || package.IsBundle || package.IsOptional || package.SignatureKind == PackageSignatureKind.System) continue;
                    var name = package.DisplayName;
                    if (string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase)) continue;
                    var v = package.Id.Version;
                    apps.Add(new App
                    {
                        Key = "store:" + package.Id.FamilyName, Code = package.Id.FamilyName, Name = name, Publisher = package.PublisherDisplayName,
                        Version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}", Installed = DateOnly.FromDateTime(package.InstalledDate.LocalDateTime),
                        Picture = package.Logo is { IsFile: true } logo ? logo.LocalPath : null,
                        Package = package.Id.FullName, CanRemove = true,
                    });
                }
                catch (Exception ex) { Log.Quiet(ex); }
        }
        catch (Exception ex) { Log.Quiet(ex); }
        return apps;
    }

    /// "C:\x\app.exe,0" → the file.
    internal static string? IconFile(string? icon)
    {
        if (icon is null) return null;
        var file = Environment.ExpandEnvironmentVariables(IconNumber().Replace(icon.Trim(), "").Trim().Trim('"'));
        return file.Length > 3 && file[1] == ':' ? file : null;
    }

    [GeneratedRegex(@",\s*-?\d+$")] private static partial Regex IconNumber();

    // ---- removing ------------------------------------------------------------------------------------------

    /// Runs the app's own uninstaller, or takes a Store app away. The page has asked before.
    public async Task RemoveAsync(string key)
    {
        if (Busy is not null || Updates.Busy is not null || Apps.FirstOrDefault(a => a.Key == key) is not { CanRemove: true } app) return;
        Set($"Uninstalling {app.Name}…" + (app.Package is null ? " Follow its own window if it opens one." : ""));
        string result;
        var failed = false;
        try
        {
            if (app.Package is { } package)
            {
                var done = await new global::Windows.Management.Deployment.PackageManager().RemovePackageAsync(package);
                failed = done.ExtendedErrorCode is not null;
                result = failed ? $"Windows couldn't remove {app.Name}: {done.ErrorText}" : $"{app.Name} is uninstalled.";
            }
            else
            {
                var (file, arguments) = Split(app.Command!, File.Exists);
                var code = await Task.Run(async () =>
                {
                    using var process = Process.Start(new ProcessStartInfo(file, arguments)
                    { UseShellExecute = true, WorkingDirectory = Path.IsPathFullyQualified(file) && Path.GetDirectoryName(file) is { } home && Directory.Exists(home) ? home : "" });
                    if (process is null) return 0;
                    await process.WaitForExitAsync();
                    return process.ExitCode;
                });
                // Many uninstallers copy themselves and go on after the first one ended.
                var gone = await Task.Run(() => !Listed(app));
                for (var i = 0; !gone && code == 0 && i < 30; i++) { await Task.Delay(2000); gone = await Task.Run(() => !Listed(app)); }
                failed = !gone;
                result = gone ? $"{app.Name} is uninstalled. Maintenance › Find leftovers shows what it left behind."
                    : code == 0 ? $"{app.Name} is still in the list. If its uninstaller is open, finish there and press Refresh."
                    : $"{app.Name} wasn't uninstalled.";
            }
            Log.Info("apps", failed ? "An app wasn't uninstalled" : "An app was uninstalled");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { result = "Cancelled."; }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3) { result = $"{app.Name}'s uninstaller is missing. It may have been removed by hand already."; failed = true; }
        catch (Exception ex) { Log.Error("apps", "Uninstalling failed", ex); result = $"{app.Name} wasn't uninstalled: {ex.Message}"; failed = true; }
        await ReadAsync();
        ui(() => { Busy = null; Result = result; Failed = failed; Changed?.Invoke(); });
        await IconsAsync();
    }

    private static bool Listed(App app)
    {
        var (hive, view, _) = Lists.First(l => app.Key.StartsWith($"win:{l.Name}:"));
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.OpenSubKey($@"{Uninstall}\{app.Code}");
        return key?.GetValue("DisplayName") is not null;
    }

    /// An uninstall command → the program and the rest. Many have spaces in the path and no quotes around it.
    internal static (string File, string Arguments) Split(string command, Func<string, bool> exists)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.StartsWith('"') && command.IndexOf('"', 1) is var end and > 1) return (command[1..end], command[(end + 1)..].Trim());
        var ends = new List<int>();
        for (var at = 0; (at = command.IndexOf(".exe", at, StringComparison.OrdinalIgnoreCase)) >= 0;)
        {
            at += 4;
            if (at == command.Length || command[at] == ' ') ends.Add(at);
        }
        foreach (var at in ends) if (exists(command[..at])) return (command[..at], command[at..].Trim());
        var cut = ends.Count > 0 ? ends[0] : command.IndexOf(' ');
        return cut > 0 ? (command[..cut], command[cut..].Trim()) : (command, "");
    }

    public void OpenFolder(string key)
    {
        if (Apps.FirstOrDefault(a => a.Key == key)?.Folder is { } folder && Directory.Exists(folder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder.TrimEnd('\\')}\"") { UseShellExecute = true })?.Dispose();
    }

    private void Set(string busy) => ui(() => { Busy = busy; Result = null; Failed = false; Changed?.Invoke(); });
}
