using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using System.Security.Principal;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Drop;

public sealed partial class MainWindow : Window
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly TrayIcon _tray;
    private readonly WebBridge _bridge;
    private bool _quitting;
    private bool _active;

    public DropSession Session { get; }
    public Maintenance Maintenance { get; }
    public NetBlock NetBlock { get; }
    public NetUsage NetUsage { get; }
    public Converter Converter { get; }
    public AppManager Apps { get; }
    public MyApps MyApps { get; }
    public TextShortcuts TextShortcuts { get; }
    private readonly TextShortcutKeys _shortcutKeys;
    public GitDashboard Git { get; }
    public FileLibrary Files { get; }
    private readonly FileReader _fileReader;
    public GameLibrary Games { get; }
    public Updater Updater { get; }
    /// PS Music Bot: friends' start requests and tray start/stop (MusicBotLink.cs).
    public MusicBotLink MusicBot { get; }
    public DiscordMusic DiscordMusic { get; }
    public Spotlight Spotlight { get; }
    public Shelf Shelf { get; }
    public PhoneSpeaker Speaker { get; }
    public WebBridge Bridge => _bridge;
    public Microphone Mic { get; }
    public TextGrab Grab { get; }
    public Capture Capture { get; }
    public ScreenTranslate Translate { get; }
    public Awake Awake { get; }
    public AddOns AddOns { get; }
    public PowerTimer PowerTimer { get; }
    private readonly PowerWarning _powerWarning;
    public Displays Displays { get; } = new();
    public RemoteControl Remote { get; }
    public Vault Vault { get; }

    public MainWindow()
    {
        Session = new DropSession(DispatcherQueue);
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = ColorHelper.FromArgb(255, 0xC2, 0xC2, 0xCA);
        bar.ButtonHoverBackgroundColor = ColorHelper.FromArgb(28, 255, 255, 255);
        bar.ButtonHoverForegroundColor = Colors.White;
        bar.ButtonPressedBackgroundColor = ColorHelper.FromArgb(44, 255, 255, 255);

        // Windows 11 draws a dark 1 px frame around the window; tint it to match the page.
        var hwnd = WindowNative.GetWindowHandle(this);
        int dark = 1;
        DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        ApplyTheme();
        Session.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DropSession.Theme)) ApplyTheme(); };

        // Started with Windows as "Drop" before the rename: move the entry to Grim (and this exe).
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            if (run?.GetValue("Drop") is string) StartWithWindows = true;
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }

        AppWindow.Resize(new SizeInt32(1240, 800));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Grim.ico");
        AppWindow.SetIcon(icon);

        // Closing the window keeps Grim running in the tray; "Quit Grim" in the tray menu really quits.
        _tray = new TrayIcon(WindowNative.GetWindowHandle(this), TrayIconPath(), $"Grim · {Session.DeviceName}");
        _tray.OpenRequested += ShowWindow;
        _tray.ToggleClipboardRequested += () => Session.ClipboardSync = !Session.ClipboardSync;
        _tray.QuitRequested += Quit;
        Mic = new Microphone(DispatcherQueue, WindowNative.GetWindowHandle(this));
        _tray.ToggleMicRequested += Mic.Toggle;
        _tray.IsMicMuted = () => Mic.IsMuted;
        Awake = new Awake(DispatcherQueue, () => Session.Transfers.Any(t => t.IsActive));
        Awake.Notice += (title, text) => Notify(title, text, ShowWindow);
        _tray.KeepAwakeRequested += () => { if (Awake.IsOn) Awake.Stop(); else Awake.ForMinutes(60); };
        _tray.IsAwake = () => Awake.IsOn;
        PowerTimer = new PowerTimer(AppPaths.File("powertimer.json"), run => DispatcherQueue.TryEnqueue(() => run()))
        {
            Work = WhatWouldBeCut, Game = () => Session.Boost.ActiveGame, Go = (action, force) => _ = PowerNowAsync(action, force),
        };
        PowerTimer.Notice += (title, text) => { if (Session.Notifications) _tray.Notify(title, text, ShowWindow); };
        PowerTimer.Changed += HoldAwake;
        _powerWarning = new PowerWarning(PowerTimer, () => Session.Accent);
        Session.ShutdownCancelled += PowerTimer.Stop;
        _tray.PowerTimerRequested += () => { if (PowerTimer.On) PowerTimer.Stop(); else { ShowWindow(); _bridge?.OpenPowerTimer(); } };
        _tray.PowerTimerState = () => PowerTimer.Due is not { } due ? null : PowerTimer.Waiting is { } why ? $"Shutdown timer waits: {why}" : $"{PowerTimer.Does(PowerTimer.Settings.Action)} at {due.LocalDateTime:t}";
        Session.Boost.DisplayPresetRequested += preset => _ = Displays.GamePresetAsync(preset);
        Session.Boost.CandidateFound += name =>
            Notify("Is this a game?", $"{name} is keeping the GPU busy. Open Grim › Game Boost to add it as a game.", ShowWindow);
        Grab = new TextGrab(DispatcherQueue, WindowNative.GetWindowHandle(this));
        Grab.Notice += (title, text) => Notify(title, text, ShowWindow);
        Grab.HideWindow = async hide =>
        {
            if (hide) { AppWindow.Hide(); await Task.Delay(250); }    // let the window disappear before the screen freezes
            else ShowWindow();
        };
        Capture = new Capture(DispatcherQueue, WindowNative.GetWindowHandle(this)) { HideWindow = Grab.HideWindow, Game = () => Session.Boost.ActiveGame };
        Capture.Notice += (title, text, path) => Notify(title, text, path is null ? ShowWindow : () => ShowInFolder(path));
        Capture.Changed += HoldAwake;
        Translate = new ScreenTranslate(DispatcherQueue, WindowNative.GetWindowHandle(this), AppPaths.File("translate.json"), AppPaths.File("Translate")) { HideWindow = Grab.HideWindow, Look = () => (Session.Theme, Session.Accent) };
        Translate.Notice += (title, text) => Notify(title, text, () => { ShowWindow(); _bridge?.Navigate("translate"); });
        _tray.ScreenshotRequested += () => _ = Capture.ShootAsync();
        _tray.RecordRequested += () => _ = Capture.RecordAsync();
        _tray.IsRecording = () => Capture.Now == Capture.Phase.On;
        _tray.IsClipboardSyncOn = () => Session.ClipboardSync;
        AppWindow.Closing += (sender, args) =>
        {
            if (_quitting) return;
            args.Cancel = true;
            sender.Hide();
            _bridge?.VaultHidden();
        };

        Activated += (_, e) => _active = e.WindowActivationState != WindowActivationState.Deactivated;
        Session.FileReceived += (path, peer) =>
            Notify($"Received from {peer}", Path.GetFileName(path), () => ShowInFolder(path));
        Session.ClipReceived += (peer, text) =>
            Notify($"Text from {peer}", text.ReplaceLineEndings(" "), ShowWindow);

        Session.Boost.Notice += (title, text) => Notify(title, text, ShowWindow);
        // A countdown's alert shows even with the window in front.
        Session.Countdowns.Notice += (title, text) => { if (Session.Notifications) _tray.Notify(title, text, () => { ShowWindow(); _bridge?.Navigate("countdowns"); }); };
        Session.Mic.Notice += (title, text) => DispatcherQueue.TryEnqueue(() => Notify(title, text, ShowWindow));
        Action<Action> ui = run => { if (DispatcherQueue.HasThreadAccess) run(); else DispatcherQueue.TryEnqueue(() => run()); };
        NetBlock = new NetBlock(ui);
        NetUsage = new NetUsage(ui);
        Apps = new AppManager(ui);
        Converter = new Converter(AppPaths.File("converter.json"), AppPaths.File("Converter"), ui);
        Converter.Notice += (title, text) => Notify(title, text, () => { ShowWindow(); _bridge?.Navigate("convert"); });
        Converter.Changed += HoldAwake;
        TextShortcuts = new TextShortcuts(AppPaths.File("shortcuts.json"));
        _shortcutKeys = new TextShortcutKeys(TextShortcuts);
        Remote = new RemoteControl(AppPaths.File("remote.json"), AppPaths.File("TailRemote"), ui) { Game = () => GameGuard.GameRunning, Lock = () => PowerControl.Run("lock") };
        // Someone who sees the screen is told about even with the window in front.
        Remote.Notice += (title, text) => { if (Session.Notifications) _tray.Notify(title, text, () => { ShowWindow(); _bridge?.Navigate("remote"); }); };
        Remote.Changed += HoldAwake;
        Session.RemoteAsked = Remote.FromPhone;
        _tray.RemoteState = () => Remote.Installed ? Remote.On : null;
        _tray.RemoteRequested += () => _ = Remote.ToggleAsync();
        Maintenance = new Maintenance(DispatcherQueue, () => Session.Boost.ActiveGame is not null);
        Maintenance.Notice += (title, text) => Notify(title, text, ShowWindow);
        Files = new FileLibrary(() => Session.ReceiveDirectory);
        Session.FileReceived += Files.NoteReceived;
        Session.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DropSession.ReceiveDirectory)) Files.Apply(); };
        Files.Sorter.Moved += TellSorted;
        Files.Start();
        _fileReader = new FileReader(Files);
        Vault = new Vault(AppPaths.File("vault.json"), AppPaths.File("vault-pc.json"), AppPaths.File("VaultOpen"), RecycleBin.Windows,
            b => ProtectedData.Protect(b, null, DataProtectionScope.CurrentUser), b => ProtectedData.Unprotect(b, null, DataProtectionScope.CurrentUser))
        { Guarded = Files.Ops.Guarded, ScreenLocked = ScreenCapture.IsLocked };
        Vault.Changed += () => ui(HoldAwake);
        Games = new GameLibrary(Session.Boost);
        Git = new GitDashboard(DispatcherQueue);
        Git.Notice += (title, text) => Notify(title, text, ShowWindow);
        Updater = new Updater(DispatcherQueue);
        Updater.Notice += (title, text) => Notify(title, text, ShowWindow);
        Updater.WhyNotNow = WhyNotRestart;
        Updater.Restart = RestartInto;
        MusicBot = new MusicBotLink(DispatcherQueue) { PullClone = Git.PullFolderAsync, Library = PartyLibrary };
        Files.Changed += MusicBot.WriteLibrary;
        // A friend's request shows even with the window in front: clicking it starts the bot.
        MusicBot.Notice += (title, text, onClick) => _tray.Notify(title, text, onClick);
        // The music bot stops when Windows sleeps, so the PC stays awake while it's on (the screen may still turn off).
        MusicBot.Changed += HoldAwake;
        DiscordMusic = new DiscordMusic(run => DispatcherQueue.TryEnqueue(() => run()), () => Session.Boost.ActiveGame is not null);
        DiscordMusic.Notice += (title, text) => Notify(title, text, ShowWindow);
        DiscordMusic.Changed += HoldAwake;
        _tray.MusicBotState = () => MusicBot.Configured ? MusicBot.Online || MusicBot.Running : null;
        _tray.MusicBotRequested += () => { if (MusicBot.Online || MusicBot.Running) MusicBot.Stop(); else MusicBot.Start(); };
        Shelf = new Shelf(this, DispatcherQueue);
        Speaker = new PhoneSpeaker(DispatcherQueue);
        Speaker.Changed += () => Session.SetQuiet(Speaker.ConnectedId != null);
        Session.IncomingCall += peer => Notify($"Incoming call on {peer}", "Answer on the phone, or in Phone Link if it's set up.", ShowWindow);
        Session.SpeakerRequested += (peer, on) => { if (on) _ = Speaker.ConnectByNameAsync(peer); else Speaker.Disconnect(); };
        Spotlight = new Spotlight(this, DispatcherQueue);
        AddOns = new AddOns(this);
        MyApps = new MyApps(Spotlight.Search, AppPaths.File("apps.json"), ui);

        _bridge = new WebBridge(this, Web, Session);
        Session.InviteRequested = async (name, code) =>
        {
            ShowWindow();                               // the window may have started hidden in the tray
            return await _bridge.AskAsync(name, code);
        };
        Closed += (_, _) =>
        {
            AddOns.Dispose();
            Vault.Dispose();
            _shortcutKeys.Dispose();
            NetUsage.Dispose();
            Converter.Dispose();
            Remote.Closing(_restarts);
            Remote.Dispose();
            Mic.Dispose();
            MusicBot.Dispose();
            DiscordMusic.Dispose();
            _fileReader.Dispose();
            Files.Dispose();
            _powerWarning.Dispose();
            PowerTimer.Dispose();
            Awake.Dispose();
            Grab.Dispose();
            Capture.Dispose();
            Translate.Dispose();
            _tray.Dispose();
            _bridge.Dispose();
            Session.Dispose();
        };
        // Files dragged from Explorer: handled here as well as in the page, because the web view doesn't
        // always receive drops from outside the app. Duplicates from both paths are ignored in SendDropped.
        Web.AllowDrop = true;
        Web.AddHandler(UIElement.DragEnterEvent, new DragEventHandler(OnDragOver), true);
        Web.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnDragOver), true);
        Web.AddHandler(UIElement.DragLeaveEvent, new DragEventHandler((_, _) => _bridge.ShowDrag(false)), true);
        Web.AddHandler(UIElement.DropEvent, new DragEventHandler(OnDrop), true);
        if (IsElevated())
            Session.LastError = "Grim is running as administrator, so Windows blocks dragging files in from Explorer. " +
                                "Start Grim (or Visual Studio) normally to drag and drop. The Files and Folder buttons still work.";

        _ = _bridge.StartAsync();
        _ = AddOns.StartAsync();
        Remote.Start();
        _ = Session.StartAsync();
    }

    private const int DwmwaUseImmersiveDarkMode = 20, DwmwaBorderColor = 34, DwmwaCaptionColor = 35;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// Window frame colours for the theme. With the content extended into the title bar, Windows still paints
    /// a 1 px caption strip along the top edge; it gets the page colour so no dark line shows.
    private void ApplyTheme()
    {
        var black = Session.Theme == "black";
        var hwnd = WindowNative.GetWindowHandle(this);
        int border = black ? 0x00201C1C : 0x00392E2F;   // COLORREF 0x00BBGGRR → #1C1C20 / #2F2E39
        int caption = black ? 0x00000000 : 0x00080505;  // #000000 / #050508
        DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref border, sizeof(int));
        DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref caption, sizeof(int));
        var page = black ? Colors.Black : ColorHelper.FromArgb(255, 0x05, 0x05, 0x08);
        Root.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(page);
        Web.DefaultBackgroundColor = page;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = _bridge.VaultShown ? "Put in the vault" : _bridge.ConverterShown ? "Convert with Grim" : Session.IsReady ? "Send with Grim" : "Connect a device first";
        e.DragUIOverride.IsGlyphVisible = true;
        _bridge.ShowDrag(true);
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        _bridge.ShowDrag(false);
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            SendDropped(items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList());
        }
        catch (Exception ex) { Session.LastError = ex.Message; }
        finally { deferral.Complete(); }
    }

    private string _lastDrop = "";
    private long _lastDropTicks;

    /// Sends dropped files, converts them on the Converter page, or locks them away on the Vault page; the same set arriving twice within 2 s (page and window both saw the drop) goes once.
    public void SendDropped(List<string> paths)
    {
        if (paths.Count == 0) return;
        var key = string.Join("|", paths.Order(StringComparer.OrdinalIgnoreCase));
        var now = Environment.TickCount64;
        if (key == _lastDrop && now - _lastDropTicks < 2000) return;
        _lastDrop = key;
        _lastDropTicks = now;
        if (_bridge.VaultShown) _bridge.AddToVault(paths);
        else if (_bridge.ConverterShown) _bridge.AddToConverter(paths);
        else Session.Send(paths);
    }

    private static bool IsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    /// The tray shows the mark alone: a pale moon with the reaper cut out on a dark taskbar, a violet one on a light taskbar.
    private static string TrayIconPath()
    {
        var light = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            light = key?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", light ? "Grim-tray-light.ico" : "Grim-tray-dark.ico");
        return File.Exists(path) ? path : Path.Combine(AppContext.BaseDirectory, "Assets", "Grim.ico");
    }

    public void ShowWindow()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
    }

    private bool _restarts;

    /// After an update: start the new Grim.exe (it waits for this one to close) and quit.
    public void RestartInto(string exe)
    {
        var tray = AppWindow.IsVisible ? "" : " --tray";          // hidden in the tray stays hidden
        Process.Start(new ProcessStartInfo(exe, $"--after-update {Environment.ProcessId}{tray}") { UseShellExecute = false });
        _restarts = true;
        Quit();
    }

    /// Why an update shouldn't restart Grim right now, or null. Asked every minute while one is ready.
    /// The songs on this PC, for the music bot's /pc.
    private List<MusicBotLink.OwnSong> PartyLibrary()
    {
        var songs = new List<MusicBotLink.OwnSong>();
        for (var at = 0; at < 20_000; at += 500)
        {
            var some = Files.Index.List(new FileQuery("audio", Sort: "title", Descending: false, Offset: at, Limit: 500), null).Files;
            songs.AddRange(some.Where(f => !f.Cloud).Select(f => new MusicBotLink.OwnSong(f.Path, f.Facts?.Title is { Length: > 0 } t ? t : Path.GetFileNameWithoutExtension(f.Name),
                (int)(f.Facts?.Seconds ?? 0), f.Facts?.Artist ?? "", f.Facts?.Album ?? "")));
            if (some.Count < 500) break;
        }
        return songs;
    }

    private string? WhyNotRestart()
    {
        if (Session.Boost.ActiveGame is { } game) return $"{game} is running";
        if (Session.Transfers.Any(t => t.IsActive)) return "files are being sent";
        if (Session.Mic.ActivePeer is not null) return "the iPhone is this PC's microphone";
        if (Speaker.ConnectedId is not null) return "iPhone audio plays here";
        if (MusicBot.Running || MusicBot.Busy) return "the music bot is on";
        if (MusicBot.Fetching) return "the music bot's files are being fetched";
        if (DiscordMusic.Playing) return "music plays in Discord";
        if (_bridge?.PlaysSound == true) return "a song or video plays in Grim";
        if (Capture.Now != Capture.Phase.Off) return "the screen is being recorded";
        if (Remote.Guests.Count > 0 || Remote.Busy is not null) return "this PC is being controlled from another device";
        if (Awake.IsOn) return "Grim keeps the PC awake";
        if (PowerTimer.On) return "the shutdown timer is on";
        if (Maintenance.Busy is not null || Git.Busy is not null) return "Grim is working";
        if (Vault.Now == Vault.Phase.Open) return "the vault is open";
        if (Files.Ops.Progress is not null) return "files are being moved or copied";
        if (Apps.Updates.Busy == "updating" || Apps.Busy is not null) return "apps are being updated or uninstalled";
        if (Converter.Busy) return "files are being converted";
        if (AddOns.Busy is { } addOn) return addOn;
        if (NetUsage.Live is not null) return "Grim measures the internet use";
        // A window someone may be using: only after 10 minutes without mouse or keyboard.
        if (AppWindow.IsVisible && AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized } && IdleMinutes() < 10)
            return "the window is open";
        return null;
    }

    /// What a shutdown would cut off in Grim, or null. The timer waits for it.
    private string? WhatWouldBeCut() =>
        Session.Transfers.Any(t => t.IsActive) ? "files are being sent or received"
        : Capture.Now != Capture.Phase.Off ? "the screen is being recorded"
        : Files.Ops.Progress is not null ? "files are being moved or copied"
        : Vault.Work is { What: not "open" } ? "the vault is working"
        : Converter.Busy ? "files are being converted"
        : Apps.Updates.Busy == "updating" || Apps.Busy is not null ? "apps are being updated or uninstalled"
        : Maintenance.Busy is not null ? "Maintenance is working"
        : Git.Busy is not null ? "Git is working"
        : MusicBot.Fetching ? "the music bot's files are being fetched" : null;

    /// The shutdown timer's time is up.
    private async Task PowerNowAsync(string action, bool force)
    {
        try
        {
            if (action != "lock") await EndRecordingAsync();
            await Task.Run(() => PowerControl.Now(action, force));          // sleep only returns when the PC wakes
        }
        catch (Exception ex)
        {
            Log.Error("power", $"The timer couldn't do it: {action}", ex);
            _tray.Notify("The shutdown timer couldn't finish", ex.Message, ShowWindow);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size; public uint Time; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    internal static double IdleMinutes()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info) ? unchecked((uint)Environment.TickCount - info.Time) / 60_000.0 : 0;
    }

    /// A recording and the bots need the PC awake: the PlayStation one while it's on, the Discord one while music plays (or always, if chosen).
    private void HoldAwake() => Awake.SetHold(
        Capture.Recording ? "the screen is being recorded"
        : MusicBot.KeepAwake && (MusicBot.Online || MusicBot.Running) ? "the music bot is on"
        : DiscordMusic.Playing ? "music plays in Discord"
        : DiscordMusic is { KeepAwake: true, IsOn: true } ? "the Discord bot is on"
        : Converter.Busy ? "files are being converted"
        : Vault.Work is { What: not "open" } ? "the vault is working"
        : Remote is { On: true, Settings.Awake: true } ? "remote control is on"
        : PowerTimer.On ? "the shutdown timer is on" : null);

    public void Quit()
    {
        if (_quitting) return;
        if (Capture.Recording && !_finished) { _ = FinishRecordingAsync(); return; }      // or its file would be useless
        _quitting = true;
        // Something that hangs while closing must not leave a Grim without a window: no new one could open.
        new Thread(() =>
        {
            Thread.Sleep(12_000);         // the parts that save on closing take up to 11 s together
            Log.Warn("app", "Grim took too long to close, so it was ended");
            Process.GetCurrentProcess().Kill();
        }) { IsBackground = true, Name = "Quit" }.Start();
        Close();
        Application.Current.Exit();
    }

    private bool _finished;

    private async Task FinishRecordingAsync()
    {
        await EndRecordingAsync();
        _finished = true;
        Quit();
    }

    private async Task EndRecordingAsync()
    {
        if (!Capture.Recording) return;
        _ = Capture.StopAsync();
        for (var i = 0; i < 100 && Capture.Recording; i++) await Task.Delay(100);
    }

    /// HKCU Run entry; starts hidden in the tray.
    public bool StartWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Grim") is string;
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                key.DeleteValue("Drop", throwOnMissingValue: false);          // the entry from before the rename
                if (value) key.SetValue("Grim", $"\"{Environment.ProcessPath}\" --tray");
                else key.DeleteValue("Grim", throwOnMissingValue: false);
            }
            catch (Exception ex) { Session.LastError = ex.Message; }
        }
    }

    // MARK: Used by the web UI

    public async Task PickFilesAsync()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0) Session.Send(files.Select(f => f.Path).ToList());
    }

    /// Files of any kind chosen by the user.
    public async Task<List<string>> PickAnyFilesAsync()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return [.. (await picker.PickMultipleFilesAsync()).Select(f => f.Path)];
    }

    public async Task PickFolderAsync()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null) Session.Send([folder.Path]);
    }

    /// Tray notification, only while the window isn't in front (otherwise the page already shows it).
    /// Somebody looks at Grim's window.
    public bool InFront => _active && AppWindow.IsVisible;

    public void Notify(string title, string text, Action? onClick = null)
    {
        if (Session.Notifications && !(_active && AppWindow.IsVisible)) _tray.Notify(title, text, onClick);
    }

    /// Downloads sorted itself: says where the files are now.
    private void TellSorted(List<(string From, string To)> files) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!Files.Sorter.Tell) return;
        static string Folder(string path) => Path.GetFileName(Path.GetDirectoryName(path)) is { Length: > 0 } name ? name : Path.GetPathRoot(path) ?? "";
        if (files is [var one]) { Notify("Sorted from Downloads", $"{Path.GetFileName(one.To)} is now in {Folder(one.To)}.", () => ShowInFolder(one.To)); return; }
        var folders = files.GroupBy(f => Folder(f.To)).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} to {g.Key}").ToList();
        Notify($"{files.Count} files sorted from Downloads", string.Join(", ", folders.Take(4)) + (folders.Count > 4 ? "…" : "."), () => { ShowWindow(); _bridge?.OpenSorter(); });
    });

    public static void ShowInFolder(string path)
    {
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    public static void OpenFile(string path)
    {
        if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    /// Account card: choose a picture for the sidebar. Returns true when one was chosen.
    public async Task<bool> PickProfilePictureAsync()
    {
        var picker = new FileOpenPicker();
        foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".heic" }) picker.FileTypeFilter.Add(ext);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return false;
        Profile.SetCustomPicture(file.Path);
        return true;
    }

    /// A picture for a game's artwork, or null.
    public async Task<string?> PickArtworkAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary, ViewMode = PickerViewMode.Thumbnail };
        foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp" }) picker.FileTypeFilter.Add(ext);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    /// A program (.exe) chosen by the user, or null.
    public async Task<string?> PickProgramAsync()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".exe");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    /// Programs (.exe) chosen by the user.
    public async Task<List<string>> PickProgramsAsync()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".exe");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return [.. (await picker.PickMultipleFilesAsync()).Select(f => f.Path)];
    }

    /// Where to save a backup of the setup, or null.
    public async Task<string?> PickBackupTargetAsync()
    {
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = $"Grim setup {DateTime.Now:yyyy-MM-dd}" };
        picker.FileTypeChoices.Add("Grim backup", [SetupBackup.Extension]);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return (await picker.PickSaveFileAsync())?.Path;
    }

    /// Where to save a text file, or null.
    public async Task<string?> PickTextTargetAsync(string name)
    {
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = name };
        picker.FileTypeChoices.Add("Text", [".txt"]);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return (await picker.PickSaveFileAsync())?.Path;
    }

    /// A backup to restore, or null.
    public async Task<string?> PickBackupAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(SetupBackup.Extension);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    /// A file of one of these types (".html"), or null.
    public async Task<string?> PickFileAsync(string[] types)
    {
        var picker = new FileOpenPicker();
        foreach (var type in types.DefaultIfEmpty("*")) picker.FileTypeFilter.Add(type);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    /// Where to save a file with this name, or null.
    public async Task<string?> PickTargetAsync(string name)
    {
        var type = Path.GetExtension(name);
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = Path.GetFileNameWithoutExtension(name) };
        picker.FileTypeChoices.Add(type.TrimStart('.').ToUpperInvariant(), [type]);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return (await picker.PickSaveFileAsync())?.Path;
    }

    /// A folder chosen by the user, or null.
    public async Task<string?> PickAnyFolderAsync()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    public async Task PickReceiveFolderAsync()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null) Session.SetReceiveDirectory(folder.Path);
    }

    public void OpenReceiveFolder()
    {
        Directory.CreateDirectory(Session.ReceiveDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Session.ReceiveDirectory}\"") { UseShellExecute = true });
    }
}
