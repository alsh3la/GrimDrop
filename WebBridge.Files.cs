using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Streams;

namespace Drop;

/// The Files page (Web\js\filelib.js). It names files by their id in the index, never by path.
///   JS → C#: flWatch, flList, flOpen, flShow, flSend, flShelf, flCopy, flPlace, flAdd, flRemove, flRescan
///   C# → JS: {type:"files", …} the overview, {type:"fileList", …} a part of a list
public sealed partial class WebBridge
{
    private bool _filesShown;
    private int _filesBusy;                                    // 0 = idle, 1 = working, 2 = working and out of date again

    private async Task OnFilesAsync(string cmd, JsonNode? msg)
    {
        var files = _window.Files;
        List<string> Chosen() => files.Index.Paths((msg?["ids"] as JsonArray ?? []).Select(i => i!.GetValue<long>()).Take(500)).Where(File.Exists).ToList();
        switch (cmd)
        {
            case "flWatch":
                _filesShown = msg?["on"]?.GetValue<bool>() ?? false;
                PushFiles();
                break;
            case "flList":
                var query = new FileQuery(Str(msg, "view"), Str(msg, "text"), Str(msg, "folder"), Str(msg, "sort"),
                                          msg?["desc"]?.GetValue<bool>() ?? true, msg?["offset"]?.GetValue<int>() ?? 0);
                var token = msg?["token"]?.GetValue<int>() ?? 0;
                var revision = files.Index.Revision;
                var (rows, count, bytes) = await Task.Run(() => files.Index.List(query, files.ReceivedFolder()));
                Post(new { type = "fileList", token, revision, offset = query.Offset, count, bytes, rows = rows.Select(Row) });
                break;
            case "flOpen": case "flShow": case "flSend": case "flShelf": case "flCopy":
                var paths = await Task.Run(Chosen);
                if (paths.Count == 0) { Post(new { type = "mbReply", text = "This file isn't there any more." }); break; }
                if (cmd == "flOpen") MainWindow.OpenFile(paths[0]);
                else if (cmd == "flShow") MainWindow.ShowInFolder(paths[0]);
                else if (cmd == "flSend") _session.Send(paths);
                else if (cmd == "flCopy")
                {
                    _session.CopyLocal(string.Join(Environment.NewLine, paths));
                    Post(new { type = "mbReply", text = paths.Count == 1 ? "Path copied" : $"{paths.Count} paths copied" });
                }
                else
                {
                    _window.Shelf.Add(paths);
                    _window.Shelf.Show();
                }
                break;
            case "flPlace": files.SetPlace(Str(msg, "id"), msg?["on"]?.GetValue<bool>() ?? true); break;
            case "flAdd": if (await _window.PickAnyFolderAsync() is { } folder) files.AddFolder(folder); break;
            case "flRemove": files.RemoveFolder(Str(msg, "path")); break;
            case "flRescan": files.Index.Rescan(); break;
        }
    }

    private static object Row(IndexedFile f) => new
    {
        id = f.Id, name = f.Name, folder = f.Folder, size = f.Size, date = f.Date,
        kind = f.Kind.ToString().ToLowerInvariant(), shot = f.Shot, cloud = f.Cloud, device = f.Device,
    };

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
                        places = files.Places(),
                        drives = FileLibrary.Drives().Select(d => new { name = d.Name, label = d.Label, free = d.Free, total = d.Total }),
                    });
                }
                while (Interlocked.CompareExchange(ref _filesBusy, 0, 1) != 1);
            }
            catch (Exception ex) { Log.Quiet(ex); Interlocked.Exchange(ref _filesBusy, 0); }
        });
    }

    // MARK: Pictures

    /// Small pictures for the lists come from here instead of inside messages. The name can't exist on the internet, so a request never leaves the PC.
    private const string ThumbHost = "https://thumbs.grim.invalid/";
    private readonly SemaphoreSlim _thumbTurns = new(4);

    private void ServeThumbs(CoreWebView2 core)
    {
        core.AddWebResourceRequestedFilter(ThumbHost + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += async (_, e) =>
        {
            if (!e.Request.Uri.StartsWith(ThumbHost, StringComparison.OrdinalIgnoreCase)) return;
            var env = _web.CoreWebView2.Environment;
            using var wait = e.GetDeferral();
            try
            {
                var picture = long.TryParse(new Uri(e.Request.Uri).AbsolutePath.Trim('/'), out var id) ? await ThumbAsync(id) : null;
                if (picture is not var (bytes, type)) { e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", ""); return; }
                var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(bytes.AsBuffer());
                stream.Seek(0);
                e.Response = env.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}\r\nCache-Control: private, max-age=86400");
            }
            catch (Exception ex) { Log.Quiet(ex); }
        };
    }

    private async Task<(byte[], string)?> ThumbAsync(long id)
    {
        await _thumbTurns.WaitAsync();
        try
        {
            return await Task.Run(async () =>
            {
                if (_window.Files.Index.Paths([id]) is not [var path]) return null;
                if (FileKinds.CloudOnly(File.GetAttributes(path))) return null;       // a thumbnail would download it
                return await Thumbnails.BytesAsync(path, 96);
            });
        }
        catch (Exception ex) { Log.Quiet(ex); return null; }
        finally { _thumbTurns.Release(); }
    }
}
