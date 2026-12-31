using System.Globalization;
using System.Text.Json;

namespace Drop;

/// The shutdown timer: shuts this PC down (or restarts it, puts it to sleep, locks it) after some hours and minutes, or at a time.
/// PowerWarning.cs shows a warning first. It ends with Grim, so nothing happens that nobody can see or stop.
/// Used on one thread (`run` brings the timer there); the choices are kept in powertimer.json.
public sealed class PowerTimer : IDisposable
{
    public static readonly string[] Actions = ["shutdown", "restart", "sleep", "lock"];
    public static readonly int[] Warnings = [1, 2, 5, 10, 15];
    private static readonly TimeSpan Longest = new(99, 59, 0);
    /// Longer than this without a look at the clock: the PC slept (or its clock was changed).
    private static readonly TimeSpan Slept = TimeSpan.FromMinutes(1);

    public sealed class Config
    {
        public string Action { get; set; } = "shutdown";
        /// "after" some hours and minutes, or "at" a time.
        public string How { get; set; } = "after";
        public int Hours { get; set; } = 1;
        public int Minutes { get; set; }
        public string At { get; set; } = "23:30";
        /// Minutes between the warning and the end.
        public int Warn { get; set; } = 2;
        public bool Sound { get; set; } = true;
        /// Wait for what Grim is doing, such as sending files.
        public bool WaitForWork { get; set; } = true;
        public bool WaitForGame { get; set; }
        /// Close apps that ask to save. Off: such an app can stop Windows from shutting down.
        public bool Force { get; set; }
    }

    private readonly string _file;
    private readonly Func<DateTimeOffset> _now;
    private readonly Timer? _clock;
    private DateTimeOffset _looked;
    private bool _over;

    public PowerTimer(string file, Action<Action> run, Func<DateTimeOffset>? now = null)
    {
        (_file, _now) = (file, now ?? (() => DateTimeOffset.UtcNow));
        try { Settings = JsonSerializer.Deserialize<Config>(File.ReadAllText(file)) ?? new(); }
        catch { Settings = new(); }
        var (s, or) = (Settings, new Config());
        if (!Actions.Contains(s.Action)) s.Action = or.Action;
        if (s.How is not ("after" or "at")) s.How = or.How;
        if (!Warnings.Contains(s.Warn)) s.Warn = or.Warn;
        if (!Length(s.Hours, s.Minutes, out _)) (s.Hours, s.Minutes) = (or.Hours, or.Minutes);
        if (!Clock(s.At, out _)) s.At = or.At;
        if (now is null) _clock = new Timer(_ => run(Tick), null, Timeout.Infinite, Timeout.Infinite);
    }

    public Config Settings { get; }
    /// When it happens; null while the timer is off.
    public DateTimeOffset? Due { get; private set; }
    public bool On => Due is not null;
    /// The warning shows: the last minutes.
    public bool Warning { get; private set; }
    /// The time is up, but this has to finish first.
    public string? Waiting { get; private set; }
    public TimeSpan Left => Due is { } due && due > _now() ? due - _now() : TimeSpan.Zero;

    public event Action? Changed;
    /// Every second of the warning.
    public event Action? Ticked;
    public event Action<string, string>? Notice;
    /// The time is up: the action, and whether apps are closed even if they ask to save.
    public Action<string, bool>? Go { get; set; }
    /// What Grim is doing that shouldn't be cut off, or null.
    public Func<string?>? Work { get; set; }
    /// The game that runs, or null.
    public Func<string?>? Game { get; set; }

    /// "Shuts down": for "Shuts down at 23:30".
    public static string Does(string action) => action switch { "restart" => "Restarts", "sleep" => "Goes to sleep", "lock" => "Locks", _ => "Shuts down" };

    // MARK: On and off

    /// Returns what is wrong with the time, or null when it's on.
    public string? Start(string how, int hours, int minutes, string at)
    {
        if (how == "at")
        {
            if (!Clock(at, out var time)) return "Choose a time first.";
            Begin(Next(time, _now().LocalDateTime));
            (Settings.How, Settings.At) = ("at", at);
        }
        else
        {
            if (!Length(hours, minutes, out var length)) return "Choose between 1 minute and 99 hours 59 minutes.";
            Begin(_now() + length);
            (Settings.How, Settings.Hours, Settings.Minutes) = ("after", hours, minutes);
        }
        Save();
        Log.Info("power", $"Timer: {Settings.Action} at {Due:u}");
        Tick();
        Changed?.Invoke();
        return null;
    }

    private void Begin(DateTimeOffset due)
    {
        (Due, Warning, Waiting, _looked) = (due, false, null, _now());
        _clock?.Change(1000, 1000);
    }

    public void Stop()
    {
        if (!On) return;
        End();
        Log.Info("power", "Timer turned off");
        Changed?.Invoke();
    }

    private void End()
    {
        (Due, Warning, Waiting) = (null, false, null);
        _clock?.Change(Timeout.Infinite, Timeout.Infinite);
    }

    /// More time. While it waits for something, that counts from now.
    public void Add(int minutes)
    {
        if (Due is not { } due || minutes < 1) return;
        var now = _now();
        due = (due > now ? due : now).AddMinutes(minutes);
        Begin(due - now > Longest ? now + Longest : due);
        Tick();
        Changed?.Invoke();
    }

    /// Now, whatever is going on: someone pressed the button.
    public void Now()
    {
        if (On) Finish();
    }

    /// A choice; it also counts for a timer that is on.
    public void Set(string key, string text, int number, bool on)
    {
        switch (key)
        {
            case "action" when Actions.Contains(text): Settings.Action = text; break;
            case "warn" when Warnings.Contains(number): Settings.Warn = number; break;
            case "sound": Settings.Sound = on; break;
            case "waitForWork": Settings.WaitForWork = on; break;
            case "waitForGame": Settings.WaitForGame = on; break;
            case "force": Settings.Force = on; break;
        }
        Save();
        Tick();
        Changed?.Invoke();
    }

    // MARK: The clock

    /// Every second while it's on.
    public void Tick()
    {
        if (_over || Due is not { } due) return;
        var now = _now();
        var away = (now - _looked).Duration();
        _looked = now;
        var warn = TimeSpan.FromMinutes(Settings.Warn);
        // The PC slept through its time: it must not go down just as someone wakes it.
        if (away > Slept && (Waiting is not null || now >= due - warn))
        {
            End();
            Notice?.Invoke("The shutdown timer is off", "Its time came while the PC was asleep, so nothing happened.");
            Log.Info("power", "Timer missed its time");
            Changed?.Invoke();
            return;
        }
        if (Waiting is null && now < due - warn)
        {
            if (Warning) { Warning = false; Changed?.Invoke(); }       // a shorter warning was chosen
            return;
        }
        if (Waiting is not null || now >= due)
        {
            var reason = Reason();
            if (reason is not null)
            {
                if (reason == Waiting) return;
                (Waiting, Warning) = (reason, false);
                Log.Info("power", $"Timer waits: {reason}");
                Changed?.Invoke();
                return;
            }
            if (Waiting is null) { Finish(); return; }
            (Waiting, Due) = (null, now + warn);                       // it's done: a whole warning again
        }
        if (!Warning) { Warning = true; Changed?.Invoke(); }
        Ticked?.Invoke();
    }

    /// Why the PC has to stay on a little longer, or null. Locking stops nothing.
    private string? Reason() => Settings.Action == "lock" ? null
        : Settings.WaitForWork && Work?.Invoke() is { } work ? work
        : Settings.WaitForGame && Game?.Invoke() is { } game ? $"{game} is running" : null;

    private void Finish()
    {
        End();
        Log.Info("power", $"Timer: {Settings.Action}");
        Changed?.Invoke();
        Go?.Invoke(Settings.Action, Settings.Force);
    }

    /// The next time the clock shows this: today, or tomorrow.
    public static DateTimeOffset Next(TimeOnly time, DateTime now)
    {
        var at = DateTime.SpecifyKind(now.Date, DateTimeKind.Local) + time.ToTimeSpan();
        return new(at > now ? at : at.AddDays(1));
    }

    private static bool Clock(string? text, out TimeOnly time) => TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    private static bool Length(int hours, int minutes, out TimeSpan length)
    {
        length = hours is < 0 or > 99 || minutes is < 0 or > 59 ? default : new TimeSpan(hours, minutes, 0);
        return length > TimeSpan.Zero;
    }

    private void Save()
    {
        try { File.WriteAllText(_file, JsonSerializer.Serialize(Settings)); }
        catch (Exception ex) { Log.Warn("power", $"The shutdown timer's choices aren't saved: {ex.Message}"); }
    }

    public void Dispose()
    {
        _over = true;
        _clock?.Dispose();
    }
}
