using System.Runtime.InteropServices;

namespace Drop;

/// Freezes the screen (all monitors), dims it and lets you drag a rectangle; Esc or right-click cancels.
/// For screenshots, recordings and translations a click takes the window under the mouse, and Enter the whole monitor.
/// Plain Win32/GDI so it opens instantly. Must be used on the UI thread (it needs a message loop).
internal sealed class ScreenSelect
{
    public sealed record Selection(byte[] Pixels, int Width, int Height, byte[] OcrPixels, int OcrWidth, int OcrHeight)
    {
        /// Where it is on the screen.
        public Area Area { get; init; }
    }

    public enum For { Text, Picture, Recording, Translation, Code }

    private For _for;
    private readonly List<Rect> _windows = [];         // the open ones, the front one first
    private Rect? _under;                              // the window a click would take

    private const string ClassName = "GrimScreenSelect";
    private static WndProc? _proc;
    private static readonly Dictionary<IntPtr, ScreenSelect> Instances = new();

    private readonly TaskCompletionSource<Selection?> _done = new();
    private IntPtr _hwnd, _screenDc, _screenBmp, _screenOld, _dimDc, _dimBmp, _dimOld;
    private int _x, _y, _w, _h;
    private Point _start, _end;
    private bool _dragging, _hasRect;

    public static Task<Selection?> PickAsync(For what = For.Text)
    {
        if (Instances.Count > 0) return Task.FromResult<Selection?>(null);      // one is open already
        var s = new ScreenSelect { _for = what };
        if (!s.Open()) return Task.FromResult<Selection?>(null);
        return s._done.Task;
    }

    private bool Open()
    {
        _x = GetSystemMetrics(76); _y = GetSystemMetrics(77);
        _w = GetSystemMetrics(78); _h = GetSystemMetrics(79);
        if (_w <= 0 || _h <= 0) return false;

        // Freeze the screen, and a darkened copy for the area outside the selection.
        var desktop = GetDC(IntPtr.Zero);
        _screenDc = CreateCompatibleDC(desktop);
        _screenBmp = CreateCompatibleBitmap(desktop, _w, _h);
        _screenOld = SelectObject(_screenDc, _screenBmp);
        BitBlt(_screenDc, 0, 0, _w, _h, desktop, _x, _y, 0x00CC0020 | 0x40000000);
        _dimDc = CreateCompatibleDC(desktop);
        _dimBmp = CreateCompatibleBitmap(desktop, _w, _h);
        _dimOld = SelectObject(_dimDc, _dimBmp);
        BitBlt(_dimDc, 0, 0, _w, _h, _screenDc, 0, 0, 0x00CC0020);
        var black = CreateCompatibleDC(desktop);
        var one = CreateCompatibleBitmap(desktop, 1, 1);
        var oneOld = SelectObject(black, one);
        SetPixel(black, 0, 0, 0x00140A05);
        AlphaBlend(_dimDc, 0, 0, _w, _h, black, 0, 0, 1, 1, 130u << 16);   // BLENDFUNCTION: over, constant alpha 130
        SelectObject(black, oneOld); DeleteObject(one); DeleteDC(black);
        ReleaseDC(IntPtr.Zero, desktop);

        if (_for != For.Text) FindWindows();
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
                Cursor = LoadCursor(IntPtr.Zero, 32515 /* cross */),
            };
            RegisterClassEx(ref wc);
        }
        _hwnd = CreateWindowEx(0x00000008 /* TOPMOST */ | 0x00000080 /* TOOLWINDOW */, ClassName, "Grim screen selection",
                               0x80000000 /* POPUP */, _x, _y, _w, _h, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) { Cleanup(); return false; }
        Instances[_hwnd] = this;
        ShowWindow(_hwnd, 5);
        SetForegroundWindow(_hwnd);
        SetFocus(_hwnd);
        if (GetCursorPos(out var mouse)) Hover(new Point { X = mouse.X - _x, Y = mouse.Y - _y });
        return true;
    }

    /// The windows someone sees, in this window's own coordinates. Not the taskbar, tool windows and other programs' click-through overlays.
    private void FindWindows()
    {
        EnumWindows((hwnd, _) =>
        {
            const long toolWindow = 0x80, clickThrough = 0x20;
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || (GetWindowLongPtr(hwnd, -20).ToInt64() & (toolWindow | clickThrough)) != 0) return true;
            if (DwmGetWindowAttribute(hwnd, 14 /* cloaked: on another desktop, or a sleeping Store app */, out int cloaked, 4) >= 0 && cloaked != 0) return true;
            var name = new System.Text.StringBuilder(32);
            GetClassName(hwnd, name, name.Capacity);
            if (name.ToString() is "Progman" or "WorkerW") return true;
            // Without the invisible edge Windows puts around a window.
            if (DwmGetWindowAttribute(hwnd, 9, out Rect r, Marshal.SizeOf<Rect>()) < 0) return true;
            r = Cut(new Rect { Left = r.Left - _x, Top = r.Top - _y, Right = r.Right - _x, Bottom = r.Bottom - _y }, new Rect { Right = _w, Bottom = _h });
            if (r.Right - r.Left >= 40 && r.Bottom - r.Top >= 30) _windows.Add(r);
            return true;
        }, IntPtr.Zero);
    }

    private static Rect Cut(Rect r, Rect by) => new() { Left = Math.Max(r.Left, by.Left), Top = Math.Max(r.Top, by.Top), Right = Math.Min(r.Right, by.Right), Bottom = Math.Min(r.Bottom, by.Bottom) };

    private void Hover(Point p)
    {
        if (_for == For.Text) return;
        Rect? now = null;
        foreach (var r in _windows)
            if (p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom) { now = r; break; }
        if (Equals(now, _under)) return;
        _under = now;
        InvalidateRect(_hwnd, IntPtr.Zero, false);
    }

    /// The monitor at this place, in this window's own coordinates.
    private Rect MonitorAt(Point p)
    {
        var m = Monitors.At(p.X + _x, p.Y + _y).Area;
        return new Rect { Left = m.X - _x, Top = m.Y - _y, Right = m.X - _x + m.Width, Bottom = m.Y - _y + m.Height };
    }

    private void Take(Rect r)
    {
        (_start, _end) = (new Point { X = r.Left, Y = r.Top }, new Point { X = r.Right, Y = r.Bottom });
        Finish();
    }

    private static IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (!Instances.TryGetValue(hwnd, out var s)) return DefWindowProc(hwnd, msg, wParam, lParam);
        var p = new Point { X = (short)(lParam.ToInt64() & 0xFFFF), Y = (short)((lParam.ToInt64() >> 16) & 0xFFFF) };
        switch (msg)
        {
            case 0x000F: s.Paint(); return IntPtr.Zero;                              // WM_PAINT
            case 0x0014: return new IntPtr(1);                                       // WM_ERASEBKGND
            case 0x0201:                                                              // WM_LBUTTONDOWN
                s._start = s._end = p; s._dragging = true; s._hasRect = false;
                SetCapture(hwnd);
                return IntPtr.Zero;
            case 0x0200:                                                              // WM_MOUSEMOVE
                if (!s._dragging) s.Hover(p);
                else if (s._hasRect || s._for == For.Text || Math.Abs(p.X - s._start.X) > 5 || Math.Abs(p.Y - s._start.Y) > 5)      // a click may shake a little
                {
                    s._end = p; s._hasRect = true; InvalidateRect(hwnd, IntPtr.Zero, false);
                }
                return IntPtr.Zero;
            case 0x0202:                                                              // WM_LBUTTONUP
                if (!s._dragging) return IntPtr.Zero;
                s._dragging = false;
                ReleaseCapture();
                if (s._for != For.Text && !s._hasRect) { s.Take(s._under ?? s.MonitorAt(p)); return IntPtr.Zero; }
                s._end = p;
                s.Finish();
                return IntPtr.Zero;
            case 0x0205: s.Finish(cancel: true); return IntPtr.Zero;                  // WM_RBUTTONUP
            case 0x0100:
                if (wParam.ToInt32() == 0x1B) s.Finish(cancel: true);                 // Esc
                else if (wParam.ToInt32() is 0x0D or 0x20 && s._for != For.Text && !s._dragging && GetCursorPos(out var at))     // Enter, Space
                    s.Take(s.MonitorAt(new Point { X = at.X - s._x, Y = at.Y - s._y }));
                return IntPtr.Zero;
            case 0x0008: s.Finish(cancel: true); return IntPtr.Zero;                  // WM_KILLFOCUS: switched away
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private Rect Selected => new()
    {
        Left = Math.Min(_start.X, _end.X), Top = Math.Min(_start.Y, _end.Y),
        Right = Math.Max(_start.X, _end.X), Bottom = Math.Max(_start.Y, _end.Y),
    };

    private void Paint()
    {
        var dc = BeginPaint(_hwnd, out var ps);
        var buf = CreateCompatibleDC(dc);
        var bmp = CreateCompatibleBitmap(dc, _w, _h);
        var old = SelectObject(buf, bmp);
        BitBlt(buf, 0, 0, _w, _h, _dimDc, 0, 0, 0x00CC0020);

        var font = CreateFont(-18, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        var oldFont = SelectObject(buf, font);
        SetBkMode(buf, 1);
        SetTextColor(buf, 0x00FFFFFF);
        if (_hasRect || _under is not null)
        {
            var r = _hasRect ? Selected : _under!.Value;
            BitBlt(buf, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, _screenDc, r.Left, r.Top, 0x00CC0020);
            var pen = CreatePen(0, 2, 0x00FF823B);                     // #3B82FF
            var oldPen = SelectObject(buf, pen);
            var oldBrush = SelectObject(buf, GetStockObject(5 /* NULL_BRUSH */));
            Rectangle(buf, r.Left - 1, r.Top - 1, r.Right + 1, r.Bottom + 1);
            SelectObject(buf, oldBrush); SelectObject(buf, oldPen); DeleteObject(pen);
            var label = new Rect { Left = r.Left, Top = Math.Max(0, r.Top - 28), Right = r.Left + 200, Bottom = Math.Max(26, r.Top - 4) };
            DrawText(buf, $"{r.Right - r.Left} × {r.Bottom - r.Top}", -1, ref label, 0x20 /* singleline */ | 0x8 /* bottom */);
        }
        if (!_hasRect)
        {
            // Hint at the top of the monitor under the mouse... simply the top centre of the whole area.
            GetCursorPos(out var cursor);
            var hint = new Rect { Left = cursor.X - _x - 460, Top = cursor.Y - _y + 26, Right = cursor.X - _x + 460, Bottom = cursor.Y - _y + 60 };
            var says = _for == For.Text ? "Drag over the text to copy it  ·  Esc to cancel"
                : _for == For.Code ? "Drag over the code  ·  Esc to cancel"
                : $"Drag over what to {_for switch { For.Picture => "capture", For.Recording => "record", _ => "translate" }}  ·  Click a window  ·  Enter for the whole screen  ·  Esc to cancel";
            if (_under is not null)
            {
                // On a dark strip: the window behind the words is shown as bright as it is.
                var strip = hint;
                DrawText(buf, says, -1, ref strip, 0x400 /* only measure */ | 0x20);
                int width = strip.Right - strip.Left + 28, middle = (hint.Left + hint.Right) / 2;
                strip = new Rect { Left = middle - width / 2, Top = hint.Top - 6, Right = middle + width / 2, Bottom = hint.Top + 30 };
                var dark = CreateSolidBrush(0x00140A05);
                FillRect(buf, ref strip, dark);
                DeleteObject(dark);
            }
            DrawText(buf, says, -1, ref hint, 0x1 | 0x20);
        }
        SelectObject(buf, oldFont); DeleteObject(font);

        BitBlt(dc, 0, 0, _w, _h, buf, 0, 0, 0x00CC0020);
        SelectObject(buf, old); DeleteObject(bmp); DeleteDC(buf);
        EndPaint(_hwnd, ref ps);
    }

    private void Finish(bool cancel = false)
    {
        if (_done.Task.IsCompleted) return;
        Selection? result = null;
        var r = Selected;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (!cancel && w >= 6 && h >= 6)
        {
            try
            {
                var pixels = Crop(r, 1, out _, out _);
                // Small text reads better a little larger; Windows OCR takes up to 2600 px per side.
                var k = _for is For.Picture or For.Recording or For.Code ? 1 : h < 60 ? 3 : h < 140 ? 2 : 1;
                while (k > 1 && (w * k > 2600 || h * k > 2600)) k--;
                var ocr = k == 1 ? pixels : Crop(r, k, out _, out _);
                result = new Selection(pixels, w, h, ocr, w * k, h * k) { Area = new(r.Left + _x, r.Top + _y, w, h) };
            }
            catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        }
        Instances.Remove(_hwnd);
        DestroyWindow(_hwnd);
        Cleanup();
        _done.TrySetResult(result);
    }

    private byte[] Crop(Rect r, int scale, out int width, out int height)
    {
        width = (r.Right - r.Left) * scale;
        height = (r.Bottom - r.Top) * scale;
        var dc = CreateCompatibleDC(_screenDc);
        var bmp = CreateCompatibleBitmap(_screenDc, width, height);
        var old = SelectObject(dc, bmp);
        SetStretchBltMode(dc, 4 /* HALFTONE */);
        SetBrushOrgEx(dc, 0, 0, IntPtr.Zero);
        StretchBlt(dc, 0, 0, width, height, _screenDc, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, 0x00CC0020);
        SelectObject(dc, old);
        var info = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(), Width = width, Height = -height, Planes = 1, BitCount = 32,
        };
        var pixels = new byte[width * height * 4];
        GetDIBits(dc, bmp, 0, (uint)height, pixels, ref info, 0);
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;   // GDI leaves alpha at 0
        DeleteObject(bmp);
        DeleteDC(dc);
        return pixels;
    }

    private void Cleanup()
    {
        if (_screenDc != IntPtr.Zero) { SelectObject(_screenDc, _screenOld); DeleteObject(_screenBmp); DeleteDC(_screenDc); _screenDc = IntPtr.Zero; }
        if (_dimDc != IntPtr.Zero) { SelectObject(_dimDc, _dimOld); DeleteObject(_dimBmp); DeleteDC(_dimDc); _dimDc = IntPtr.Zero; }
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

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
        public uint Mask0, Mask1, Mask2, Mask3;
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc each, IntPtr state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr dc, ref Rect rect, IntPtr brush);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WndClassEx wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h,
                                                IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, out PaintStruct ps);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hwnd, ref PaintStruct ps);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawText(IntPtr dc, string text, int count, ref Rect rect, uint format);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr instance, int name);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
    [DllImport("gdi32.dll")] private static extern uint SetPixel(IntPtr dc, int x, int y, uint color);
    [DllImport("gdi32.dll")] private static extern IntPtr CreatePen(int style, int width, uint color);
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int index);
    [DllImport("gdi32.dll")] private static extern bool Rectangle(IntPtr dc, int l, int t, int r, int b);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic,
        uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapInfoHeader info, uint usage);
    [DllImport("msimg32.dll")] private static extern bool AlphaBlend(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint blend);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
