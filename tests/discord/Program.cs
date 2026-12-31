using System.Diagnostics;
using Drop;

// A made-up token: everything runs for real until Discord says no to it.
var secret = new string('a', 38);
var Fake = $"{new string('M', 26)}.{new string('b', 6)}.{secret}";
if (Directory.Exists(DiscordMusic.Folder)) throw new Exception($"{DiscordMusic.Folder} is in use: not touching it.");

void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
    if (!ok) Environment.Exit(1);
}

async Task Until(Func<bool> done, int seconds, string what)
{
    var clock = Stopwatch.StartNew();
    while (!done() && clock.Elapsed.TotalSeconds < seconds) await Task.Delay(100);
    Check(done(), $"{what} ({clock.Elapsed.TotalSeconds:0.0} s)");
}

int Children() => Process.GetProcessesByName("python").Count(p => { try { return p.MainModule!.FileName.StartsWith(DiscordMusic.Folder, StringComparison.OrdinalIgnoreCase); } catch { return false; } });

var bot = new DiscordMusic(run => run(), () => false);
Check(bot.SetToken("not a token").StartsWith('⚠') && !bot.HasToken, "a wrong token is refused");

// The folder the bot used before
var old = Directory.CreateTempSubdirectory("old-bot").FullName;
Directory.CreateDirectory(Path.Combine(old, "GrimMusic"));
File.WriteAllText(Path.Combine(old, "GrimMusic", ".env"), $"DISCORD_TOKEN={Fake}\n");
File.WriteAllBytes(Path.Combine(old, "GrimMusic", "playlists.db"), []);
var notices = new List<string>();
bot.Notice += (_, text) => notices.Add(text);
Check(!bot.Import(old).StartsWith('⚠') && File.Exists(Path.Combine(DiscordMusic.Folder, "data", "playlists.db")), "token and playlists taken from the old folder");
Check(!File.ReadAllText(Path.Combine(DiscordMusic.Folder, "token.bin")).Contains(secret), "the token is encrypted");

await Until(() => !bot.IsOn, 300, "set up, started, and Discord answered");
foreach (var line in bot.LogLines) Console.WriteLine("     " + line);
Check(bot.Failed && bot.Detail!.Contains("refused") && notices.Count == 1, "says that Discord refused the token");
Check(!string.Join("\n", bot.LogLines).Contains(secret), "the token isn't in the log");

// A stand-in for bot.py that waits like the real one, to try on, off and quitting.
var source = Path.Combine(AppContext.BaseDirectory, "DiscordBot", "bot.py");
File.Move(source, source[..^6] + "real_bot.py");
File.WriteAllText(source, """
    import json, os, subprocess, sys, threading
    from real_bot import when_asked, when_told
    told = threading.Event()
    when_told(os.environ["GRIM_STOP"], told.set)
    if os.environ.get("CRASH"): sys.exit(9)
    when_asked(lambda ask: print("@grim-said " + json.dumps({"text": "did " + ask["do"] + " " + ask["text"]}), flush=True))
    helper = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(600)"])
    print("@grim " + json.dumps({"name": "أ", "servers": 1, "playing": [{"title": "أغنية"}]}), flush=True)
    told.wait()
    print("left properly", flush=True)
    """);
bot.Start();
await Until(() => bot.Phase == "on", 30, "starts again without a new setup");
Check(bot.Playing && bot.State!["name"]!.GetValue<string>() == "أ", "Arabic arrives whole");
Console.WriteLine($"     memory while waiting (without Discord): {bot.Memory / 1048576} MB");
var answers = new List<string>();
bot.Said += answers.Add;
Check(bot.Tell(new System.Text.Json.Nodes.JsonObject { ["do"] = "play", ["text"] = "أغنية ثانية" }), "the page can ask the bot for something");
await Until(() => answers.Contains("did play أغنية ثانية"), 10, "and the bot hears it whole and answers");
Check(Children() == 2, "the bot and its helper are running");
await bot.StopAsync();
Check(!bot.Tell(new System.Text.Json.Nodes.JsonObject { ["do"] = "skip" }), "a bot that is off can't be asked");
Check(bot.LogLines.Any(l => l == "left properly"), "it stops properly when told");
await Until(() => Children() == 0, 5, "nothing is left behind");

bot.Start();
await Until(() => bot.Phase == "on", 30, "on again");
bot.Dispose();
await Until(() => Children() == 0, 5, "quitting Grim ends it");

Environment.SetEnvironmentVariable("CRASH", "1");
var again = new DiscordMusic(run => run(), () => false);        // it was on when Grim closed
Check(again.IsOn, "comes back with Grim");
await Until(() => again.Phase == "waiting", 60, "a bot that falls is started again");
Check(again.Detail!.Contains("Trying again in 5 seconds"), "after a short pause");
again.Dispose();
Console.WriteLine("Discord bot OK");
