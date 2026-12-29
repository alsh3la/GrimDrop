using Microsoft.UI.Xaml;

namespace Drop;

public partial class App : Application
{
    private MainWindow? _window;
    private Mutex? _instance;
    private EventWaitHandle? _showSignal;

    public App()
    {
        InitializeComponent();
        // Crashes and errors nobody awaited end up in the log (Settings › Diagnostics).
        UnhandledException += (_, e) => Log.Error("crash", e.Message, e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("crash", "Unhandled exception", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("task", "Unobserved task exception", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Started by an update: wait for the old Grim to close so this one can take its place.
        var argv = Environment.GetCommandLineArgs();
        var after = Array.IndexOf(argv, "--after-update");
        if (after >= 0 && after + 1 < argv.Length && int.TryParse(argv[after + 1], out var oldPid))
        {
            try { using var old = System.Diagnostics.Process.GetProcessById(oldPid); old.WaitForExit(20_000); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        }

        // A newer Grim.exe takes the installed one's place, an older one opens it, and an older one that's still running closes.
        if (AppInstall.HandOver(argv)) { Environment.Exit(0); return; }

        // One Grim per user: a second launch just brings the running one to the front.
        _instance = new Mutex(true, @"Local\Grim.Drop.Instance", out var isFirst);
        if (!isFirst)
        {
            try { EventWaitHandle.OpenExisting(@"Local\Grim.Drop.Show").Set(); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
            Environment.Exit(0);
            return;
        }
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Grim.Drop.Show");

        Log.Info("app", $"Grim {Log.Version} started{(Environment.GetCommandLineArgs().Contains("--tray") ? " in the tray" : "")}");
        // A setup chosen in Settings › Backup goes in now, before anything reads its settings.
        SetupBackup.ApplyPending(AppPaths.Data, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        _window = new MainWindow();
        if (SetupBackup.Error is { } notRestored) _window.Session.LastError = notRestored;
        var window = _window;
        ThreadPool.RegisterWaitForSingleObject(_showSignal,
            (_, _) => window.DispatcherQueue.TryEnqueue(window.ShowWindow), null, Timeout.Infinite, executeOnlyOnce: false);

        AppInstall.OnQuitRequest(() => window.DispatcherQueue.TryEnqueue(window.Quit));
        _ = Task.Run(AppInstall.RepairLinks);

        // Started with Windows (--tray): stay in the tray until clicked.
        if (!Environment.GetCommandLineArgs().Contains("--tray")) _window.Activate();
    }
}
