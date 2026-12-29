using System.Runtime.InteropServices;
using Microsoft.Management.Deployment;
using Windows.Networking.Connectivity;
Console.WriteLine("elevated " + Environment.IsPrivilegedProcess);
static void Try(string n, Action a) { try { a(); } catch (Exception e) { Console.WriteLine($"!! {n}: {e.GetType().Name} 0x{e.HResult:X8} {e.Message}"); } }
[DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid c, IntPtr o, uint x, in Guid i, out IntPtr p);
static T Make<T>(string id) where T : class
{
    Marshal.ThrowExceptionForHR(CoCreateInstance(new Guid(id), 0, 4, new Guid("00000000-0000-0000-C000-000000000046"), out var p));
    try { return WinRT.MarshalInspectable<T>.FromAbi(p); } finally { Marshal.Release(p); }
}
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
    foreach (var c in pm.GetPackageCatalogs()) Console.WriteLine("catalog " + c.Info.Name);
    var o = Make<CreateCompositePackageCatalogOptions>("526534B8-7E46-47C8-8416-B1685C327D37");
    foreach (var c in pm.GetPackageCatalogs()) { if (c.Info.Name != "winget") continue; c.AcceptSourceAgreements = true; o.Catalogs.Add(c); }
    o.CompositeSearchBehavior = CompositeSearchBehavior.LocalCatalogs;
    var con = pm.CreateCompositePackageCatalog(o).Connect();
    Console.WriteLine("connect " + con.Status);
    var f = Make<FindPackagesOptions>("572DED96-9C60-4526-8F92-EE7D91D38C1A");
    var found = con.PackageCatalog.FindPackages(f);
    Console.WriteLine($"find {found.Status} {found.Matches.Count}");
    foreach (var m in found.Matches) { var g = m.CatalogPackage; if (g.IsUpdateAvailable) Console.WriteLine($"  {g.Id} | {g.Name} | {g.InstalledVersion?.Version} -> {g.DefaultInstallVersion?.Version} | local {g.InstalledVersion?.Id} | {string.Join(",", g.InstalledVersion?.ProductCodes ?? [])}"); }
    Make<InstallOptions>("1095F097-EB96-453B-B4E6-1613637F3B14");
    Console.WriteLine("install options ok");
});
