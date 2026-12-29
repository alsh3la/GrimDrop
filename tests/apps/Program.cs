using Drop;
using Microsoft.Win32;

void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
    if (!ok) Environment.Exit(1);
}

// ---- uninstall commands, in the ways installers write them
(string, string) Split(string command, params string[] there) => AppManager.Split(command, f => there.Contains(f));
Check(Split("\"C:\\Program Files\\A b\\un.exe\" /S \"x y\"") == (@"C:\Program Files\A b\un.exe", "/S \"x y\""), "in quotes");
Check(Split(@"C:\Program Files\A b\un.exe /S", @"C:\Program Files\A b\un.exe") == (@"C:\Program Files\A b\un.exe", "/S"), "spaces without quotes");
Check(Split(@"C:\My.exe files\un.exe --x", @"C:\My.exe files\un.exe") == (@"C:\My.exe files\un.exe", "--x"), ".exe in a folder's name");
Check(Split(@"C:\Gone app\un.exe -u") == (@"C:\Gone app\un.exe", "-u"), "not there any more");
Check(Split("MsiExec.exe /X{1}") == ("MsiExec.exe", "/X{1}") && Split("rundll32 a.dll,b") == ("rundll32", "a.dll,b") && Split(@"C:\un.exe") == (@"C:\un.exe", ""), "short ones");
Check(AppManager.IconFile("\"C:\\a b.exe\",0") == @"C:\a b.exe" && AppManager.IconFile(@"C:\a, b.ico,-101") == @"C:\a, b.ico" && AppManager.IconFile("app.exe") is null, "where the icon is");

// ---- the real list, with a made-up app in it
const string list = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\";
var marker = Path.Combine(Path.GetTempPath(), "grim test app.cmd");
File.WriteAllText(marker, $"@reg delete \"HKCU\\{list}GrimTest\" /f >nul\r\n");
void Add(string code, params (string, object)[] values)
{
    using var key = Registry.CurrentUser.CreateSubKey(list + code);
    foreach (var (name, value) in values) key.SetValue(name, value);
}
Add("GrimTest", ("DisplayName", "Grim test app"), ("DisplayVersion", "1.2"), ("Publisher", "RS"), ("EstimatedSize", 2048), ("InstallDate", "20261230"),
    ("InstallLocation", Path.GetTempPath()), ("UninstallString", $"cmd.exe /c \"{marker}\""));
Add("GrimHidden", ("DisplayName", "Grim hidden"), ("SystemComponent", 1), ("UninstallString", "x.exe"));
Add("GrimStuck", ("DisplayName", "Grim stuck app"), ("UninstallString", "cmd.exe /c exit 5"));
Add("GrimFixed", ("DisplayName", "Grim fixed app"), ("NoRemove", 1), ("UninstallString", "x.exe"));
Add("GrimLost", ("DisplayName", "Grim lost app"), ("UninstallString", @"C:\nowhere at all\un.exe /S"));

var apps = new AppManager(run => run());
await apps.ScanAsync();
AppManager.App? App(string name) => apps.Apps.FirstOrDefault(a => a.Name == name);
Console.WriteLine($"     {apps.Apps.Count} apps, {apps.Apps.Count(a => a.Key.StartsWith("store:"))} from the Store, {apps.Apps.Count(a => a.Icon is not null)} with an icon");
Check(apps.Apps.Count > 20 && apps.Busy is null, "the apps of this PC");
Check(App("Grim test app") is { Version: "1.2", Size: 2048 * 1024, CanRemove: true, Folder: not null } test && test.Installed == new DateOnly(2026, 12, 30), "an app with its facts");
Check(App("Grim hidden") is null && App("Grim fixed app") is { CanRemove: false }, "hidden parts aren't shown, fixed ones can't be removed");

await apps.RemoveAsync(App("Grim fixed app")!.Key);
Check(App("Grim fixed app") is not null && apps.Result is null, "a fixed one stays");
await apps.RemoveAsync(App("Grim stuck app")!.Key);
Check(apps.Failed && apps.Result!.Contains("wasn't") && App("Grim stuck app") is not null, "an uninstaller that gives up");
await apps.RemoveAsync(App("Grim lost app")!.Key);
Check(apps.Failed && apps.Result!.Contains("missing"), "one that is gone: " + apps.Result);
await apps.RemoveAsync(App("Grim test app")!.Key);
Check(!apps.Failed && App("Grim test app") is null, "uninstalled: " + apps.Result);
foreach (var code in new[] { "GrimHidden", "GrimStuck", "GrimFixed", "GrimLost" }) Registry.CurrentUser.DeleteSubKeyTree(list + code);

// ---- updates
var updates = apps.Updates;
await updates.CheckAsync();
Console.WriteLine($"     updates: {updates.Problem ?? string.Join(", ", updates.List.Select(u => $"{u.Name} {u.From} → {u.To}"))}");
Check(updates.Problem is null && updates.CheckedAt is not null, "winget answers");
Check(updates.List.Count > 0, "a build machine always has something old");
Check(updates.List.Any(u => apps.Apps.Any(a => u.Codes.Contains(a.Code, StringComparer.OrdinalIgnoreCase))), "updates belong to apps in the list");
// Something small.
var small = new[] { "7zip.7zip", "GitHub.cli", "Git.Git", "Kitware.CMake", "Amazon.AWSCLI", "Microsoft.AzureCLI" }.Select(id => updates.List.FirstOrDefault(u => u.Id == id)).FirstOrDefault(u => u is not null);
if (small is null) Console.WriteLine("     nothing small to update");
else
{
    var states = new HashSet<string?>();
    updates.Changed += () => states.Add(small.State);
    await updates.UpdateAsync([small.Key]);
    Console.WriteLine($"     {small.Name}: {small.State} {small.Note} ({string.Join(", ", states)}); {updates.Result ?? updates.Problem}");
    Check(small.State == "done" && updates.Busy is null, "one app is updated");
    await updates.CheckAsync();
    Check(updates.List.All(u => u.Key != small.Key), "and isn't offered again");
}
Console.WriteLine("Apps OK");
