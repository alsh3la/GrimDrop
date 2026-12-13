using System.Diagnostics;
using Microsoft.UI.Windowing;
using Microsoft.Win32;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Drop;

public sealed partial class MainWindow : Window
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private readonly TaskCompletionSource _loaded = new();
    private readonly TrayIcon _tray;
    private bool _quitting;

    public DropSession Session { get; }

    public MainWindow()
    {
        Session = new DropSession(DispatcherQueue);
        InitializeComponent();
        Root.Loaded += (_, _) => _loaded.TrySetResult();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Resize(new SizeInt32(560, 860));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Drop.ico");
        AppWindow.SetIcon(icon);

        // Closing the window keeps Drop running in the tray; "Quit Drop" in the tray menu really quits.
        _tray = new TrayIcon(WindowNative.GetWindowHandle(this), icon, $"Drop · {Session.DeviceName}");
        _tray.OpenRequested += ShowWindow;
        _tray.ToggleClipboardRequested += () => Session.ClipboardSync = !Session.ClipboardSync;
        _tray.QuitRequested += Quit;
        _tray.IsClipboardSyncOn = () => Session.ClipboardSync;
        AppWindow.Closing += (sender, args) =>
        {
            if (_quitting) return;
            args.Cancel = true;
            sender.Hide();
        };

        Session.InviteRequested = AskAsync;
        Closed += (_, _) =>
        {
            _tray.Dispose();
            Session.Dispose();
        };
        _ = Session.StartAsync();
    }

    public void ShowWindow()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
    }

    private void Quit()
    {
        _quitting = true;
        Close();
        Application.Current.Exit();
    }

    /// HKCU Run entry; starts hidden in the tray.
    public bool StartWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Drop") is string;
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value) key.SetValue("Drop", $"\"{Environment.ProcessPath}\" --tray");
                else key.DeleteValue("Drop", throwOnMissingValue: false);
            }
            catch (Exception ex) { Session.LastError = ex.Message; }
        }
    }

    // MARK: Allow prompt

    private async Task<InviteAnswer> AskAsync(string name, string code)
    {
        await _dialogGate.WaitAsync();
        try
        {
            ShowWindow();
            await _loaded.Task;                                  // window may have started hidden in the tray
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock
            {
                Text = $"Check that “{name}” shows the same code, then allow.",
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(new TextBlock
            {
                Text = code,
                FontSize = 40,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                CharacterSpacing = 120,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            content.Children.Add(new TextBlock
            {
                Text = "If the codes don't match, decline: someone may be intercepting the connection.",
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            });

            var dialog = new ContentDialog
            {
                Title = $"Pair with “{name}”?",
                Content = content,
                PrimaryButtonText = "Always Allow",
                SecondaryButtonText = "Allow Once",
                CloseButtonText = "Decline",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.ActualTheme,
            };
            return await dialog.ShowAsync() switch
            {
                ContentDialogResult.Primary => InviteAnswer.AlwaysAllow,
                ContentDialogResult.Secondary => InviteAnswer.AllowOnce,
                _ => InviteAnswer.Decline,
            };
        }
        finally { _dialogGate.Release(); }
    }

    // MARK: Devices

    private void Device_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DropPeer peer) Session.Invite(peer);
    }

    // MARK: Drop zone

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Send";
        DropBorder.StrokeThickness = 3;
    }

    private void DropZone_DragLeave(object sender, DragEventArgs e) => DropBorder.StrokeThickness = 1.5;

    private async void DropZone_Drop(object sender, DragEventArgs e)
    {
        DropBorder.StrokeThickness = 1.5;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            Session.Send(items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList());
        }
        finally { deferral.Complete(); }
    }

    private async void PickFiles_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0) Session.Send(files.Select(f => f.Path).ToList());
    }

    private async void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null) Session.Send([folder.Path]);
    }

    // MARK: Transfers / footer

    private void Clear_Click(object sender, RoutedEventArgs e) => Session.ClearFinished();

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Session.ReceiveDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Session.ReceiveDirectory}\"") { UseShellExecute = true });
    }

    private void Error_Closed(InfoBar sender, InfoBarClosedEventArgs args) => Session.LastError = null;

    private void CopyClip_Click(object sender, RoutedEventArgs e) => Session.CopyLastClip();
}
