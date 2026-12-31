using System.Runtime.InteropServices;

namespace Drop;

/// The monitors, in physical pixels.
internal static class Monitors
{
    public static (IntPtr Handle, Area Area) At(int x, int y) => About(MonitorFromPoint(new Point { X = x, Y = y }, 2 /* nearest */));

    /// The one that holds most of this area.
    public static (IntPtr Handle, Area Area) Of(Area a)
    {
        var r = new Rect { Left = a.X, Top = a.Y, Right = a.X + a.Width, Bottom = a.Y + a.Height };
        return About(MonitorFromRect(ref r, 2));
    }

    /// The one with the mouse on it.
    public static (IntPtr Handle, Area Area) UnderMouse() { GetCursorPos(out var p); return At(p.X, p.Y); }

    public static double Scale(IntPtr monitor) => GetDpiForMonitor(monitor, 0, out var dpi, out _) >= 0 && dpi > 0 ? dpi / 96.0 : 1;

    private static (IntPtr, Area) About(IntPtr monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(monitor, ref info);
        var m = info.Monitor;
        return (monitor, new Area(m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top));
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point p, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref Rect r, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point p);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
}

/// What is on the screen while Grim records: a small bar with the time and Stop, which can be dragged away, and a thin line around a recorded area.
/// Windows leaves both out of recordings and screenshots. Plain Win32; use it on the UI thread.
internal sealed class RecordBar : IDisposable
{
    private const string ClassName = "GrimRecording";
    private const uint Red = 0x004A46E5, Dark = 0x001A1214, Button = 0x003A3034;      // 0x00BBGGRR
    private static WndProc? _proc;
    private static readonly Dictionary<IntPtr, RecordBar> Bars = [];

    private IntPtr _bar, _line;
    private string _text = "", _button = "";
    private int _w, _h;
    private double _scale = 1;

    /// Stop (or Cancel) was pressed.
    public event Action? Pressed;

    public void Show(IntPtr monitor, Area screen, Area area)
    {
        Hide();
        Register();
        const uint exStyle = 0x8 /* topmost */ | 0x80 /* tool window */ | 0x08000000 /* never takes the keyboard */;
        _scale = Monitors.Scale(monitor);
        (_w, _h) = ((int)(208 * _scale), (int)(40 * _scale));
        _bar = Window(exStyle, new(screen.X + (screen.Width - _w) / 2, screen.Y + (int)(14 * _scale), _w, _h));
        if (_bar == IntPtr.Zero) return;
        Bars[_bar] = this;
        SetWindowRgn(_bar, CreateRoundRectRgn(0, 0, _w + 1, _h + 1, _h / 2, _h / 2), false);
        if (area != screen)
        {
            var t = Math.Max(2, (int)(2 * _scale));
            _line = Window(exStyle | 0x20 /* clicks go through */ | 0x80000 /* layered, which that needs */, new(area.X - t, area.Y - t, area.Width + 2 * t, area.Height + 2 * t));
            if (_line != IntPtr.Zero)
            {
                SetLayeredWindowAttributes(_line, 0, 255, 2);
                var ring = CreateRectRgn(0, 0, area.Width + 2 * t, area.Height + 2 * t);
                var hole = CreateRectRgn(t, t, area.Width + t, area.Height + t);
                CombineRgn(ring, ring, hole, 4 /* without */);
                DeleteObject(hole);
                SetWindowRgn(_line, ring, false);
                ShowWindow(_line, 8);
            }
        }
        ShowWindow(_bar, 8 /* without activating it */);
    }

    public void Say(string text, string button)
    {
        if (_bar == IntPtr.Zero || (text == _text && button == _button)) return;
        (_text, _button) = (text, button);
        InvalidateRect(_bar, IntPtr.Zero, false);
    }

    public void Hide()
    {
        Bars.Remove(_bar);
        if (_bar != IntPtr.Zero) DestroyWindow(_bar);
        if (_line != IntPtr.Zero) DestroyWindow(_line);
        _bar = _line = IntPtr.Zero;
        _text = _button = "";
    }

    public void Dispose() => Hide();

    private static IntPtr Window(uint exStyle, Area at)
    {
        var hwnd = CreateWindowEx(exStyle, ClassName, "Grim is recording", 0x80000000 /* popup */, at.X, at.Y, at.Width, at.Height, IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
        // Before Windows 10 2004 there is no way to leave a window out: better none than one in every recording.
        if (hwnd != IntPtr.Zero && !SetWindowDisplayAffinity(hwnd, 0x11 /* not in captures */)) { DestroyWindow(hwnd); return IntPtr.Zero; }
        return hwnd;
    }

    private static void Register()
    {
        if (_proc is not null) return;
        _proc = Proc;
        var about = new WndClassEx
        {
            Size = (uint)Marshal.SizeOf<WndClassEx>(), WndProc = Marshal.GetFunctionPointerForDelegate(_proc), Instance = GetModuleHandle(null),
            ClassName = ClassName, Cursor = LoadCursor(IntPtr.Zero, 32512), Background = CreateSolidBrush(Red),
        };
        RegisterClassEx(ref about);
    }

    private int ButtonLeft => _w - (int)(82 * _scale);

    private static IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (Bars.TryGetValue(hwnd, out var bar))
            switch (msg)
            {
                case 0x000F: bar.Paint(); return IntPtr.Zero;                          // WM_PAINT
                case 0x0014: return new IntPtr(1);                                     // WM_ERASEBKGND
                case 0x0084:                                                           // WM_NCHITTEST: beside the button the bar can be dragged
                    var p = new Point { X = (short)(lParam.ToInt64() & 0xFFFF), Y = (short)((lParam.ToInt64() >> 16) & 0xFFFF) };
                    ScreenToClient(hwnd, ref p);
                    return new IntPtr(p.X >= bar.ButtonLeft ? 1 /* inside */ : 2 /* title bar */);
                case 0x0202: bar.Pressed?.Invoke(); return IntPtr.Zero;                // WM_LBUTTONUP
            }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void Paint()
    {
        var dc = BeginPaint(_bar, out var ps);
        int S(double n) => (int)(n * _scale);
        void Fill(Rect r, uint color, int round)
        {
            var brush = CreateSolidBrush(color);
            var oldBrush = SelectObject(dc, brush);
            var oldPen = SelectObject(dc, GetStockObject(8 /* no pen */));
            RoundRect(dc, r.Left, r.Top, r.Right, r.Bottom, round, round);
            SelectObject(dc, oldBrush); SelectObject(dc, oldPen); DeleteObject(brush);
        }
        var all = new Rect { Right = _w, Bottom = _h };
        var back = CreateSolidBrush(Dark);
        FillRect(dc, ref all, back);
        DeleteObject(back);
        Fill(new Rect { Left = S(15), Top = _h / 2 - S(5), Right = S(26), Bottom = _h / 2 + S(6) }, Red, S(11));
        var button = new Rect { Left = ButtonLeft, Top = S(6), Right = _w - S(7), Bottom = _h - S(6) };
        Fill(button, Button, S(14));

        var font = CreateFont(-S(14), 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        var old = SelectObject(dc, font);
        SetBkMode(dc, 1);
        SetTextColor(dc, 0x00FFFFFF);
        var text = new Rect { Left = S(35), Right = ButtonLeft, Bottom = _h };
        DrawText(dc, _text, -1, ref text, 0x4 | 0x20);
        DrawText(dc, _button, -1, ref button, 0x1 | 0x4 | 0x20);
        SelectObject(dc, old);
        DeleteObject(font);
        EndPaint(_bar, ref ps);
    }

    // MARK: Win32

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public IntPtr Dc;
        public bool Erase;
        public Rect Paint;
        public bool Restore, IncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WndClassEx about);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int how);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref Point p);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, out PaintStruct ps);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hwnd, ref PaintStruct ps);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr dc, ref Rect rect, IntPtr brush);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawText(IntPtr dc, string text, int count, ref Rect rect, uint format);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr instance, int name);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int index);
    [DllImport("gdi32.dll")] private static extern bool RoundRect(IntPtr dc, int l, int t, int r, int b, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(IntPtr to, IntPtr a, IntPtr b, int how);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic,
        uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
