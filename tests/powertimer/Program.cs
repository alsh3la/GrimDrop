using Drop;

int passed = 0, failed = 0;
void Check(string what, bool ok, object? got = null)
{
    if (ok) { passed++; return; }
    failed++;
    Console.WriteLine($"FAILED  {what}{(got is null ? "" : $"  (got {got})")}");
}

var folder = Directory.CreateTempSubdirectory("grim-powertimer").FullName;
var file = Path.Combine(folder, "powertimer.json");
var now = new DateTimeOffset(2026, 12, 31, 20, 0, 0, TimeSpan.Zero);
string? work = null, game = null;
var went = new List<string>();
var told = 0;

PowerTimer Make()
{
    var t = new PowerTimer(file, run => run(), () => now) { Work = () => work, Game = () => game, Go = (action, force) => went.Add(action + (force ? " force" : "")) };
    t.Notice += (_, _) => told++;
    return t;
}
// Every second, as in Grim.
void Pass(PowerTimer t, TimeSpan time) { for (var end = now + time; now < end;) { now = now.AddSeconds(1); t.Tick(); } }
TimeSpan Min(double m) => TimeSpan.FromMinutes(m);

// The whole way
var timer = Make();
Check("off at first", !timer.On);
Check("nothing isn't a time", timer.Start("after", 0, 0, "") is not null && timer.Start("after", 1, 60, "") is not null && timer.Start("after", 100, 0, "") is not null && timer.Start("after", -1, 5, "") is not null && !timer.On);
Check("1 h 30 min", timer.Start("after", 1, 30, "") is null && timer.Left == Min(90), timer.Left);
Pass(timer, Min(87.9)); Check("no warning yet", timer is { On: true, Warning: false });
Pass(timer, Min(0.2)); Check("the warning, 2 minutes before", timer.Warning);
Pass(timer, Min(1.8)); Check("still not", went.Count == 0 && timer.On);
Pass(timer, Min(0.2)); Check("shuts down once, without force", string.Join(",", went) == "shutdown" && !timer.On && !timer.Warning, string.Join(",", went));
Pass(timer, Min(5)); Check("and not again", went.Count == 1);

// Cancel and more time, both during the warning
went.Clear();
timer.Start("after", 0, 1, ""); Check("shorter than the warning: it shows at once", timer.Warning);
timer.Add(10); Check("10 more minutes takes the warning away", !timer.Warning && timer.Left == Min(11), timer.Left);
Pass(timer, Min(9.5)); Check("it comes back", timer.Warning);
timer.Stop(); Pass(timer, Min(10)); Check("cancelled means nothing happens", went.Count == 0 && !timer.On && !timer.Warning);
timer.Add(10); timer.Now(); Check("nothing without a timer", went.Count == 0 && !timer.On);

// Waiting for Grim's work, then a whole warning again
timer.Set("force", "", 0, true); timer.Set("action", "restart", 0, false);
timer.Start("after", 0, 5, ""); work = "files are being sent";
Pass(timer, Min(6)); Check("waits", timer.Waiting == work && !timer.Warning && went.Count == 0, timer.Waiting);
Pass(timer, Min(60)); Check("as long as it takes", timer.On && went.Count == 0);
work = null; Pass(timer, TimeSpan.FromSeconds(1)); Check("then warns again", timer is { Waiting: null, Warning: true } && timer.Left == Min(2), timer.Left);
Pass(timer, Min(2)); Check("restarts, with force", string.Join(",", went) == "restart force", string.Join(",", went));
went.Clear(); work = "files are being sent"; timer.Set("waitForWork", "", 0, false);
timer.Start("after", 0, 1, ""); Pass(timer, Min(1)); Check("doesn't wait when told not to", went.Count == 1); work = null;
went.Clear(); game = "Racer"; timer.Start("after", 0, 1, ""); Pass(timer, Min(1)); Check("a game doesn't hold it", went.Count == 1);
went.Clear(); timer.Set("waitForGame", "", 0, true); timer.Start("after", 0, 1, ""); Pass(timer, Min(1)); Check("unless chosen", timer.Waiting == "Racer is running" && went.Count == 0, timer.Waiting);
timer.Set("action", "lock", 0, false); Pass(timer, Min(2.1)); Check("locking waits for nothing", string.Join(",", went) == "lock force", string.Join(",", went));
went.Clear(); timer.Set("action", "sleep", 0, false); timer.Start("after", 0, 1, ""); Pass(timer, Min(1)); timer.Now(); Check("now is now, whatever runs", went.Count == 1 && !timer.On); game = null;

// The PC slept
went.Clear();
timer.Start("after", 1, 0, ""); Pass(timer, Min(5)); now += Min(120); timer.Tick();
Check("asleep at its time: off, and says so", !timer.On && went.Count == 0 && told == 1);
timer.Start("after", 3, 0, ""); Pass(timer, Min(5)); now += Min(30); timer.Tick(); Check("asleep before: goes on", timer.On && told == 1);
timer.Stop();

// At a time
var day = new DateTime(2026, 12, 31, 22, 0, 0);
Check("later today", PowerTimer.Next(new(23, 30), day).LocalDateTime == day.Date.AddHours(23.5));
Check("already over: tomorrow", PowerTimer.Next(new(22, 0), day).LocalDateTime == day.Date.AddDays(1).AddHours(22));
Check("not a time", timer.Start("at", 0, 0, "25:00") is not null && timer.Start("at", 0, 0, "") is not null && !timer.On);
Check("at 06:15", timer.Start("at", 0, 0, "06:15") is null && timer.Due!.Value.LocalDateTime.TimeOfDay == new TimeSpan(6, 15, 0) && timer.Left <= TimeSpan.FromDays(1));

// What is kept: the choices, never a running timer
timer.Set("warn", "", 10, false); timer.Set("warn", "", 7, false); timer.Set("action", "explode", 0, false);
timer = Make();
Check("the choices are back, the timer isn't", !timer.On && timer.Settings is { Action: "sleep", Warn: 10, How: "at", At: "06:15", Force: true, WaitForGame: true, WaitForWork: false });
File.WriteAllText(file, """{"Action":"format","How":"x","Hours":-3,"Minutes":900,"At":"soon","Warn":0}""");
timer = Make();
Check("a broken file is repaired", timer.Settings is { Action: "shutdown", How: "after", Hours: 1, Minutes: 0, At: "23:30", Warn: 2 });

Directory.Delete(folder, true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
