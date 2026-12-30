using System.Diagnostics;
using System.Net;
using Drop;

// Started again by StartLiveAsync, the way Grim starts itself.
if (args is [NetMeter.Argument, var pipe]) return NetMeter.Run(pipe);

void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
    if (!ok) Environment.Exit(1);
}

// ---- what counts as the internet
bool Out(string address) => NetMeter.Public(IPAddress.Parse(address).GetAddressBytes());
foreach (var a in new[] { "8.8.8.8", "140.82.121.3", "172.32.0.1", "100.128.0.1", "2606:4700::1111", "::ffff:8.8.8.8" }) Check(Out(a), $"{a} is on the internet");
foreach (var a in new[] { "0.0.0.0", "10.1.2.3", "127.0.0.1", "192.168.1.5", "172.16.0.1", "172.31.9.9", "169.254.1.1", "100.64.0.1", "224.0.0.251", "255.255.255.255", "::1", "fe80::1", "fd00::1", "ff02::fb", "::ffff:192.168.1.5" })
    Check(!Out(a), $"{a} isn't");

byte[] Packet(int pid, int size, string to, string from) =>
    [.. BitConverter.GetBytes(pid), .. BitConverter.GetBytes(size), .. IPAddress.Parse(to).GetAddressBytes(), .. IPAddress.Parse(from).GetAddressBytes(), 1, 187, 200, 1];
Check(NetMeter.Read(10, Packet(77, 1200, "8.8.8.8", "192.168.1.5")) == (77, 1200, true), "sent, IPv4");
Check(NetMeter.Read(11, Packet(77, 900, "192.168.1.5", "8.8.8.8")) == (77, 900, false), "received, whichever way round the addresses are");
Check(NetMeter.Read(58, Packet(5, 60, "2606:4700::1111", "fd00::2")) == (5, 60, true), "sent, IPv6");
Check(NetMeter.Read(11, Packet(77, 900, "192.168.1.5", "192.168.1.9")) is null, "at home isn't counted");
Check(NetMeter.Read(12, Packet(77, 900, "8.8.8.8", "1.1.1.1")) is null && NetMeter.Read(10, new byte[10]) is null, "other events and short ones");
Check(NetUsage.Parse("10\t20\t5\tC:\\a b.exe") == (@"C:\a b.exe", 10, 20) && NetUsage.Parse("10\t20\t5\t") is ("Closed programs", 10, 20) && NetUsage.Parse("x") is null && NetUsage.Parse("-1\t0\t5\ta") is null, "the meter's lines");

// ---- Windows' record, in the shape it comes in
var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
var curl = Path.Combine(Environment.SystemDirectory, "curl.exe");
var sum = NetUsage.Sum([
    (curl.ToUpperInvariant(), "", 100, 10), (curl, "", 50, 5), (curl + " [service]", "", 1, 1),
    ("Contoso.Mail_8wekyb3d8bbwe", "Mail", 7, 0), ("Contoso.Web_8wekyb3d8bbwe", "", 0, 9), ("", "", 3, 3), ("nothing.exe", "", 0, 0)]);
Check(sum.Count == 4, "one row for each app that used something");
Check(sum.Single(a => a.Path is not null) is { Received: 151, Sent: 16 }, "a program's entries are added up");
Check(sum.Any(a => a.Name == "Mail") && sum.Any(a => a.Name == "Contoso.Web") && sum.Any(a => a.Name == "System"), "Store apps and Windows have names");

// ---- the real thing
using var usage = new NetUsage(run => { lock (typeof(NetMeter)) run(); });
await usage.LookAsync(7);
Console.WriteLine($"     record: {usage.Problem ?? usage.Used.Count + " apps"}");
Check(!usage.Busy && (usage.Used.Count > 0 || usage.Problem is not null), "Windows' record, or why not");

long top = 0;
usage.Speed += (received, _) => top = Math.Max(top, received);
usage.Watch(true);
var live = usage.StartLiveAsync();
for (var i = 0; i < 200 && usage.Live != "on" && !live.IsCompleted; i++) await Task.Delay(100);
Console.WriteLine($"     {usage.Live ?? usage.LiveProblem}");
Check(usage.Live == "on", "the meter runs");
var copy = Path.Combine(Path.GetTempPath(), "grim meter it's.exe");
File.Copy(curl, copy, true);
// Three times, each over in a second or less: Windows tells about packets when such a program is already gone.
long size = 0;
for (var i = 0; i < 3; i++)
{
    using var p = Process.Start(new ProcessStartInfo(copy, ["-sL", "-o", "NUL", "-m", "25", "-w", "%{size_download}", "https://codeload.github.com/alsh3la/grimdrop/zip/refs/heads/main"]) { RedirectStandardOutput = true })!;
    size += long.Parse(await p.StandardOutput.ReadToEndAsync());
    await Task.Delay(1200);
}
await Task.Delay(2500);
var app = usage.LiveApps.SingleOrDefault(a => a.Path?.EndsWith("grim meter it's.exe") == true);
// Windows hands over the last packets late on a busy PC. The meter must get quiet, but not at an exact moment.
for (var i = 0; i < 100 && app is not null && (app.NowReceived != 0 || app.NowSent != 0); i++) await Task.Delay(100);
Console.WriteLine($"     downloaded {size:N0}, counted {app?.Received:N0} received and {app?.Sent:N0} sent, fastest {top:N0} a second");
Console.WriteLine($"     all: {string.Join(", ", usage.LiveApps.Select(a => $"{a.Name} {a.Received:N0}/{a.Sent:N0}"))}");
Check(size > 300_000 && app is not null && app.Received >= size && app.Received < size * 1.3 + 300_000, "downloads are counted, for the right program");
Check(app!.Sent > 0 && app.Sent < app.Received, "what it sent too");
Check(app.NowReceived == 0 && app.NowSent == 0, $"quiet afterwards ({app.NowReceived}, {app.NowSent})");
Check(top > 0, "the speed of the PC");
var meters = () => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath)).Length;
Check(meters() == 2, "one meter");
usage.StopLive();
await live;
for (var i = 0; i < 50 && meters() > 1; i++) await Task.Delay(100);
Check(meters() == 1 && usage.Live is null && usage.LiveProblem is null, "stopping ends it");
Console.WriteLine("Internet use OK");
return 0;
