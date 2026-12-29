using System.Runtime.InteropServices;
using Microsoft.Management.Deployment;
using Windows.Networking.Connectivity;
Console.WriteLine("elevated " + Environment.IsPrivilegedProcess);
static void Try(string n, Action a) { try { a(); } catch (Exception e) { Console.WriteLine($"!! {n}: {e.GetType().Name} 0x{e.HResult:X8} {e.Message}"); } }
[DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid c, IntPtr o, uint x, in Guid i, out IntPtr p);
static T Make<T>(string id) where T : class
{
    var iid = new Guid(typeof(T).Name switch { "PackageManager" => "b375e3b9-f2e0-5c93-87a7-b67497f7e593", "FindPackagesOptions" => "a5270edd-7da7-57a3-bace-f2593553561f",
        "CreateCompositePackageCatalogOptions" => "21abaa76-089d-51c5-a745-c85eefe70116", "InstallOptions" => "6ee9db69-ab48-5e72-a474-33a924cd23b3", _ => "" });
    foreach (var flags in new uint[] { 4, 4 | 0x04000000 })
    {
        var hr = CoCreateInstance(new Guid(id), 0, flags, iid, out var p);
        Console.WriteLine($"create {typeof(T).Name} {flags:X} 0x{hr:X8}");
        if (hr != 0) continue;
        try { return WinRT.MarshalInspectable<T>.FromAbi(p); } catch (Exception e) { Console.WriteLine("  wrap: " + e.Message); } finally { Marshal.Release(p); }
    }
    throw new Exception("none");
}
Try("plain usage", () => { var p = NetworkInformation.GetInternetConnectionProfile(); Console.WriteLine("total " + p.GetNetworkUsageAsync(DateTimeOffset.Now.AddHours(-2), DateTimeOffset.Now, DataUsageGranularity.Total, new NetworkUsageStates()).AsTask().Result.Sum(u => (long)u.BytesReceived)); });
Try("usage", () =>
{
    foreach (var pr in NetworkInformation.GetConnectionProfiles()) Console.WriteLine("profile " + pr.ProfileName + " " + pr.GetNetworkConnectivityLevel());
    var p = NetworkInformation.GetInternetConnectionProfile();
    foreach (var h in new[] { 1, 24, 24 * 30 })
    {
        var r = p.GetAttributedNetworkUsageAsync(DateTimeOffset.Now.AddHours(-h), DateTimeOffset.Now, new NetworkUsageStates { Roaming = TriStates.DoNotCare, Shared = TriStates.DoNotCare }).AsTask().Result;
        Console.WriteLine($"{h} h: {r.Count}");
        foreach (var u in r.OrderByDescending(x => x.BytesReceived).Take(15)) Console.WriteLine($"  {u.BytesReceived} {u.BytesSent} [{u.AttributionId}] [{u.AttributionName}]");
    }
});
Try("winget", () =>
{
    var pm = Make<PackageManager>("C53A4F16-787E-42A4-B304-29EFFB4BF597");
    Console.WriteLine("A");
    var c = pm.GetPredefinedPackageCatalog(PredefinedPackageCatalog.OpenWindowsCatalog);
    Console.WriteLine("catalog " + c.Info.Name);
    Try("agree", () => c.AcceptSourceAgreements = true);
    var o = Make<CreateCompositePackageCatalogOptions>("526534B8-7E46-47C8-8416-B1685C327D37");
    o.Catalogs.Add(c);
    o.CompositeSearchBehavior = CompositeSearchBehavior.LocalCatalogs;
    var con = pm.CreateCompositePackageCatalog(o).Connect();
    Console.WriteLine("catalog connect " + con.Status);
    var f = Make<FindPackagesOptions>("572DED96-9C60-4526-8F92-EE7D91D38C1A");
    var found = con.PackageCatalog.FindPackages(f);
    Console.WriteLine($"find {found.Status} {found.Matches.Count}");
    var left = 0;
    CatalogPackage? small = null;
    for (var i = 0; i < found.Matches.Count; i++)
    {
        var g = found.Matches[i].CatalogPackage;
        if (!g.IsUpdateAvailable) continue;
        if (left++ < 25) { Console.WriteLine($"  {g.Id} | {g.Name} | {g.InstalledVersion?.Version} -> {g.DefaultInstallVersion?.Version} | local {g.InstalledVersion?.Id} | codes {g.InstalledVersion?.ProductCodes.Count} {(g.InstalledVersion?.ProductCodes.Count > 0 ? g.InstalledVersion.ProductCodes[0] : "")} | {g.InstalledVersion?.PackageFamilyNames.Count}"); }
        if (g.Id is "Git.Git" or "7zip.7zip" or "GitHub.cli" or "Kitware.CMake") small = g;
    }
    Console.WriteLine("find updates " + left);
    var io = Make<InstallOptions>("1095F097-EB96-453B-B4E6-1613637F3B14");
    io.AcceptPackageAgreements = true; io.PackageInstallMode = PackageInstallMode.Silent;
    if (small is null) return;
    Console.WriteLine("find upgrading " + small.Id);
    var op = pm.UpgradePackageAsync(small, io);
    op.Progress = (_, p) => Console.WriteLine($"find progress {p.State} {p.BytesDownloaded}/{p.BytesRequired} {p.InstallationProgress}");
    var r = op.AsTask().Result;
    Console.WriteLine($"find result {r.Status} {r.InstallerErrorCode} {r.RebootRequired} {r.ExtendedErrorCode?.HResult:X8}");
});
