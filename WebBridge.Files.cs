using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Streams;

namespace Drop;

/// The Files page (Web\js\files-*.js). It names files by id, never by path; only folders to open are named by path.
///   JS → C#: fl… commands
///   C# → JS: {type:"files", …} the overview, {type:"fileList", …} a part of a list, {type:"filePreview", …}, {type:"fileTree", …}…
public sealed partial class WebBridge
{
    private bool _filesShown;
    private int _filesBusy;                                    // 0 = idle, 1 = working, 2 = working and out of date again

    private static readonly JsonSerializerOptions Loose = new() { PropertyNameCaseInsensitive = true };

    private static bool Yes(JsonNode? msg, string key) => msg?[key]?.GetValue<bool>() ?? false;
    private static int Int(JsonNode? msg, string key) => msg?[key]?.GetValue<int>() ?? 0;
    private static T? As<T>(JsonNode? node) => node is null ? default : node.Deserialize<T>(Loose);

    private static FileQuery Query(JsonNode? msg) =>
        new(Str(msg, "view"), Str(msg, "text"), Str(msg, "folder"), Str(msg, "sort"), msg?["desc"]?.GetValue<bool>() ?? true, Int(msg, "offset"))
        {
            Group = Str(msg, "group"), Heads = Yes(msg, "heads"), Deep = Yes(msg, "deep"), Tag = msg?["tag"]?.GetValue<string>(),
            Rule = msg?["tests"] is JsonArray tests ? FileCollection.Clean(Yes(msg, "any"), As<List<FileTest>>(tests) ?? []) : null,
        };

    private void Say(string text) => Post(new { type = "mbReply", text });

    private async Task OnFilesAsync(string cmd, JsonNode? msg)
    {
        if (await OnChangesAsync(cmd, msg)) return;
        var files = _window.Files;
        Task<List<string>> Chosen() { var ids = (msg?["ids"] as JsonArray ?? []).Select(i => i!.GetValue<long>()).ToList(); return Task.Run(() => files.Paths(ids)); }
        switch (cmd)
        {
            case "flWatch":
                _filesShown = Yes(msg, "on");
                PushFiles();
                break;

            // Lists
            case "flList":
            {
                var query = Query(msg);
                var token = Int(msg, "token");
                var revision = query.View == "dir" ? files.Folder.Revision : query.View == "beside" ? files.Beside.Revision : files.Index.Revision;
                FileList l;
                try { l = await files.ListAsync(query, Yes(msg, "hidden")); }
                catch (OperationCanceledException) { break; }          // another folder was opened meanwhile
                Post(new { type = "fileList", token, revision, offset = query.Offset, count = l.Count, bytes = l.Bytes, rows = l.Files.Select(Row), groups = l.Groups, error = l.Error });
                break;
            }
            case "flSongs":                                              // the songs of a playlist (Web\js\music.js), as they are now
                var songs = (msg?["paths"] as JsonArray ?? []).Select(p => p?.GetValue<string>()).OfType<string>().Take(500).ToList();
                var known = await Task.Run(() => files.Index.Known(songs));
                Post(new { type = "songs", token = Int(msg, "token"), rows = songs.Select(p => known.GetValueOrDefault(p)).OfType<IndexedFile>().Where(f => f.Kind == FileKind.Audio && !f.Cloud).Select(Row) });
                break;
            case "flDrives":                                             // Home's Storage card
                Post(new { type = "drives", drives = (await Task.Run(FileLibrary.Drives)).Select(d => new { name = d.Name, label = d.Label, free = d.Free, total = d.Total }) });
                break;
            case "flIds":
                try { Post(new { type = "fileIds", token = Int(msg, "token"), ids = await files.IdsAsync(Query(msg), Yes(msg, "hidden"), Int(msg, "from"), Math.Clamp(Int(msg, "count"), 0, 20_000)) }); }
                catch (OperationCanceledException) { }
                break;
            case "flFind":
                try { Post(new { type = "fileFound", token = Int(msg, "token"), at = await files.Folder.FindAsync(Query(msg), Yes(msg, "hidden"), Str(msg, "start"), Int(msg, "after")) }); }
                catch (OperationCanceledException) { }
                break;
            case "flTree":
                var parent = Str(msg, "path");
                var hidden = Yes(msg, "hidden");
                Post(new { type = "fileTree", path = parent, folders = await Task.Run(() => FolderView.Folders(parent, hidden)) });
                break;
            case "flPin": files.Pin(Str(msg, "path"), Yes(msg, "on")); PushFiles(); break;
            case "flTerminal": OpenTerminal(Str(msg, "path")); break;
            case "flPreview": await PreviewAsync(msg?["id"]?.GetValue<long>() ?? 0); break;

            // Actions
            case "flConvert": if (await Chosen() is { Count: > 0 } toConvert) AddToConverter(toConvert); else Say("This file isn't there any more."); break;
            case "flOpen": case "flShow": case "flSend": case "flShelf": case "flCopy": case "flPicture":
                var paths = await Chosen();
                if (paths.Count == 0) { Say("This file isn't there any more."); break; }
                if (cmd == "flOpen") Process.Start(new ProcessStartInfo(paths[0]) { UseShellExecute = true });
                else if (cmd == "flShow") Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{paths[0]}\"") { UseShellExecute = true });
                else if (cmd == "flSend") _session.Send(paths);
                else if (cmd == "flCopy")
                {
                    _session.CopyLocal(string.Join(Environment.NewLine, paths));
                    Say(paths.Count == 1 ? "Path copied" : $"{paths.Count} paths copied");
                }
                else if (cmd == "flPicture") await CopyPictureAsync(paths[0]);
                else
                {
                    _window.Shelf.Add(paths);
                    _window.Shelf.Show();
                }
                break;

            // Tags, favorites, collections, screenshots, watching
            case "flStar": { var on = Yes(msg, "on"); files.Marks.Star(await Chosen(), on); break; }
            case "flTag": { var on = Yes(msg, "on"); var name = Str(msg, "tag"); if (files.Tags().Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) files.Marks.Tag(await Chosen(), name, on); break; }
            case "flTagSave": files.SaveTag(msg?["was"]?.GetValue<string>(), Str(msg, "name"), Str(msg, "color")); break;
            case "flTagDelete": files.DeleteTag(Str(msg, "name")); break;
            case "flCount": Post(new { type = "fileCount", token = Int(msg, "token"), count = await Task.Run(() => files.Index.Count(Query(msg), files.ReceivedFolder())) }); break;
            case "flCollSave":
                var rule = FileCollection.Clean(Yes(msg, "any"), As<List<FileTest>>(msg?["tests"]) ?? []);
                if (Str(msg, "name").Trim() is { Length: > 0 } called)
                    files.SaveCollection(new FileCollection { Id = Str(msg, "id"), Name = called[..Math.Min(60, called.Length)], Icon = Str(msg, "icon"), Pinned = Yes(msg, "pinned"), Any = rule.Any, Tests = rule.Tests });
                break;
            case "flCollDelete": files.DeleteCollection(Str(msg, "id")); break;
            case "flPickFolder": if (await _window.PickAnyFolderAsync() is { } picked) Post(new { type = "filePicked", path = picked }); break;
            case "flShot": { var on = Yes(msg, "on"); files.SetShot(await Chosen(), on); break; }
            case "flReadShots": files.ReadShots = Yes(msg, "on"); break;
            case "flWatched":
                if (files.PathOf(msg?["id"]?.GetValue<long>() ?? 0) is { } seen) files.Index.NoteWatched(seen, msg?["seconds"]?.GetValue<double>() ?? 0, msg?["length"]?.GetValue<double>() ?? 0);
                break;

            // Which folders are in it
            case "flPlace": files.SetPlace(Str(msg, "id"), msg?["on"]?.GetValue<bool>() ?? true); break;
            case "flAdd": if (await _window.PickAnyFolderAsync() is { } folder) files.AddFolder(folder); break;
            case "flRemove": files.RemoveFolder(Str(msg, "path")); break;
            case "flRescan": files.Index.Rescan(); break;
        }
    }

    /// The folder that is open in the Folders tab changed: the page asks for it again.
    private void PushFolder() => Post(new { type = "fileFolder", revision = _window.Files.Folder.Revision });

    /// From Spotlight.
    public void OpenFolder(string path) => Post(new { type = "fileGo", path });

    private static void OpenTerminal(string folder)
    {
        if (!Directory.Exists(folder)) return;
        try { Process.Start(new ProcessStartInfo("wt.exe") { UseShellExecute = true, ArgumentList = { "-d", folder } }); }
        catch { Process.Start(new ProcessStartInfo("powershell.exe") { UseShellExecute = true, WorkingDirectory = folder }); }
    }

    private async Task CopyPictureAsync(string path)
    {
        try
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetBitmap(RandomAccessStreamReference.CreateFromFile(await Windows.Storage.StorageFile.GetFileFromPathAsync(path)));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            Say("Picture copied");
        }
        catch (Exception ex) { Log.Quiet(ex); Say("This picture couldn't be copied."); }
    }

    private object Row(IndexedFile f)
    {
        var (star, tags) = _window.Files.Marks.Of(f.Path);
        return new
        {
            id = f.Id, name = f.Name, folder = f.Folder, size = f.Size, date = f.Date, kind = f.IsFolder ? "folder" : f.Kind.ToString().ToLowerInvariant(),
            dir = f.IsFolder, shot = f.Shot, cloud = f.Cloud, device = f.Device, game = f.Game, hidden = f.Hidden, star, tags,
            title = f.Facts?.Title, artist = f.Facts?.Artist, album = f.Facts?.Album, seconds = f.Facts?.Seconds, width = f.Facts?.Width, height = f.Facts?.Height,
        };
    }

    /// The overview, only while the page is open. The index is asked on another thread, once at a time.
    private void PushFiles()
    {
        if (!_filesShown) return;
        if (Interlocked.CompareExchange(ref _filesBusy, 1, 0) != 0) { Interlocked.Exchange(ref _filesBusy, 2); return; }
        _ = Task.Run(() =>
        {
            try
            {
                do
                {
                    Interlocked.Exchange(ref _filesBusy, 1);
                    var files = _window.Files;
                    var index = files.Index;
                    var revision = index.Revision;
                    var got = files.ReceivedFolder();
                    Post(new
                    {
                        type = "files",
                        revision, scanning = index.IsScanning, paused = index.IsPaused, thumbs = true,
                        totals = index.Totals(got), recent = index.Recent(8).Select(Row),
                        places = files.Places(), pins = files.Pins(), tags = files.Tags(), devices = index.Devices(), readShots = files.ReadShots, missing = files.Marks.Missing,
                        starred = files.Marks.With("").Count, cutOff = files.Ops.Jobs(count: 1) is [{ State: JobState.Interrupted }],
                        collections = files.Collections().Select(c => new { c.Id, c.Name, c.Icon, c.Pinned, c.Any, c.Tests, count = index.Count(new FileQuery("all") { Rule = c.Rule }, got) }),
                        drives = FileLibrary.Drives().Select(d => new { name = d.Name, label = d.Label, free = d.Free, total = d.Total }),
                    });
                }
                while (Interlocked.CompareExchange(ref _filesBusy, 0, 1) != 1);
            }
            catch (Exception ex) { Log.Quiet(ex); Interlocked.Exchange(ref _filesBusy, 0); }
        });
    }

    // MARK: Preview

    private async Task PreviewAsync(long id)
    {
        var files = _window.Files;
        object? answer = null;
        try { answer = await Task.Run(() => MakePreviewAsync(files, id)); }
        catch (Exception ex) { Log.Quiet(ex); }
        Post(answer ?? new { type = "filePreview", id, how = "none", note = "This file can't be read right now." });
    }

    private static async Task<object?> MakePreviewAsync(FileLibrary files, long id)
    {
        if (files.PathOf(id) is not { } path || files.Folder.Item(path) is not { } f) return new { type = "filePreview", id, how = "none", note = "This file isn't there any more." };
        var details = new List<(string, string)>();
        string how = "icon", ext = Path.GetExtension(path);
        string? note = null;
        FilePreview.TextPart? text = null;
        FilePreview.ZipPart? zip = null;
        var pages = 0;
        var watched = files.Index.Watched(path);

        if (f.IsFolder) how = "folder";
        else if (f.Cloud) { how = "cloud"; note = "This file is only in the cloud. Opening it downloads it."; }
        else if (f.Size == 0) { how = "none"; note = "This file is empty."; }
        else
            try
            {
                if (f.Kind == FileKind.Picture)
                {
                    how = "image";
                    try { details.AddRange(await WindowsFiles.PictureAsync(path)); } catch (Exception ex) { Log.Quiet(ex); }
                }
                else if (f.Kind is FileKind.Video or FileKind.Audio)
                {
                    how = !FilePreview.Media.ContainsKey(ext) ? "icon" : f.Kind == FileKind.Video ? "video" : "audio";
                    if (how == "icon") note = "Grim can't play this kind of file. Open it in your usual player.";
                    try
                    {
                        var x = await WindowsFiles.FactsAsync(path, f.Kind);
                        if (x.Title is not null) details.Add(("Title", x.Title));
                        if (x.Artist is not null) details.Add(("Artist", x.Artist));
                        if (x.Album is not null) details.Add(("Album", x.Album));
                        if (x.Seconds > 0) details.Add(("Length", TimeSpan.FromSeconds(Math.Round(x.Seconds)).ToString(x.Seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss")));
                        if (x.Width > 0) details.Add(("Dimensions", $"{x.Width} × {x.Height}"));
                    }
                    catch (Exception ex) { Log.Quiet(ex); }
                }
                else if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) { pages = await WindowsFiles.PdfPagesAsync(path); how = "pdf"; details.Add(("Pages", pages.ToString())); }
                else if (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase)) { zip = FilePreview.Zip(path); how = "zip"; }
                else if (f.Kind is FileKind.Other or FileKind.Document && FilePreview.Text(path) is { } t) { text = t; how = "text"; }
            }
            catch (Exception ex)
            {
                Log.Quiet(ex);
                how = "none";
                note = ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? "This PDF can't be shown. It may be damaged or need a password." : "This file can't be shown. It may be damaged.";
            }
        if (f.Shot && files.Index.Words(path) is { Length: > 0 } words) details.Add(("Text in it", words));
        return new
        {
            type = "filePreview", id, name = f.Name, folder = f.Folder, dir = f.IsFolder, how, note, size = f.Size, date = f.Date, pages,
            kind = f.IsFolder ? "folder" : f.Kind.ToString().ToLowerInvariant(),
            text = text?.Text, more = text?.More ?? false,
            entries = zip?.Entries.Select(e => new { name = e.Name, size = e.Size }), entryCount = zip?.Count, entryBytes = zip?.Bytes,
            details = details.Select(d => new { label = d.Item1, value = d.Item2 }), resume = watched?.Seconds,
        };
    }

    // MARK: Pictures, sound and video

    /// Files reach the page through these addresses instead of inside messages. The names can't exist on the internet, so a request never leaves the PC.
    ///   thumbs.grim.invalid/<id>?s=96        Explorer's small picture
    ///   files.grim.invalid/raw/<id>          the file itself, in parts when the page asks for parts
    ///   files.grim.invalid/picture/<id>      a picture as JPEG or in its own format, whichever the page can draw
    ///   files.grim.invalid/vault/<id>        a file in the vault, while it's open (WebBridge.Vault.cs)
    ///   files.grim.invalid/pdf/<id>/<page>   a page of a PDF
    private const string ThumbHost = "https://thumbs.grim.invalid/", FileHost = "https://files.grim.invalid/";
    private const long PartBytes = 4 << 20;
    private readonly SemaphoreSlim _thumbTurns = new(4);

    private sealed record Served(IRandomAccessStream? Body, string Type, int Status = 200, string Extra = "");

    private void ServeThumbs(CoreWebView2 core)
    {
        core.AddWebResourceRequestedFilter(ThumbHost + "*", CoreWebView2WebResourceContext.All);
        core.AddWebResourceRequestedFilter(FileHost + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += async (_, e) =>
        {
            var uri = e.Request.Uri;
            var small = uri.StartsWith(ThumbHost, StringComparison.OrdinalIgnoreCase);
            if (!small && !uri.StartsWith(FileHost, StringComparison.OrdinalIgnoreCase)) return;
            var env = _web.CoreWebView2.Environment;
            var range = e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : null;
            using var wait = e.GetDeferral();
            try
            {
                var s = await Task.Run(() => small ? ThumbAsync(new Uri(uri)) : ServeAsync(new Uri(uri), range)) ?? new Served(null, "text/plain", 404);
                // A file is only ever data here: it can't run anything, whatever it says it is.
                e.Response = env.CreateWebResourceResponse(s.Body, s.Status, s.Status switch { 200 => "OK", 206 => "Partial Content", 416 => "Range Not Satisfiable", 415 => "Unsupported Media Type", _ => "Not Found" },
                    $"Content-Type: {s.Type}\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; sandbox\r\n{s.Extra}");
            }
            catch (Exception ex) { Log.Quiet(ex); }
        };
    }

    private static async Task<IRandomAccessStream> InMemoryAsync(byte[] bytes)
    {
        var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);
        return stream;
    }

    private const string Keep = "Cache-Control: private, max-age=86400", KeepNot = "Cache-Control: no-store";

    private async Task<Served?> ServeAsync(Uri uri, string? range)
    {
        var parts = uri.AbsolutePath.Trim('/').Split('/');
        if (parts.Length > 1 && parts[0] == "vault") return await ServeVaultAsync(parts, range);
        if (parts is ["drive", var song]) return await DriveAsync(song, range);
        if (parts.Length < 2 || !long.TryParse(parts[1], out var id) || _window.Files.PathOf(id) is not { } path || !File.Exists(path)) return null;
        if (FileKinds.CloudOnly(File.GetAttributes(path))) return null;          // reading it would download it
        var ext = Path.GetExtension(path);
        switch (parts[0])
        {
            case "pdf":
                var width = uint.TryParse(uri.Query.TrimStart('?').Split('&')[0].Replace("w=", ""), out var w) ? w : 900;
                return parts.Length > 2 && uint.TryParse(parts[2], out var page) && await WindowsFiles.PdfPageAsync(path, page, width) is { } png ? new Served(await InMemoryAsync(png), "image/png", Extra: Keep) : null;
            case "picture" when !FilePreview.Pictures.ContainsKey(ext):
                try { return new Served(await InMemoryAsync(await WindowsFiles.JpegAsync(path)), "image/jpeg", Extra: Keep); }
                catch (Exception ex) { Log.Quiet(ex); return new Served(null, "text/plain", 415); }
            case "picture":
                return new Served(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete).AsRandomAccessStream(), FilePreview.Pictures[ext], Extra: Keep);
            case "raw" when FilePreview.Media.TryGetValue(ext, out var type):
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    // Always a part, so a 10 GB video starts as fast as a small one; the page asks for the next part by itself.
                    if (FilePreview.Range(range, file.Length, PartBytes) is not var (from, to)) return new Served(null, type, 416, $"Content-Range: bytes */{file.Length}");
                    var bytes = new byte[to - from + 1];
                    file.Position = from;
                    await file.ReadExactlyAsync(bytes);
                    var whole = range is null && bytes.Length == file.Length;
                    return new Served(await InMemoryAsync(bytes), type, whole ? 200 : 206, $"Accept-Ranges: bytes\r\n{KeepNot}{(whole ? "" : $"\r\nContent-Range: bytes {from}-{to}/{file.Length}")}");
                }
            default: return null;
        }
    }

    private async Task<Served?> ThumbAsync(Uri uri)
    {
        var name = uri.AbsolutePath.Trim('/');
        // thumbs.grim.invalid/capture/<id>: the Capture page, whose files may not be in the list of files (yet)
        var captured = name.StartsWith("capture/", StringComparison.Ordinal) ? _window.Capture.PathOf(name["capture/".Length..])
            : name.StartsWith("drive/", StringComparison.Ordinal) ? _drive?.FileOf(name["drive/".Length..]) : null;          // a song's own picture
        if (!long.TryParse(name, out var id) && captured is null) return null;
        var size = uri.Query.Contains("s=256") ? 256u : 96u;
        await _thumbTurns.WaitAsync();
        try
        {
            if ((captured ?? _window.Files.PathOf(id)) is not { } path) return null;
            if (FileKinds.CloudOnly(File.GetAttributes(path))) return null;       // a thumbnail would download it
            return await Thumbnails.BytesAsync(path, size) is var (bytes, type) ? new Served(await InMemoryAsync(bytes), type, Extra: Keep) : null;
        }
        catch (Exception ex) { Log.Quiet(ex); return null; }
        finally { _thumbTurns.Release(); }
    }
}
