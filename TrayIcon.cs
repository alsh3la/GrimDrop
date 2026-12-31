using System.Runtime.InteropServices;

namespace Drop;

/// Notification-area icon (next to the clock) for a WinUI window, using Shell_NotifyIcon.
/// Left click opens the window; right click shows a small menu.
internal sealed class TrayIcon : IDisposable
{
    public event Action? OpenRequested;
    public event Action? ToggleClipboardRequested;
    public event Action? QuitRequested;
    public event Action? ToggleMicRequested;
    public event Action? KeepAwakeRequested;
    public event Action? MusicBotRequested;
    public event Action? ScreenshotRequested;
    public event Action? RecordRequested;
    public event Action? RemoteRequested;
    /// The shutdown timer: open it, or turn it off when it's on.
    public event Action? PowerTimerRequested;
    /// null = off; otherwise when it happens ("Shuts down at 23:30").
    public Func<string?>? PowerTimerState { get; set; }
    public Func<bool>? IsRecording { get; set; }
    /// null = TailRemote isn't installed (no menu item).
    public Func<bool?>? RemoteState { get; set; }
    /// null = PS Music Bot not set up (no menu item); true = running (item turns it off).
    public Func<bool?>? MusicBotState { get; set; }
    public Func<bool>? IsAwake { get; set; }

    /// Read when the menu opens, for the microphone item.
    public Func<bool>? IsMicMuted { get; set; }

    /// Read when the menu opens, to show the check mark.
    public Func<bool>? IsClipboardSyncOn { get; set; }

    private const uint WmTray = 0x8000 + 1;               // WM_APP + 1
    private const uint WmLButtonUp = 0x0202, WmRButtonUp = 0x0205, WmContextMenu = 0x007B;
    private const int NimAdd = 0, NimModify = 1, NimDelete = 2;
    private const int NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifInfo = 0x10;
    private const uint NinBalloonUserClick = 0x0400 + 5, NinBalloonTimeout = 0x0400 + 4;
    private const uint MenuOpen = 1, MenuClipboard = 2, MenuQuit = 3, MenuMic = 4, MenuAwake = 5, MenuMusicBot = 6, MenuScreenshot = 7, MenuRecord = 8, MenuRemote = 9, MenuPowerTimer = 10;

    private readonly IntPtr _hwnd;
    private readonly SubclassProc _proc;                   // kept alive for the native callback
    private readonly uint _taskbarCreated;
    private IntPtr _icon;
    private string _tip;
    private bool _added;
    private Action? _balloonClick;

    public TrayIcon(IntPtr hwnd, string iconPath, string tip)
    {
        _hwnd = hwnd;
        _tip = tip;
        _icon = LoadImage(IntPtr.Zero, iconPath, 1 /* IMAGE_ICON */,
                          GetSystemMetrics(49 /* SM_CXSMICON */), GetSystemMetrics(50 /* SM_CYSMICON */),
                          0x10 /* LR_LOADFROMFILE */);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        _proc = WndProc;
        SetWindowSubclass(_hwnd, _proc, 1, IntPtr.Zero);
        Add();
    }

    public void SetTooltip(string tip)
    {
        _tip = tip;
        if (!_added) return;
        var data = Data(NifTip);
        Shell_NotifyIcon(NimModify, ref data);
    }

    /// Windows notification from the tray icon (shown as a toast on Windows 10/11). `onClick` runs on the UI thread.
    public void Notify(string title, string text, Action? onClick = null)
    {
        if (!_added) return;
        _balloonClick = onClick;
        var data = Data(NifInfo);
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = text.Length > 255 ? text[..254] + "…" : text;
        data.dwInfoFlags = 0x4 /* NIIF_USER: the tray icon */ | 0x20 /* NIIF_LARGE_ICON */;
        data.hBalloonIcon = _icon;
        Shell_NotifyIcon(NimModify, ref data);
    }

    private void Add()
    {
        var data = Data(NifMessage | NifIcon | NifTip);
        _added = Shell_NotifyIcon(NimAdd, ref data);
    }

    private NotifyIconData Data(int flags) => new()
    {
        cbSize = Marshal.SizeOf<NotifyIconData>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = WmTray,
        hIcon = _icon,
        szTip = _tip.Length > 127 ? _tip[..127] : _tip,
        szInfo = "",
        szInfoTitle = "",
    };

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData)
    {
        if (msg == WmTray)
        {
            var mouse = (uint)(lParam.ToInt64() & 0xFFFF);
            if (mouse == NinBalloonUserClick)
            {
                var click = _balloonClick ?? (() => OpenRequested?.Invoke());
                _balloonClick = null;
                click();
            }
            else if (mouse == NinBalloonTimeout) _balloonClick = null;
            else if (mouse == WmLButtonUp) OpenRequested?.Invoke();
            else if (mouse is WmRButtonUp or WmContextMenu) ShowMenu();
            return IntPtr.Zero;
        }
        if (msg == _taskbarCreated && _taskbarCreated != 0) Add();   // Explorer restarted
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        AppendMenu(menu, 0, (UIntPtr)MenuOpen, "Open Grim");
        AppendMenu(menu, IsClipboardSyncOn?.Invoke() == true ? 0x8u /* MF_CHECKED */ : 0u, (UIntPtr)MenuClipboard, "Clipboard sync");
        AppendMenu(menu, 0, (UIntPtr)MenuMic, IsMicMuted?.Invoke() == true ? "Unmute microphone" : "Mute microphone");
        AppendMenu(menu, IsAwake?.Invoke() == true ? 0x8u : 0u, (UIntPtr)MenuAwake, IsAwake?.Invoke() == true ? "Keep awake (on)" : "Keep awake for 1 hour");
        var timer = PowerTimerState?.Invoke();
        AppendMenu(menu, timer is null ? 0u : 0x8u, (UIntPtr)MenuPowerTimer, timer is null ? "Shutdown timer…" : $"{timer} (click to cancel)");
        AppendMenu(menu, 0, (UIntPtr)MenuScreenshot, "Take a screenshot");
        AppendMenu(menu, 0, (UIntPtr)MenuRecord, IsRecording?.Invoke() == true ? "Stop recording" : "Record the screen");
        if (RemoteState?.Invoke() is { } remoteOn)
            AppendMenu(menu, remoteOn ? 0x8u : 0u, (UIntPtr)MenuRemote, "Remote control");
        if (MusicBotState?.Invoke() is { } botOn)
            AppendMenu(menu, 0, (UIntPtr)MenuMusicBot, botOn ? "Turn music bot off" : "Start music bot");
        AppendMenu(menu, 0x800 /* MF_SEPARATOR */, UIntPtr.Zero, null);
        AppendMenu(menu, 0, (UIntPtr)MenuQuit, "Quit Grim");

        GetCursorPos(out var point);
        SetForegroundWindow(_hwnd);                         // lets the menu close when clicking elsewhere
        var command = (uint)TrackPopupMenuEx(menu, 0x0100 /* TPM_RETURNCMD */ | 0x0002 /* TPM_RIGHTBUTTON */,
                                             point.X, point.Y, _hwnd, IntPtr.Zero);
        DestroyMenu(menu);

        switch (command)
        {
            case MenuOpen: OpenRequested?.Invoke(); break;
            case MenuClipboard: ToggleClipboardRequested?.Invoke(); break;
            case MenuMic: ToggleMicRequested?.Invoke(); break;
            case MenuAwake: KeepAwakeRequested?.Invoke(); break;
            case MenuPowerTimer: PowerTimerRequested?.Invoke(); break;
            case MenuScreenshot: ScreenshotRequested?.Invoke(); break;
            case MenuRecord: RecordRequested?.Invoke(); break;
            case MenuRemote: RemoteRequested?.Invoke(); break;
            case MenuMusicBot: MusicBotRequested?.Invoke(); break;
            case MenuQuit: QuitRequested?.Invoke(); break;
        }
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = Data(0);
            Shell_NotifyIcon(NimDelete, ref data);
            _added = false;
        }
        RemoveWindowSubclass(_hwnd, _proc, 1);
        if (_icon != IntPtr.Zero) { DestroyIcon(_icon); _icon = IntPtr.Zero; }
    }

    // MARK: Win32

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersionOrTimeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int message, ref NotifyIconData data);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id, IntPtr refData);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr hInstance, string name, uint type, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string? text);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr parameters);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
