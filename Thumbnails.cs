using Windows.Storage;
using Windows.Storage.FileProperties;

namespace Drop;

/// Explorer's thumbnail for a file (a preview for images and videos, the app icon for .exe, the type icon otherwise),
/// as a data: URL for the web UI.
public static class Thumbnails
{
    public static async Task<string?> ForFileAsync(string path, uint size = 48, bool preview = true)
    {
        return await BytesAsync(path, size, preview) is var (bytes, type) ? $"data:{type};base64,{Convert.ToBase64String(bytes)}" : null;
    }

    /// The picture itself and its type ("image/png"), or null.
    public static async Task<(byte[] Bytes, string Type)?> BytesAsync(string path, uint size, bool preview = true)
    {
        for (var attempt = 0; ; attempt++)
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumb = await file.GetThumbnailAsync(preview ? ThumbnailMode.SingleItem : ThumbnailMode.ListView,
                                                           size, ThumbnailOptions.UseCurrentScale);
            if (thumb is null || thumb.Size == 0 || thumb.Size > 512 * 1024) return null;
            using var stream = thumb.AsStreamForRead();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            var type = string.IsNullOrEmpty(thumb.ContentType) ? "image/png" : thumb.ContentType;
            return (memory.ToArray(), type);
        }
        // "Not yet": Windows is still making it. It has it a moment later.
        catch (Exception ex) when (ex.HResult == unchecked((int)0x8000000A) && attempt < 5) { await Task.Delay(150 << attempt); }
        catch (Exception ex) { Log.Quiet(ex); return null; }
    }
}
