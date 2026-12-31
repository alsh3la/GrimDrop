using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Drop;

/// Screenshot of every monitor (the whole virtual screen), saved as JPEG in a temp folder.
public static class ScreenCapture
{
    /// The lock screen and UAC prompts run on a secure desktop that apps can't capture.
    public static bool IsLocked()
    {
        var desktop = OpenInputDesktop(0, false, DesktopSwitchDesktop);
        if (desktop == IntPtr.Zero) return true;
        CloseDesktop(desktop);
        return false;
    }

    public static async Task<string> CaptureAsync()
    {
        int x = GetSystemMetrics(76), y = GetSystemMetrics(77);         // SM_X/YVIRTUALSCREEN
        int w = GetSystemMetrics(78), h = GetSystemMetrics(79);         // SM_CX/CYVIRTUALSCREEN
        if (w <= 0 || h <= 0) throw new InvalidOperationException("No screen to capture.");
        var pixels = Grab(x, y, w, h);

        var dir = Path.Combine(Path.GetTempPath(), "Grim-Screenshots");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"PC Screenshot {DateTime.Now:yyyy-MM-dd HH.mm.ss}.jpg");

        using var memory = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet { { "ImageQuality", new BitmapTypedValue(0.9f, PropertyType.Single) } };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, memory, options);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)w, (uint)h, 96, 96, pixels);
        await encoder.FlushAsync();

        memory.Seek(0);
        await using (var file = File.Create(path))
            await memory.AsStreamForRead().CopyToAsync(file);
        return path;
    }

    /// BGRA, from the top.
    internal static byte[] Grab(int x, int y, int w, int h)
    {
        var screen = GetDC(IntPtr.Zero);
        var dc = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, w, h);
        try
        {
            var old = SelectObject(dc, bitmap);
            var copied = BitBlt(dc, 0, 0, w, h, screen, x, y, SrcCopy | CaptureBlt);
            SelectObject(dc, old);                       // GetDIBits needs the bitmap deselected
            if (!copied) throw new InvalidOperationException("Couldn't capture the screen.");

            var info = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = w, Height = -h,                  // negative: top-down rows
                Planes = 1, BitCount = 32, Compression = 0,
            };
            var pixels = new byte[w * h * 4];
            if (GetDIBits(screen, bitmap, 0, (uint)h, pixels, ref info, 0) == 0)
                throw new InvalidOperationException("Couldn't read the screen pixels.");
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;     // GDI leaves alpha at 0
            return pixels;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private const uint DesktopSwitchDesktop = 0x0100;
    private const uint SrcCopy = 0x00CC0020, CaptureBlt = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
        // Room for the color masks GDI may write after the header.
        public uint Mask0, Mask1, Mask2, Mask3;
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapInfoHeader info, uint usage);
}
