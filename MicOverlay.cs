using System.Runtime.InteropServices;

namespace Drop;

/// A small always-on-top badge ("Mic muted") that clicks pass through. Plain Win32 so it costs nothing while idle.
/// Shown on the monitor of the window in front (where the game is). Exclusive full-screen games draw over it.
internal sealed class MicOverlay : IDisposable
{
    private const string ClassName = "GrimMicBadge";
    private static WndProc? _proc;                       // one class for the process; delegate kept alive
    private IntPtr _hwnd;
    private string _text = "";
    private bool _muted;
    private bool _showingMuted;
    private Timer? _flashTimer;

    public void Show(string text, string position)
    {
        _showingMuted = true;
        _flashTimer?.Dispose();
        Display(text, muted: true, position);
    }

    public void HideMuted()
    {
        if (!_showingMuted) return;
        _showingMuted = false;
        if (_hwnd != IntPtr.Zero && _muted) ShowWindow(_hwnd, 0);
    }

    /// Shows the text for 1.2 s (e.g. "Mic on").
    public void Flash(string text, string position)
    {
        _showingMuted = false;
        Display(text, muted: false, position);
        _flashTimer?.Dispose();
        var hwnd = _hwnd;
        _flashTimer = new Timer(_ => { if (!_showingMuted) ShowWindow(hwnd, 0); }, null, 1200, Timeout.Infinite);
    }

    private void Display(string text, bool muted, string position)
    {
        if (_hwnd == IntPtr.Zero && !Create()) return;
        var changed = text != _text || muted != _muted;
        _text = text;
        _muted = muted;

        // Monitor of the window in front, in physical pixels; size scaled to its DPI.
        var monitor = MonitorFromWindow(GetForegroundWindow(), 2 /* nearest */);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(monitor, ref info);
        GetDpiForMonitor(monitor, 0, out var dpiX, out _);
        var scale = (dpiX == 0 ? 96 : dpiX) / 96.0;
        int w = (int)(150 * scale), h = (int)(38 * scale), margin = (int)(22 * scale);
        var area = info.Work;
        var x = position switch
        {
            "top-left" or "bottom-left" => area.Left + margin,
            "top-right" or "bottom-right" => area.Right - w - margin,
            _ => area.Left + (area.Right - area.Left - w) / 2,
        };
        var y = position.StartsWith("bottom") ? area.Bottom - h - margin : area.Top + margin;

        var region = CreateRoundRectRgn(0, 0, w + 1, h + 1, h, h);
        SetWindowRgn(_hwnd, region, true);                // the window owns the region now
        _fontPx = (int)(15 * scale);
        SetWindowPos(_hwnd, new IntPtr(-1) /* topmost */, x, y, w, h, 0x0010 /* NOACTIVATE */ | 0x0040 /* SHOWWINDOW */);
        if (changed) InvalidateRect(_hwnd, IntPtr.Zero, true);
    }

    private int _fontPx = 15;

    private bool Create()
    {
        var instance = GetModuleHandle(null);
        if (_proc is null)
        {
            _proc = Proc;
            var wc = new WndClassEx
            {
                Size = (uint)Marshal.SizeOf<WndClassEx>(),
                WndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                Instance = instance,
                ClassName = ClassName,
                Cursor = LoadCursor(IntPtr.Zero, 32512),
            };
            RegisterClassEx(ref wc);
        }
        const uint exStyle = 0x00000008 /* TOPMOST */ | 0x00000080 /* TOOLWINDOW */ | 0x00080000 /* LAYERED */
                           | 0x00000020 /* TRANSPARENT */ | 0x08000000 /* NOACTIVATE */;
        _hwnd = CreateWindowEx(exStyle, ClassName, "Grim microphone", 0x80000000 /* POPUP */, 0, 0, 10, 10,
                               IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) return false;
        SetLayeredWindowAttributes(_hwnd, 0, 238, 0x2 /* alpha */);
        Instances[_hwnd] = this;
        return true;
    }

    private static readonly Dictionary<IntPtr, MicOverlay> Instances = new();

    private static IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == 0x000F /* WM_PAINT */ && Instances.TryGetValue(hwnd, out var self))
        {
            self.Paint(hwnd);
            return IntPtr.Zero;
        }
        if (msg == 0x0014 /* WM_ERASEBKGND */) return new IntPtr(1);
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void Paint(IntPtr hwnd)
    {
        var dc = BeginPaint(hwnd, out var ps);
        GetClientRect(hwnd, out var rc);
        // Red when muted, dark green for "Mic on". COLORREF = 0x00BBGGRR.
        var brush = CreateSolidBrush(_muted ? 0x003A33E0u : 0x00305A1Fu);
        FillRect(dc, ref rc, brush);
        DeleteObject(brush);

        var font = CreateFont(-_fontPx, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5 /* cleartype */, 0, "Segoe UI");
        var old = SelectObject(dc, font);
        SetBkMode(dc, 1 /* transparent */);
        SetTextColor(dc, 0x00FFFFFF);
        var label = (_muted ? "●  " : "") + _text;
        DrawText(dc, label, -1, ref rc, 0x1 /* center */ | 0x4 /* vcenter */ | 0x20 /* singleline */);
        SelectObject(dc, old);
        DeleteObject(font);
        EndPaint(hwnd, ref ps);
    }

    public void Dispose()
    {
        _flashTimer?.Dispose();
        if (_hwnd != IntPtr.Zero)
        {
            Instances.Remove(_hwnd);
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }

    // MARK: Win32

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size, Style;
        public IntPtr WndProc;
        public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public IntPtr Dc;
        public bool Erase;
        public Rect Paint;
        public bool Restore, IncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WndClassEx wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h,
                                                IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, out PaintStruct ps);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hwnd, ref PaintStruct ps);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr dc, ref Rect rect, IntPtr brush);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawText(IntPtr dc, string text, int count, ref Rect rect, uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr instance, int name);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic,
        uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
