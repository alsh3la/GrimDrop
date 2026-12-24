using System.Diagnostics;
using Drop;

void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
    if (!ok) Environment.Exit(1);
}

int Run(string exe, params string[] args)
{
    using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false })!;
    p.WaitForExit();
    return p.ExitCode;
}

// A folder name with a space, Arabic, brackets and an apostrophe; two copies of curl as the programs.
var root = Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? AppContext.BaseDirectory, "net block [لعبة] it's");
var inner = Path.Combine(root, "launcher");
Directory.CreateDirectory(inner);
string one = Path.Combine(root, "one.exe"), two = Path.Combine(inner, "two.exe"), system = Path.Combine(Environment.SystemDirectory, "curl.exe");
File.Copy(system, one, true);
File.Copy(system, two, true);
bool Online(string exe) => Run(exe, "-s", "-o", "NUL", "-m", "15", "https://github.com") == 0;
NetBlock.Blocked? Row(string path) => NetBlock.List().FirstOrDefault(b => b.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

if (NetBlock.FirewallOff())
{
    Run("netsh", "advfirewall", "set", "allprofiles", "state", "on");
    Check(!NetBlock.FirewallOff(), "sees that the firewall is on again");
}
Check(Online(one) && Online(two), "both programs reach the internet");
var others = NetBlock.List().Count;
var block = new NetBlock(run => run());

await block.BlockAsync(one);
Console.WriteLine("     " + block.Result);
Check(!block.Failed && Row(one) is { Grim: true, Folder: false }, "the program is in the list");
Check(!Online(one) && Online(two), "only that program is offline");
await block.BlockAsync(one);
Check(block.Result!.Contains("already") && Row(one) is not null, "blocking it again changes nothing");

await block.BlockAsync(root);
Console.WriteLine("     " + block.Result);
Check(!block.Failed && Row(root) is { Folder: true, Programs: 1 } && !Online(two), "the folder takes the rest");
await block.AllowAsync(root);
Check(!block.Failed && Row(root) is null && Online(two) && !Online(one), "allowing the folder leaves the program blocked by itself");
await block.AllowAsync(one);
Check(!block.Failed && Row(one) is null && Online(one), "allowed again");

// What an older script would have made, and rules that aren't a full block
Run("netsh", "advfirewall", "firewall", "add", "rule", "name=old script", "dir=out", $"program={two}", "action=block");
Run("netsh", "advfirewall", "firewall", "add", "rule", "name=one port", "dir=out", $"program={one}", "action=block", "protocol=TCP", "remoteport=81");
Check(Row(two) is { Grim: false }, "a block from another script is listed");
Check(Row(one) is null, "a rule for one port isn't");
await block.AllowAsync(two);
Check(!block.Failed && Row(two) is null && Online(two), "and can be allowed here");

foreach (var path in new[] { system, Environment.SystemDirectory, @"C:\" })
{
    await block.BlockAsync(path);
    Check(block.Failed && block.Result!.StartsWith("Windows' own"), $"{path} is refused");
}
Check(NetBlock.List().Count == others, "nothing is left behind");
Console.WriteLine("Internet block OK");
