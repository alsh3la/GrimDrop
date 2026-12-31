using System.Globalization;
using System.Text;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Drop;

/// Pictures and PDF pages for the converter, with what Windows has built in.
public static class ConvertPictures
{
    /// Pixels are BGRA, turned the right way up, in ordinary (sRGB) colours.
    public sealed record Picture(byte[] Pixels, int Width, int Height, bool SeeThrough, Dictionary<string, BitmapTypedValue> Details);

    // When and where a photo was taken, and with what: a converted photo keeps its place in the Photos app.
    private static readonly string[] Kept =
    [
        "System.Photo.DateTaken", "System.Photo.CameraManufacturer", "System.Photo.CameraModel",
        "System.GPS.LatitudeRef", "System.GPS.LatitudeNumerator", "System.GPS.LatitudeDenominator",
        "System.GPS.LongitudeRef", "System.GPS.LongitudeNumerator", "System.GPS.LongitudeDenominator",
    ];

    /// `most`: the longest side, 0 = as it is. `turn`: follow the photo's note about which way is up.
    public static async Task<Picture> ReadAsync(string path, int most, bool turn = true)
    {
        using var file = File.OpenRead(path);
        using var stream = file.AsRandomAccessStream();
        return await ReadAsync(stream, most, turn);
    }

    private static async Task<Picture> ReadAsync(IRandomAccessStream stream, int most, bool turn)
    {
        var decoder = await BitmapDecoder.CreateAsync(stream);
        // An .ico holds several sizes: the largest one.
        var frame = await decoder.GetFrameAsync(0);
        if (decoder.DecoderInformation?.CodecId == BitmapDecoder.IcoDecoderId)
            for (uint i = 1; i < decoder.FrameCount; i++)
                if (await decoder.GetFrameAsync(i) is { } other && other.PixelWidth > frame.PixelWidth) frame = other;

        uint wide = frame.PixelWidth, high = frame.PixelHeight, longest = Math.Max(wide, high);
        if (most > 0 && longest > most)
        {
            wide = Math.Max(1, (uint)Math.Round(wide * (double)most / longest));
            high = Math.Max(1, (uint)Math.Round(high * (double)most / longest));
        }
        if ((long)wide * high * 4 > int.MaxValue - 64) throw new InvalidDataException("The picture is too large. Choose a smaller size.");
        var how = turn ? ExifOrientationMode.RespectExifOrientation : ExifOrientationMode.IgnoreExifOrientation;
        var pixels = await frame.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
            new BitmapTransform { ScaledWidth = wide, ScaledHeight = high, InterpolationMode = BitmapInterpolationMode.Fant }, how, ColorManagementMode.ColorManageToSRgb);
        if (turn && frame.OrientedPixelWidth != frame.PixelWidth) (wide, high) = (high, wide);
        var data = pixels.DetachPixelData();
        var clear = false;
        for (var i = 3; i < data.Length; i += 4) if (data[i] != 255) { clear = true; break; }

        var details = new Dictionary<string, BitmapTypedValue>();
        try { foreach (var (name, value) in await frame.BitmapProperties.GetPropertiesAsync(Kept)) details[name] = value; }
        catch (Exception ex) { Log.Quiet(ex); }                      // this kind of picture has none
        return new(data, (int)wide, (int)high, clear, details);
    }

    private static float Quality(string quality) => quality switch { "small" => 0.65f, "balanced" => 0.82f, _ => 0.93f };

    /// Writes jpg, png, tiff or bmp.
    public static async Task WriteAsync(Picture p, string format, string quality, string path)
    {
        var bytes = await EncodeAsync(p, format, quality);
        await File.WriteAllBytesAsync(path, bytes);
    }

    private static async Task<byte[]> EncodeAsync(Picture p, string format, string quality)
    {
        try { return await EncodeAsync(p, format, quality, p.Details); }
        catch (Exception ex) when (p.Details.Count > 0) { Log.Quiet(ex); return await EncodeAsync(p, format, quality, []); }      // the details don't fit this format
    }

    private static async Task<byte[]> EncodeAsync(Picture p, string format, string quality, Dictionary<string, BitmapTypedValue> details)
    {
        using var stream = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet();
        if (format == "jpg") options.Add("ImageQuality", new BitmapTypedValue(Quality(quality), PropertyType.Single));
        var id = format switch { "jpg" => BitmapEncoder.JpegEncoderId, "tiff" => BitmapEncoder.TiffEncoderId, "bmp" => BitmapEncoder.BmpEncoderId, _ => BitmapEncoder.PngEncoderId };
        var encoder = await BitmapEncoder.CreateAsync(id, stream, options);
        var solid = format is "jpg" or "bmp" || !p.SeeThrough;
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, solid ? BitmapAlphaMode.Ignore : BitmapAlphaMode.Straight, (uint)p.Width, (uint)p.Height, 96, 96, solid && p.SeeThrough ? OnWhite(p.Pixels) : p.Pixels);
        if (details.Count > 0 && format is "jpg" or "tiff") await encoder.BitmapProperties.SetPropertiesAsync(details);
        await encoder.FlushAsync();
        stream.Seek(0);
        using var memory = new MemoryStream();
        await stream.AsStreamForRead().CopyToAsync(memory);
        return memory.ToArray();
    }

    /// See-through parts become white where a format can't have them.
    private static byte[] OnWhite(byte[] pixels)
    {
        var solid = (byte[])pixels.Clone();
        for (var i = 0; i < solid.Length; i += 4)
        {
            int a = solid[i + 3];
            for (var c = 0; c < 3; c++) solid[i + c] = (byte)((solid[i + c] * a + 255 * (255 - a) + 127) / 255);
            solid[i + 3] = 255;
        }
        return solid;
    }

    // MARK: Icons

    /// An .ico with the sizes Windows asks for, none larger than the picture. One that isn't square gets see-through edges.
    public static async Task WriteIconAsync(Picture p, string path)
    {
        var longest = Math.Max(p.Width, p.Height);
        int[] sizes = [.. new[] { 16, 24, 32, 48, 64, 128, 256 }.Where(s => s <= longest).DefaultIfEmpty(16)];
        var square = new byte[longest * longest * 4];
        int left = (longest - p.Width) / 2, top = (longest - p.Height) / 2;
        for (var y = 0; y < p.Height; y++) System.Buffer.BlockCopy(p.Pixels, y * p.Width * 4, square, ((top + y) * longest + left) * 4, p.Width * 4);
        var whole = await EncodeAsync(new(square, longest, longest, true, []), "png", "best");
        List<byte[]> pictures = [];
        foreach (var size in sizes)
        {
            using var stream = new MemoryStream(whole).AsRandomAccessStream();
            var small = await ReadAsync(stream, size, turn: false);
            pictures.Add(await EncodeAsync(small with { SeeThrough = true, Details = [] }, "png", "best"));
        }
        using var file = new BinaryWriter(File.Create(path));
        file.Write((short)0); file.Write((short)1); file.Write((short)sizes.Length);
        var at = 6 + 16 * sizes.Length;
        for (var i = 0; i < sizes.Length; i++)
        {
            file.Write((byte)(sizes[i] % 256)); file.Write((byte)(sizes[i] % 256));       // 0 means 256
            file.Write((short)0); file.Write((short)1); file.Write((short)32);
            file.Write(pictures[i].Length); file.Write(at);
            at += pictures[i].Length;
        }
        foreach (var picture in pictures) file.Write(picture);
    }

    // MARK: PDF

    /// A PDF being written, a picture on each page. The pages go straight to the file, so many photos don't fill the memory.
    public sealed class PdfWriter(string path) : IDisposable
    {
        private readonly FileStream _file = File.Create(path);
        private readonly List<long> _places = [];
        private readonly List<int> _pages = [];
        private const int Long = 842;                               // the long side of A4, in points

        public async Task AddAsync(Picture p, string quality)
        {
            if (_places.Count == 0) { Text("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n"); _places.AddRange([0, 0]); }       // 1: catalog, 2: pages
            var jpeg = await EncodeAsync(p with { Details = [] }, "jpg", quality);
            var scale = (double)Long / Math.Max(p.Width, p.Height);
            string w = Number(p.Width * scale), h = Number(p.Height * scale);
            var picture = Begin();
            Text($"<< /Type /XObject /Subtype /Image /Width {p.Width} /Height {p.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
            _file.Write(jpeg);
            Text("\nendstream\nendobj\n");
            var draw = $"q {w} 0 0 {h} 0 0 cm /P Do Q";
            var content = Begin();
            Text($"<< /Length {draw.Length} >>\nstream\n{draw}\nendstream\nendobj\n");
            _pages.Add(Begin());
            Text($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Resources << /XObject << /P {picture} 0 R >> >> /Contents {content} 0 R >>\nendobj\n");
        }

        public void Finish()
        {
            _places[0] = _file.Position;
            Text("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            _places[1] = _file.Position;
            Text($"2 0 obj\n<< /Type /Pages /Count {_pages.Count} /Kids [{string.Join(' ', _pages.Select(n => $"{n} 0 R"))}] >>\nendobj\n");
            var table = _file.Position;
            Text($"xref\n0 {_places.Count + 1}\n0000000000 65535 f \n");
            foreach (var place in _places) Text($"{place:0000000000} 00000 n \n");
            Text($"trailer\n<< /Size {_places.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        }

        private int Begin() { _places.Add(_file.Position); Text($"{_places.Count} 0 obj\n"); return _places.Count; }
        private void Text(string text) => _file.Write(Encoding.Latin1.GetBytes(text));
        private static string Number(double n) => n.ToString("0.##", CultureInfo.InvariantCulture);
        public void Dispose() => _file.Dispose();
    }

    /// Every page as a picture in `folder`, named like the PDF. `page` hears how many are done, of how many.
    public static async Task<int> PagesAsync(string pdf, string folder, string name, ConvertChoice c, Action<int, int> page, CancellationToken ct)
    {
        PdfDocument document;
        try { document = await PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(pdf)); }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x8007052B)) { throw new InvalidDataException("The PDF has a password."); }
        var digits = document.PageCount.ToString().Length;
        for (uint i = 0; i < document.PageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var one = document.GetPage(i);
            // A PDF has no pixels of its own: 200 dots per inch reads and prints well (its sizes are in 96ths of an inch).
            var scale = c.Size > 0 ? c.Size / Math.Max(one.Size.Width, one.Size.Height) : Math.Min(200 / 96.0, 10_000 / Math.Max(one.Size.Width, one.Size.Height));
            using var stream = new InMemoryRandomAccessStream();
            await one.RenderToStreamAsync(stream, new PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Max(1, Math.Round(one.Size.Width * scale)), DestinationHeight = (uint)Math.Max(1, Math.Round(one.Size.Height * scale)),
            });
            stream.Seek(0);
            var file = Path.Combine(folder, (document.PageCount == 1 ? name : $"{name} {(i + 1).ToString().PadLeft(digits, '0')}") + "." + c.Format);
            await WriteAsync(await ReadAsync(stream, 0, turn: false), c.Format, c.Quality, file);
            page((int)i + 1, (int)document.PageCount);
        }
        return (int)document.PageCount;
    }
}
