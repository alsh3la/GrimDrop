using System.Runtime.InteropServices;
using Microsoft.Management.Deployment;

namespace Drop;

/// Updates for installed apps, from winget: Microsoft's own installer, part of Windows 11. It knows where each app's maker publishes it,
/// checks what it downloaded, and runs the app's installer; Windows asks for permission when that needs it.
/// Grim talks to it directly, not by reading the text it prints. That is why objects are made by their class ids, and why
/// lists are read by number: going through one with foreach isn't possible from another program.
public sealed class AppUpdates(Action<Action> ui)
{
    public sealed class Update
    {
        public required string Key { get; init; }
        public required string Id { get; init; }
        public required string Name { get; init; }
        public required string From { get; init; }
        public required string To { get; init; }
        /// The app's names in Windows' list (see AppManager.App.Code).
        public required IReadOnlyList<string> Codes { get; init; }
        /// "waiting", "downloading", "installing", "done", "failed" or null.
        public string? State { get; set; }
        public double Progress { get; set; }
        public string? Note { get; set; }
    }

    private readonly Dictionary<string, CatalogPackage> _packages = [];
    private CancellationTokenSource? _cancel;

    public event Action? Changed;
    public IReadOnlyList<Update> List { get; private set; } = [];
    /// "checking", "updating" or null.
    public string? Busy { get; private set; }
    public string? Problem { get; private set; }
    /// winget isn't on this PC.
    public bool Missing { get; private set; }
    public string? Result { get; private set; }
    public DateTime? CheckedAt { get; private set; }

    public async Task CheckAsync()
    {
        if (Busy is not null) return;
        ui(() => { Busy = "checking"; Problem = Result = null; Missing = false; Changed?.Invoke(); });
        var (list, problem, missing) = await Task.Run(Find);
        ui(() =>
        {
            Busy = null; Problem = problem; Missing = missing;
            if (problem is null) { List = list; CheckedAt = DateTime.Now; }
            Changed?.Invoke();
        });
    }

    private (List<Update> List, string? Problem, bool Missing) Find()
    {
        try
        {
            var winget = Make<PackageManager>();
            var catalog = winget.GetPredefinedPackageCatalog(PredefinedPackageCatalog.OpenWindowsCatalog);
            catalog.AcceptSourceAgreements = true;
            var options = Make<CreateCompositePackageCatalogOptions>();
            options.Catalogs.Add(catalog);
            options.CompositeSearchBehavior = CompositeSearchBehavior.LocalCatalogs;
            var connected = winget.CreateCompositePackageCatalog(options).Connect();
            if (connected.Status != ConnectResultStatus.Ok) return ([], "The list of updates can't be reached. Check the internet connection and try again.", false);
            var found = connected.PackageCatalog.FindPackages(Make<FindPackagesOptions>());
            if (found.Status != FindPackagesResultStatus.Ok) return ([], "Looking for updates didn't work. Try again.", false);

            var list = new List<Update>();
            var packages = new Dictionary<string, CatalogPackage>();
            for (var i = 0; i < found.Matches.Count; i++)
                try
                {
                    var package = found.Matches[i].CatalogPackage;
                    if (!package.IsUpdateAvailable || package.InstalledVersion is not { } now || package.DefaultInstallVersion is not { } next) continue;
                    // Without knowing what is installed it can't be known to be newer.
                    if (now.Version.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) continue;
                    var key = $"{package.Id}|{now.Version}";
                    if (!packages.TryAdd(key, package)) continue;
                    var codes = new List<string>();
                    for (var n = 0; n < now.ProductCodes.Count; n++) codes.Add(now.ProductCodes[n]);
                    for (var n = 0; n < now.PackageFamilyNames.Count; n++) codes.Add(now.PackageFamilyNames[n]);
                    list.Add(new Update { Key = key, Id = package.Id, Name = package.Name, From = now.Version, To = next.Version, Codes = codes });
                }
                catch (Exception ex) { Log.Quiet(ex); }
            lock (_packages)
            {
                _packages.Clear();
                foreach (var (key, package) in packages) _packages[key] = package;
            }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            Log.Info("apps", $"{list.Count} updates, {found.Matches.Count} apps");
            return (list, null, false);
        }
        // Not registered, or the package it is in isn't there.
        catch (COMException ex) when ((uint)ex.HResult is 0x80040154 or 0x80073D54 or 0x80073CF1 or 0x800704C7) { Log.Quiet(ex); return ([], "Windows' App Installer (winget) isn't on this PC.", true); }
        catch (Exception ex) { Log.Error("apps", "winget didn't answer", ex); return ([], "Windows' App Installer didn't answer. Try again, or update App Installer in the Microsoft Store.", false); }
    }

    /// Updates these, one after the other. The page has said before that apps may close and that their licenses are accepted.
    public async Task UpdateAsync(IReadOnlyCollection<string> keys)
    {
        if (Busy is not null) return;
        using var cancel = _cancel = new CancellationTokenSource();
        ui(() => { Busy = "updating"; Problem = Result = null; foreach (var u in List) if (keys.Contains(u.Key)) { u.State = "waiting"; u.Progress = 0; u.Note = null; } Changed?.Invoke(); });
        // Asked again: winget ends by itself when nobody uses it, and what it gave before is gone with it.
        var (fresh, problem, _) = await Task.Run(Find);
        int done = 0, failed = 0;
        var restart = false;
        foreach (var update in List.Where(u => keys.Contains(u.Key)).ToList())
        {
            if (problem is not null || cancel.IsCancellationRequested) { ui(() => { update.State = null; }); continue; }
            CatalogPackage? package;
            lock (_packages) package = _packages.GetValueOrDefault(update.Key);
            if (package is null) { ui(() => { update.State = "done"; update.Note = "Already updated"; Changed?.Invoke(); }); done++; continue; }
            var (ok, note, reboot) = await OneAsync(update, package, cancel.Token);
            restart |= reboot;
            if (ok) done++; else if (!cancel.IsCancellationRequested) failed++;
            ui(() => { update.State = ok ? "done" : cancel.IsCancellationRequested ? null : "failed"; update.Note = note; Changed?.Invoke(); });
        }
        _cancel = null;
        Log.Info("apps", $"Updated {done}, failed {failed}");
        ui(() =>
        {
            Busy = null; Problem = problem;
            Result = problem is not null ? null
                : $"{(done == 1 ? "1 app is" : $"{done} apps are")} up to date{(failed > 0 ? $", {failed} didn't update" : "")}." + (restart ? " Restart Windows to finish." : "");
            Changed?.Invoke();
        });
    }

    public void Cancel() => _cancel?.Cancel();

    private async Task<(bool Ok, string? Note, bool Restart)> OneAsync(Update update, CatalogPackage package, CancellationToken cancel)
    {
        try
        {
            var options = Make<InstallOptions>();
            options.PackageInstallMode = PackageInstallMode.Silent;
            options.AcceptPackageAgreements = true;
            var work = Make<PackageManager>().UpgradePackageAsync(package, options);
            var told = 0L;
            work.Progress = (_, p) =>
            {
                var state = p.State is PackageInstallProgressState.Queued or PackageInstallProgressState.Downloading ? "downloading" : "installing";
                if (state == update.State && Environment.TickCount64 - told < 250) return;
                told = Environment.TickCount64;
                var part = p.BytesRequired > 0 ? Math.Min(1, (double)p.BytesDownloaded / p.BytesRequired) : 0;
                ui(() => { if (update.State is "done" or "failed" or null) return; update.State = state; update.Progress = part; Changed?.Invoke(); });
            };
            using var stop = cancel.Register(work.Cancel);
            var result = await work;
            if (result.Status == InstallResultStatus.Ok) return (true, result.RebootRequired ? "Restart Windows to finish" : null, result.RebootRequired);
            var error = result.ExtendedErrorCode?.HResult ?? 0;
            Log.Warn("apps", $"An update failed: {result.Status} 0x{error:X8}, installer {result.InstallerErrorCode}");
            return (false, Why(result.Status, (uint)error, result.InstallerErrorCode), false);
        }
        catch (OperationCanceledException) { return (false, null, false); }
        catch (Exception ex) { Log.Error("apps", "An update failed", ex); return (false, "The update stopped with an error.", false); }
    }

    internal static string Why(InstallResultStatus status, uint error, uint installer) => error switch
    {
        0x8A150101 or 0x8A150103 or 0x8A150111 => "It's open. Close it and try again.",
        0x8A150102 => "Another installation is running. Try again when it's done.",
        0x8A150105 => "The drive is full.",
        0x8A150109 or 0x8A15010A or 0x8A15010B => "Restart Windows, then try again.",
        0x8A15010C or 0x800704C7 => "Cancelled in its own window.",
        0x8A150011 => "The download isn't what its maker published, so it wasn't installed.",
        _ => status switch
        {
            InstallResultStatus.DownloadError => "The download failed. Try again.",
            InstallResultStatus.BlockedByPolicy => "This PC's rules don't allow it.",
            InstallResultStatus.NoApplicableInstallers or InstallResultStatus.NoApplicableUpgrade => "There is no version for this PC. Update it in the app itself.",
            InstallResultStatus.InstallError when installer is 1602 or 1223 => "Cancelled in its own window.",
            InstallResultStatus.InstallError => $"Its installer failed (code {installer}). Update it in the app itself.",
            _ => "It couldn't be updated. Try again, or update it in the app itself.",
        },
    };

    // ---- winget's objects ----------------------------------------------------------------------------------

    private static readonly Dictionary<Type, (string Class, string Interface)> Ids = new()
    {
        [typeof(PackageManager)] = ("C53A4F16-787E-42A4-B304-29EFFB4BF597", "B375E3B9-F2E0-5C93-87A7-B67497F7E593"),
        [typeof(FindPackagesOptions)] = ("572DED96-9C60-4526-8F92-EE7D91D38C1A", "A5270EDD-7DA7-57A3-BACE-F2593553561F"),
        [typeof(CreateCompositePackageCatalogOptions)] = ("526534B8-7E46-47C8-8416-B1685C327D37", "21ABAA76-089D-51C5-A745-C85EEFE70116"),
        [typeof(InstallOptions)] = ("1095F097-EB96-453B-B4E6-1613637F3B14", "6EE9DB69-AB48-5E72-A474-33A924CD23B3"),
    };

    private static T Make<T>() where T : class
    {
        var (type, face) = Ids[typeof(T)];
        const uint localServer = 4, lowerTrust = 0x04000000;     // also when Grim runs as administrator
        var error = CoCreateInstance(new Guid(type), 0, localServer, new Guid(face), out var made);
        if (error != 0) error = CoCreateInstance(new Guid(type), 0, localServer | lowerTrust, new Guid(face), out made);
        Marshal.ThrowExceptionForHR(error);
        try { return WinRT.MarshalInspectable<T>.FromAbi(made); } finally { Marshal.Release(made); }
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid type, IntPtr outer, uint where, in Guid face, out IntPtr made);
}
