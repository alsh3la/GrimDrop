using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace Drop;

/// What only Windows can tell about a file: sizes and dates of pictures, titles and lengths of songs and videos, pages of a PDF.
public static class WindowsFiles
{
    public static async Task<FileFacts> FactsAsync(string path, FileKind kind)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        if (kind == FileKind.Audio)
        {
            var m = await file.Properties.GetMusicPropertiesAsync();
            return new FileFacts(Text(m.Title), Text(m.Artist) ?? Text(m.AlbumArtist), Text(m.Album), (int)m.TrackNumber, m.Duration.TotalSeconds);
        }
        var v = await file.Properties.GetVideoPropertiesAsync();
        var turned = v.Orientation is VideoOrientation.Rotate90 or VideoOrientation.Rotate270;
        return new FileFacts(Text(v.Title), Seconds: v.Duration.TotalSeconds, Width: (int)(turned ? v.Height : v.Width), Height: (int)(turned ? v.Width : v.Height));
    }

    private static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// Lines for the preview: label and value.
    public static async Task<List<(string, string)>> PictureAsync(string path)
    {
        var lines = new List<(string, string)>();
        var p = await (await StorageFile.GetFileFromPathAsync(path)).Properties.GetImagePropertiesAsync();
        if (p.Width > 0) lines.Add(("Dimensions", $"{p.Width} × {p.Height}"));
        if (p.DateTaken.Year > 1900) lines.Add(("Taken", p.DateTaken.LocalDateTime.ToString("d MMM yyyy, h:mm tt", System.Globalization.CultureInfo.InvariantCulture)));
        if (Text(p.CameraModel) is { } camera) lines.Add(("Camera", camera));
        return lines;
    }

    private static IRandomAccessStream Open(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete).AsRandomAccessStream();

    /// A picture the page can't draw itself (HEIC, TIFF, camera files), as a JPEG. Throws when Windows has no reader for it.
    public static async Task<byte[]> JpegAsync(string path, uint longest = 2400)
    {
        using var stream = Open(path);
        return await JpegAsync(stream, longest);
    }

    public static async Task<byte[]> JpegAsync(IRandomAccessStream stream, uint longest)
    {
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var scale = Math.Min(1.0, (double)longest / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var how = new BitmapTransform { ScaledWidth = (uint)Math.Max(1, decoder.PixelWidth * scale), ScaledHeight = (uint)Math.Max(1, decoder.PixelHeight * scale), InterpolationMode = BitmapInterpolationMode.Fant };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, how, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        using var memory = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, memory);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
        return await BytesAsync(memory);
    }

    /// A picture's pixels for reading text, no larger than the reader takes.
    public static async Task<(byte[] Pixels, int Width, int Height)> PixelsAsync(string path, uint longest = 2600)
    {
        using var stream = Open(path);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var scale = Math.Min(1.0, (double)longest / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var how = new BitmapTransform { ScaledWidth = (uint)Math.Max(1, decoder.PixelWidth * scale), ScaledHeight = (uint)Math.Max(1, decoder.PixelHeight * scale), InterpolationMode = BitmapInterpolationMode.Fant };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, how, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        var pixels = new byte[4 * bitmap.PixelWidth * bitmap.PixelHeight];
        bitmap.CopyToBuffer(pixels.AsBuffer());
        return (pixels, bitmap.PixelWidth, bitmap.PixelHeight);
    }

    // MARK: PDF

    private static readonly SemaphoreSlim PdfTurn = new(1);
    private static (string Key, PdfDocument Document)? _pdf;

    private static async Task<PdfDocument> PdfAsync(string path)
    {
        var key = $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}";
        if (_pdf is { } open && open.Key == key) return open.Document;
        var document = await PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(path));
        _pdf = (key, document);
        return document;
    }

    /// One that isn't a file on the drive (Vault.cs). `key` says which.
    private static async Task<PdfDocument> PdfAsync(string key, Func<IRandomAccessStream> open)
    {
        if (_pdf is { } now && now.Key == key) return now.Document;
        var document = await PdfDocument.LoadFromStreamAsync(open());
        _pdf = (key, document);
        return document;
    }

    /// Lets go of a document whose key begins like this.
    public static void ForgetPdf(string start) { if (_pdf?.Key.StartsWith(start, StringComparison.Ordinal) == true) _pdf = null; }

    public static Task<int> PdfPagesAsync(string path) => PdfPagesAsync(() => PdfAsync(path));
    public static Task<int> PdfPagesAsync(string key, Func<IRandomAccessStream> open) => PdfPagesAsync(() => PdfAsync(key, open));

    private static async Task<int> PdfPagesAsync(Func<Task<PdfDocument>> open)
    {
        await PdfTurn.WaitAsync();
        try { return (int)(await open()).PageCount; }
        finally { PdfTurn.Release(); }
    }

    public static Task<byte[]?> PdfPageAsync(string path, uint page, uint width) => PdfPageAsync(() => PdfAsync(path), page, width);
    public static Task<byte[]?> PdfPageAsync(string key, Func<IRandomAccessStream> open, uint page, uint width) => PdfPageAsync(() => PdfAsync(key, open), page, width);

    private static async Task<byte[]?> PdfPageAsync(Func<Task<PdfDocument>> open, uint page, uint width)
    {
        await PdfTurn.WaitAsync();
        try
        {
            var document = await open();
            if (page >= document.PageCount) return null;
            using var p = document.GetPage(page);
            using var memory = new InMemoryRandomAccessStream();
            await p.RenderToStreamAsync(memory, new PdfPageRenderOptions { DestinationWidth = Math.Clamp(width, 100, 2400) });
            return await BytesAsync(memory);
        }
        finally { PdfTurn.Release(); }
    }

    private static async Task<byte[]> BytesAsync(IRandomAccessStream stream)
    {
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }
}
