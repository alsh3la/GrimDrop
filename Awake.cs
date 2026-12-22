using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace Drop;

/// Keeps the PC from going to sleep (like PowerToys Awake): for a while, until transfers finish, or until an app
/// (a download manager, the VM, a render) closes. Uses SetThreadExecutionState on the UI thread, which Windows
/// drops automatically if Grim quits, so the PC can never be left awake by accident.
public sealed class Awake : IDisposable
{
    private const uint EsContinuous = 0x80000000, EsSystemRequired = 0x1, EsDisplayRequired = 0x2;

    private readonly DispatcherQueue _ui;
    private readonly Func<bool> _transfersActive;
    private readonly DispatcherQueueTimer _timer;
    private DateTime _idleSince = DateTime.MaxValue;

    public Awake(DispatcherQueue ui, Func<bool> transfersActive)
    {
        _ui = ui;
        _transfersActive = transfersActive;
        _timer = ui.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(15);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Check();
    }

    public event Action? Changed;
    public event Action<string, string>? Notice;

    /// "off", "timer", "transfers", "app" or "always".
    public string Mode { get; private set; } = "off";
    public DateTime? Until { get; private set; }
    public string? App { get; private set; }
    public bool KeepScreenOn { get; private set; }
    public bool IsOn => Mode != "off";
    /// Something in Grim needs the PC awake right now (the music bot). Separate from the user's own choice above:
    /// it comes and goes by itself and never changes Mode.
    public string? Hold { get; private set; }

    public string Description => Mode switch
    {
        "timer" => $"Awake until {Until:t}",
        "transfers" => "Awake until transfers finish",
        "app" => $"Awake while {App} is running",
        "always" => "Awake until you turn it off",
        _ => Hold is null ? "Off — Windows sleeps as usual" : $"Awake while {Hold}",
    };

    public void ForMinutes(int minutes) => Start("timer", until: DateTime.Now.AddMinutes(minutes));
    public void UntilTransfersFinish() => Start("transfers");
    public void WhileAppRuns(string processName) => Start("app", app: processName);
    public void Always() => Start("always");

    public void SetKeepScreenOn(bool on)
    {
        KeepScreenOn = on;
        if (IsOn) Apply();
        Changed?.Invoke();
    }

    public void Stop(string? why = null)
    {
        if (!IsOn) return;
        Mode = "off";
        Until = null;
        App = null;
        _timer.Stop();
        Apply();
        Log.Info("awake", why ?? "Stopped");
        if (why is not null) Notice?.Invoke("Keep awake ended", why + (Hold is null ? " The PC can sleep again." : $" Still awake while {Hold}."));
        Changed?.Invoke();
    }

    public void SetHold(string? why)
    {
        if (Hold == why) return;
        Hold = why;
        Apply();
        Log.Info("awake", why is null ? "Hold released" : $"Awake while {why}");
        Changed?.Invoke();
    }

    private void Start(string mode, DateTime? until = null, string? app = null)
    {
        Mode = mode;
        Until = until;
        App = app;
        _idleSince = DateTime.MaxValue;
        Apply();
        _timer.Start();
        Log.Info("awake", Description);
        Changed?.Invoke();
    }

    private void Apply()
    {
        var flags = EsContinuous | (IsOn || Hold is not null ? EsSystemRequired : 0) | (IsOn && KeepScreenOn ? EsDisplayRequired : 0);
        if (_ui.HasThreadAccess) SetThreadExecutionState(flags);
        else _ui.TryEnqueue(() => SetThreadExecutionState(flags));
    }

    private void Check()
    {
        switch (Mode)
        {
            case "timer" when Until is { } until && DateTime.Now >= until:
                Stop("Time's up.");
                break;
            case "transfers":
                // Ends one minute after the last transfer, so a short gap between files doesn't end it.
                if (_transfersActive()) _idleSince = DateTime.MaxValue;
                else if (_idleSince == DateTime.MaxValue) _idleSince = DateTime.Now;
                else if (DateTime.Now - _idleSince > TimeSpan.FromMinutes(1)) Stop("Transfers finished.");
                break;
            case "app" when App is { } app:
                var running = Process.GetProcessesByName(app);
                var any = running.Length > 0;
                foreach (var p in running) p.Dispose();
                if (!any) Stop($"{app} closed.");
                break;
        }
    }

    /// Apps with a window, for "while this app runs" (process names, without .exe).
    public static List<string> RunningApps()
    {
        var session = Process.GetCurrentProcess().SessionId;
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.SessionId == session && p.MainWindowHandle != IntPtr.Zero && p.Id != Environment.ProcessId)
                        names.Add(p.ProcessName);
                }
                catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
            }
        }
        return names.ToList();
    }

    public void Dispose()
    {
        _timer.Stop();
        SetThreadExecutionState(EsContinuous);
    }

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
}
