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
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // One Grim per user: a second launch just brings the running one to the front.
        _instance = new Mutex(true, @"Local\Grim.Drop.Instance", out var isFirst);
        if (!isFirst)
        {
            try { EventWaitHandle.OpenExisting(@"Local\Grim.Drop.Show").Set(); } catch { }
            Environment.Exit(0);
            return;
        }
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Grim.Drop.Show");

        _window = new MainWindow();
        var window = _window;
        ThreadPool.RegisterWaitForSingleObject(_showSignal,
            (_, _) => window.DispatcherQueue.TryEnqueue(window.ShowWindow), null, Timeout.Infinite, executeOnlyOnce: false);

        // Started with Windows (--tray): stay in the tray until clicked.
        if (!Environment.GetCommandLineArgs().Contains("--tray")) _window.Activate();
    }
}
