using System.Runtime.InteropServices;

namespace Drop;

/// Freezes the screen (all monitors), dims it and lets you drag a rectangle; Esc or right-click cancels.
/// Plain Win32/GDI so it opens instantly. Must be used on the UI thread (it needs a message loop).
internal sealed class ScreenSelect
{
    public sealed record Selection(byte[] Pixels, int Width, int Height, byte[] OcrPixels, int OcrWidth, int OcrHeight);

    private const string ClassName = "GrimScreenSelect";
    private static WndProc? _proc;
    private static readonly Dictionary<IntPtr, ScreenSelect> Instances = new();

    private readonly TaskCompletionSource<Selection?> _done = new();
    private IntPtr _hwnd, _screenDc, _screenBmp, _screenOld, _dimDc, _dimBmp, _dimOld;
    private int _x, _y, _w, _h;
    private Point _start, _end;
    private bool _dragging, _hasRect;

    public static Task<Selection?> PickAsync()
    {
        var s = new ScreenSelect();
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
        _hwnd = CreateWindowEx(0x00000008 /* TOPMOST */ | 0x00000080 /* TOOLWINDOW */, ClassName, "Grim text grab",
                               0x80000000 /* POPUP */, _x, _y, _w, _h, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) { Cleanup(); return false; }
        Instances[_hwnd] = this;
        ShowWindow(_hwnd, 5);
        SetForegroundWindow(_hwnd);
        SetFocus(_hwnd);
        return true;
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
                if (s._dragging) { s._end = p; s._hasRect = true; InvalidateRect(hwnd, IntPtr.Zero, false); }
                return IntPtr.Zero;
            case 0x0202:                                                              // WM_LBUTTONUP
                if (!s._dragging) return IntPtr.Zero;
                s._dragging = false;
                ReleaseCapture();
                s._end = p;
                s.Finish();
                return IntPtr.Zero;
            case 0x0205: s.Finish(cancel: true); return IntPtr.Zero;                  // WM_RBUTTONUP
            case 0x0100: if (wParam.ToInt32() == 0x1B) s.Finish(cancel: true); return IntPtr.Zero;   // Esc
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
        if (_hasRect)
        {
            var r = Selected;
            BitBlt(buf, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, _screenDc, r.Left, r.Top, 0x00CC0020);
            var pen = CreatePen(0, 2, 0x00FF823B);                     // #3B82FF
            var oldPen = SelectObject(buf, pen);
            var oldBrush = SelectObject(buf, GetStockObject(5 /* NULL_BRUSH */));
            Rectangle(buf, r.Left - 1, r.Top - 1, r.Right + 1, r.Bottom + 1);
            SelectObject(buf, oldBrush); SelectObject(buf, oldPen); DeleteObject(pen);
            var label = new Rect { Left = r.Left, Top = Math.Max(0, r.Top - 28), Right = r.Left + 200, Bottom = Math.Max(26, r.Top - 4) };
            DrawText(buf, $"{r.Right - r.Left} × {r.Bottom - r.Top}", -1, ref label, 0x20 /* singleline */ | 0x8 /* bottom */);
        }
        else
        {
            // Hint at the top of the monitor under the mouse... simply the top centre of the whole area.
            GetCursorPos(out var cursor);
            var hint = new Rect { Left = cursor.X - _x - 300, Top = cursor.Y - _y + 26, Right = cursor.X - _x + 300, Bottom = cursor.Y - _y + 60 };
            DrawText(buf, "Drag over the text to copy it  ·  Esc to cancel", -1, ref hint, 0x1 | 0x20);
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
                var k = h < 60 ? 3 : h < 140 ? 2 : 1;
                while (k > 1 && (w * k > 2600 || h * k > 2600)) k--;
                var ocr = k == 1 ? pixels : Crop(r, k, out _, out _);
                result = new Selection(pixels, w, h, ocr, w * k, h * k);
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
