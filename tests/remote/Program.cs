using System.Diagnostics;
using Drop;
using Microsoft.Win32;
using static Drop.RemoteRules;

var failed = 0;
void Check(bool ok, string what, object? got = null)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(ok || got is null ? "" : $"  (got {got})")}");
    if (!ok) failed++;
}

// What TailRemote says
var id = new string('a', 64);
var status = Read($$"""
    {"name":"PC","url":"https://pc.tail1.ts.net:7443","networkError":"","remoteUnlock":false,"connections":3,
     "sessions":[{"id":"1","direct":false,"connectionState":"connected","peerId":"n1","networkPath":"relay:fra"},{"id":"2","direct":true,"connectionState":"connected"},{"id":"3","connectionState":"new"}],
     "direct":{"enabled":true,"port":7450,"token":"7KQ2MX","addresses":[{"address":"192.168.1.20","url":"http://192.168.1.20:7450","shareUrl":"http://192.168.1.20:7450/#s","qrUrl":"http://192.168.1.20:7450/#q"}] } }
    """);
Check(status is { Address: "https://pc.tail1.ts.net:7443", Service: false, Wifi: { On: true, Port: 7450, Code: "7KQ2MX", Address: "http://192.168.1.20:7450", Qr: "http://192.168.1.20:7450/#q" } }, "the ways in", status);
Check(status!.Guests.SequenceEqual([new Guest("1", "n1", false, true), new Guest("2", "", true, false)]), "only who is really connected");
Check(Read("""{"direct":{"enabled":false}}""") is { Address: "", Guests.Count: 0, Wifi: { On: false, Port: DefaultPort, Address: "" } }, "nothing yet");
Check(Read("""{"url":"javascript:alert(1)","direct":{}}""") is { Address: "" }, "only web addresses");
Check(Read("<html>") is null && Read("[]") is null && Read("""{"direct":3,"url":4}""") is null, "another program's answer");
Check(ReadTrusted($$"""[{"id":"{{id}}","name":"iPad"},{"id":"../x","name":"no"}]""") is [{ Name: "iPad" }], "trusted devices");
Check(Names("""{"Peer":{"k":{"ID":"n1","HostName":"localhost","DNSName":"rs-iphone.tail1.ts.net."},"l":{"ID":"n2","HostName":"mac","DNSName":""}}}""") is { Count: 2 } names && names["n1"] == "rs-iphone" && names["n2"] == "mac", "Tailscale's names");
Check(Setup($"{id}  TailRemote-2.6.0-arm64.zip\r\n{id}  TailRemote-2.10.0-windows-x64-setup.exe\r\n") == ("2.10.0", "TailRemote-2.10.0-windows-x64-setup.exe", id), "the installer in the list");
Check(Setup($"{id}  ../TailRemote-2.6.0-windows-x64-setup.exe") is null, "no installer");
Check(WindowsReleases("""
    [{"tag_name":"v2.6.1","assets":[{"name":"TailRemote-2.6.1-arm64.dmg"}]},{"tag_name":"v2.6.2","prerelease":true,"assets":[{"name":"TailRemote-2.6.2-windows-x64-setup.exe"}]},
     {"tag_name":"../x","assets":[{"name":"TailRemote-1.0.0-windows-x64-setup.exe"}]},{"tag_name":"v2.6.0","assets":[{"name":"TailRemote-2.6.0-windows-x64-setup.exe"}]}]
    """) is ["v2.6.0"] && WindowsReleases("{}") is [], "a release only for the Mac is passed over");
Check(Newer("2.10.0", "2.9.1") && !Newer("2.6.0", "2.6.0") && !Newer("2.6.0", ""), "newer versions");
Check(PortAllowed(7444) && !PortAllowed(7443) && !PortAllowed(80) && !PortAllowed(70000), "ports");
Check(Explain("Tailscale isn't installed.").Help == "get" && Explain("Enable MagicDNS and HTTPS Certificates in your Tailscale Admin Console").Help == "dns" && Explain("Connect to Tailscale").Help == "open" && Explain("").Text == "", "what Tailscale needs");

// Grim on the paired iPhone
using (var said = System.Text.Json.JsonDocument.Parse(ForPhone(true, status, null, null)))
    Check(said.RootElement.GetProperty("on").GetBoolean() && said.RootElement.GetProperty("address").GetString() == "https://pc.tail1.ts.net:7443" && said.RootElement.GetProperty("wifi").GetString() == "http://192.168.1.20:7450/#q", "the iPhone gets both ways in");
using (var said = System.Text.Json.JsonDocument.Parse(ForPhone(true, null, "on", null)))
    Check(!said.RootElement.GetProperty("on").GetBoolean() && said.RootElement.GetProperty("busy").GetBoolean() && said.RootElement.GetProperty("wifi").GetString() == "", "and hears that it's turning on");
Check(PhoneRefusal("on", new(), true, null) is null && PhoneRefusal("state", new(), false, null) is null && PhoneRefusal("off", new(), true, status) is null, "what it may ask");
Check(PhoneRefusal("state", new() { Phone = false }, true, status) is not null && PhoneRefusal("on", new(), false, null) is not null && PhoneRefusal("format", new(), true, null) is not null && PhoneRefusal("off", new(), true, status with { Service = true }) is not null, "and what not");

// When it turns off and on by itself
TimeSpan Min(int m) => TimeSpan.FromMinutes(m);
var hour = new Config { OffAfter = 60 };
Check(Next(hour, true, false, 0, false, false, Min(59)) == Do.Nothing && Next(hour, true, false, 0, false, false, Min(60)) == Do.TurnOff, "off after an hour alone");
Check(Next(hour, true, false, 1, false, false, Min(600)) == Do.Nothing, "never while someone is connected");
Check(Next(hour, true, true, 0, false, false, Min(600)) == Do.Nothing, "never the Windows service");
Check(Next(new(), true, false, 0, true, false, Min(600)) == Do.Nothing, "stays on unless asked");
var games = new Config { PauseInGames = true };
Check(Next(games, true, false, 0, true, false, Min(0)) == Do.Pause && Next(games, true, false, 1, true, false, Min(0)) == Do.Nothing, "a game starts");
Check(Next(games, false, false, 0, true, true, Min(0)) == Do.Nothing && Next(games, false, false, 0, false, true, Min(0)) == Do.Resume && Next(games, false, false, 0, false, false, Min(0)) == Do.Nothing, "and ends");

if (args.Contains("--rules") || !OperatingSystem.IsWindows()) return failed;

// The real one
var folder = Directory.CreateTempSubdirectory("grim-remote").FullName;
var file = Path.Combine(folder, "remote.json");
var remote = new RemoteControl(file, folder, run => run());
Check(TailRemote.Find() is null, "not here yet");
var unsigned = Path.Combine(folder, "unsigned.exe");
File.Copy(Environment.ProcessPath!, unsigned);
Check(!TailRemote.SignedByTailRemote(unsigned), "an unsigned program is refused");
Check(!TailRemote.SignedByTailRemote(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe")), "someone else's signature is refused");

var steps = new HashSet<string>();
remote.Changed += () => { if (remote.Busy is { } b) steps.Add(b); };
await remote.InstallAsync();
Check(remote is { Installed: true, Problem: null }, "installed", remote.Problem);
Check(steps.IsSupersetOf(["fetching", "installing"]), "the page sees it happen", string.Join(", ", steps));
Check(!remote.On, "stays off after installing");
Check(Directory.GetFiles(folder, "TailRemote-*").Length == 0, "the installer is cleaned up");
using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) Check(run?.GetValue("TailRemote") is null, "doesn't start with Windows");
if (!remote.Installed) return failed;

await remote.TurnAsync(true);
Check(remote is { On: true, Problem: null }, "on", remote.Problem);
Check(remote.Status is { Wifi.On: false, Service: false }, "closed to the home network", remote.Status);
Check(Explain(remote.Status?.Problem ?? "").Help == "get", "says that Tailscale is missing", remote.Status?.Problem);
await remote.WifiAsync(true, 7455);
Check(remote is { Problem: null, Status.Wifi: { On: true, Port: 7455 } } && remote.Status.Wifi.Code != "", "open to the home network", remote.Problem);
if (remote.Status?.Wifi.Address is { Length: > 0 } address)
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    Check((await http.GetStringAsync(address)).Contains("<html", StringComparison.OrdinalIgnoreCase), "a browser gets its page");
}
else Check(false, "an address for the home network");
var code = remote.Status?.Wifi.Code;
await remote.NewCodeAsync();
Check(remote.Problem is null && remote.Status?.Wifi.Code is { Length: > 0 } now && now != code, "a new code", remote.Problem);
await remote.WifiAsync(true, 80);
Check(remote.Problem is not null && remote.Status?.Wifi.Port == 7455, "a port it can't use");
await remote.TurnAsync(false);
Check(remote is { On: false, Problem: null } && Process.GetProcessesByName("TailRemote").Length == 0, "off, and nothing of it runs", remote.Problem);
await remote.WifiAsync(false, 7455);
await remote.TurnAsync(true);
Check(remote is { On: true, Status.Wifi.On: false }, "changed while off, and on again", remote.Problem);

// Reachable while Windows is locked
await remote.ServiceAsync(true);
Check(remote is { Problem: null, Status.Service: true }, "the Windows service", remote.Problem ?? remote.Status?.ToString());
await remote.ServiceAsync(false);
Check(remote is { Problem: null, On: true, Status.Service: false }, "and without it", remote.Problem ?? remote.Status?.ToString());
remote.Closing(restarts: true);
await remote.RefreshAsync();
Check(remote.On, "stays on while Grim restarts");
remote.Closing(restarts: false);
await remote.RefreshAsync();
Check(!remote.On, "off when Grim is quit");
Check(new RemoteControl(file, folder, run => run()).Settings is { Wifi: false, Port: 7455 }, "the choices are kept");
remote.Dispose();

using (var gone = Process.Start(new ProcessStartInfo(TailRemote.Find()!.Value.Program, "--setup --uninstall /VERYSILENT") { UseShellExecute = true })!) gone.WaitForExit(60_000);
Console.WriteLine(failed == 0 ? "All good" : $"{failed} failed");
return failed;
