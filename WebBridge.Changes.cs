using System.Text.Json.Nodes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Drop;

/// The part of the Files page that changes files (Web\js\filework.js) and looks at the storage (Web\js\filestore.js).
///   C# → JS: {type:"fileJob"} what is running, {type:"fileJobDone"}, {type:"fileClash"} names that are taken, {type:"fileHistory"}, {type:"fileStorage"}
public sealed partial class WebBridge
{
    private bool _storageShown;
    private long _jobTold, _storageTold;

    private void ListenToChanges(bool on)
    {
        var files = _window.Files;
        if (on) { files.Ops.Changed += PushJob; files.Ops.Finished += JobDone; files.StorageChanged += StorageMoved; files.Beside.Changed += PushBeside; files.Sorter.Changed += PushSorter; }
        else { files.Ops.Changed -= PushJob; files.Ops.Finished -= JobDone; files.StorageChanged -= StorageMoved; files.Beside.Changed -= PushBeside; files.Sorter.Changed -= PushSorter; }
    }

    private void PushBeside() => Post(new { type = "fileBeside", revision = _window.Files.Beside.Revision });

    private void PushJob()
    {
        var now = _window.Files.Ops.Progress;
        // Progress comes many times a second; the end always goes through.
        if (now is { Paused: false } && Environment.TickCount64 - Interlocked.Read(ref _jobTold) < 120) return;
        Interlocked.Exchange(ref _jobTold, Environment.TickCount64);
        Post(new { type = "fileJob", now });
    }

    private void JobDone(FileJob job, List<string> problems)
    {
        Post(new { type = "fileJobDone", job = Shown(job), problems = problems.Take(20), more = Math.Max(0, problems.Count - 20) });
        _window.Files.Folder.Forget();                         // also where Windows doesn't report changes
        _window.Files.Beside.Forget();
        if (_storageShown) PushStorage();
    }

    private static object Shown(FileJob j) => new { id = j.Id, at = j.At, @do = j.Undoes is null ? j.Do : "undo", what = j.What, where = j.Where, state = j.State.ToString().ToLowerInvariant(), done = j.Done, failed = j.Failed, canUndo = j.CanUndo };

    /// True when the command was one of these.
    private async Task<bool> OnChangesAsync(string cmd, JsonNode? msg)
    {
        var files = _window.Files;
        var ops = files.Ops;
        List<long> Ids() => (msg?["ids"] as JsonArray ?? []).Select(i => i!.GetValue<long>()).ToList();
        var clash = msg?["clash"]?.GetValue<string>();

        async Task Start(Func<FileRequest?> make)
        {
            var answer = await Task.Run(() => make() is { } request ? ops.Do(request) : new FileAnswer("These files aren’t there any more."));
            if (answer.Problem is { } problem) Say(problem);
            // The page asks what to do and sends the same thing again with the answer.
            if (answer.Clashes is { } names) Post(new { type = "fileClash", names = names.Take(6), count = names.Count, again = new { cmd, msg = msg?.DeepClone() } });
        }

        switch (cmd)
        {
            case "flJob":
            {
                var what = Str(msg, "do");
                var ids = Ids();
                var to = Str(msg, "to");
                if (to.Length == 0 && what is "move" or "copy")
                {
                    if (await _window.PickAnyFolderAsync() is not { } picked) return true;
                    to = picked;
                    msg!["to"] = picked;
                }
                var names = (msg?["names"] as JsonArray)?.Select(n => n!.GetValue<string>()).ToList();
                await Start(() =>
                {
                    // One by one, so that names stay beside their files.
                    var paths = ids.Select(files.PathOf).ToList();
                    if (paths.Contains(null)) return null;
                    var chosen = paths.OfType<string>().ToList();
                    if (Yes(msg, "extra"))
                    {
                        // From the Storage tab: of every duplicate one copy stays, whatever was ticked.
                        var (go, why) = files.Duplicates?.Allowed(chosen) ?? (chosen, null);
                        if (why is not null) Say(why);
                        if (go.Count == 0) return why is null ? null : new FileRequest("bin", [], Clash: "skip");
                        chosen = go.Where(p => Locked(p) is null).ToList();
                    }
                    return new FileRequest(what, chosen, to, names, clash);
                });
                return true;
            }
            case "flClip":
            {
                var ids = Ids();
                var cut = Yes(msg, "cut");
                var chosen = await Task.Run(() => files.Paths(ids));
                try
                {
                    var items = new List<IStorageItem>();
                    foreach (var p in chosen) items.Add(Directory.Exists(p) ? await StorageFolder.GetFolderFromPathAsync(p) : await StorageFile.GetFileFromPathAsync(p));
                    if (items.Count == 0) { Say("These files aren’t there any more."); return true; }
                    var data = new DataPackage { RequestedOperation = cut ? DataPackageOperation.Move : DataPackageOperation.Copy };
                    data.SetStorageItems(items, readOnly: !cut);
                    Clipboard.SetContent(data);
                    Clipboard.Flush();                         // stays when Grim closes, and Explorer can paste it
                    Say($"{(items.Count == 1 ? items[0].Name : $"{items.Count} items")} {(cut ? "cut" : "copied")}. Paste with Ctrl+V, here or in Explorer.");
                }
                catch (Exception ex) { Log.Quiet(ex); Say("Windows didn’t take these files to the clipboard."); }
                return true;
            }
            case "flPaste":
            {
                var to = Str(msg, "to");
                List<string> pasted = [];
                var move = false;
                try
                {
                    var view = Clipboard.GetContent();
                    move = view.RequestedOperation.HasFlag(DataPackageOperation.Move) && !view.RequestedOperation.HasFlag(DataPackageOperation.Copy);
                    if (view.Contains(StandardDataFormats.StorageItems)) pasted = (await view.GetStorageItemsAsync()).Select(i => i.Path).Where(p => p.Length > 0).ToList();
                }
                catch (Exception ex) { Log.Quiet(ex); }
                if (pasted.Count == 0) { Say("There are no files to paste."); return true; }
                await Start(() => new FileRequest(move ? "move" : "copy", pasted, to, null, clash));
                return true;
            }
            case "flUndo":
            {
                var id = msg?["id"]?.GetValue<long>();
                var answer = await Task.Run(() => (id ?? ops.Last()) is { } job ? ops.Undo(job) : new FileAnswer("There is nothing to undo."));
                if (answer.Problem is { } problem) Say(problem);
                return true;
            }
            case "flPause": ops.Pause(Yes(msg, "on")); return true;
            case "flStop": ops.Stop(); return true;
            case "flHistory": Post(new { type = "fileHistory", jobs = (await Task.Run(() => ops.Jobs())).Select(Shown) }); return true;

            case "flStorage":
                _storageShown = Yes(msg, "on");
                if (_storageShown) PushStorage();
                return true;
            case "flScan": _ = files.ScanDriveAsync(Str(msg, "drive")); return true;
            case "flDuplicates": _ = files.FindDuplicatesAsync(); return true;
            case "flStopLook": files.StopLooking(); return true;
            case "flMap":
            {
                var (drive, path) = (Str(msg, "drive"), Str(msg, "path"));
                var part = await Task.Run(() => files.Maps.GetValueOrDefault(drive)?.In(path));
                Post(new
                {
                    type = "fileMap", drive, path, here = part is not null, size = part?.Size, count = part?.Files, restSize = part?.RestSize, restFiles = part?.RestFiles,
                    items = part?.Items.Select(i => new { id = files.Ids.For(i.Path), name = i.Name, path = i.Path, size = i.Size, files = i.Files, dir = i.Folder, kind = FileKinds.Of(i.Name).ToString().ToLowerInvariant() }),
                });
                return true;
            }
            default: return false;
        }
    }

    /// Why this file can't be cleaned up in Storage.
    private string? Locked(string path) => FileKinds.OfGame(path) ? "Part of a game. Uninstall the game instead." : _window.Files.Ops.Guarded(path);

    private void StorageMoved()
    {
        if (!_storageShown) return;
        if (_window.Files.Looking is { } look)
        {
            Post(new { type = "fileLook", what = look.What, files = look.Files, done = look.Done, total = look.Total });
            return;
        }
        PushStorage();
    }

    private void PushStorage() => _ = Task.Run(() =>
    {
        try
        {
            var asked = Interlocked.Increment(ref _storageTold);
            var files = _window.Files;
            var looks = StorageMap.Load(FileLibrary.LooksFile);
            var history = files.Index.DriveHistory();
            object File(string path, long size, long date) => new { id = files.Ids.For(path), name = Path.GetFileName(path), folder = Path.GetDirectoryName(path), size, date, kind = FileKinds.Of(path).ToString().ToLowerInvariant(), locked = Locked(path) };
            object From(IndexedFile f) => File(f.Path, f.Size, f.Date);
            var drives = FileLibrary.Drives().Select(d =>
            {
                var root = d.Name + "\\";
                var map = files.Maps.GetValueOrDefault(root);
                var look = looks.GetValueOrDefault(root);
                return new
                {
                    root, name = d.Name, label = d.Label, free = d.Free, total = d.Total, scanned = map is null ? null : new DateTimeOffset(map.At).ToUnixTimeMilliseconds() as long?, closed = map?.Closed ?? 0,
                    history = history.Where(h => h.Space.Drive == d.Name).TakeLast(180).Select(h => new { day = h.Day, free = h.Space.Free }),
                    since = look?.Before is { } b ? new DateTimeOffset(b.At).ToUnixTimeMilliseconds() as long? : null,
                    grew = look is { Before: { } before, Now: { } now } ? StorageMap.Grew(before, now).Select(g => new { path = g.Path, by = g.By, size = g.Size }) : [],
                    largest = map?.Largest.Take(60).Where(l => System.IO.File.Exists(l.Path)).Select(l => File(l.Path, l.Size, 0)),
                };
            }).ToList();
            var message = new
            {
                type = "fileStorage", drives,
                looking = files.Looking is { } l2 ? new { what = l2.What, files = l2.Files, done = l2.Done, total = l2.Total } : null,
                duplicates = files.Duplicates?.Groups.Take(200).Select(g => new { size = g.Size, extra = g.Extra, copies = g.Copies.Select(c => File(c.Path, g.Size, new DateTimeOffset(c.Modified, TimeSpan.Zero).ToUnixTimeMilliseconds())) }),
                duplicateGroups = files.Duplicates?.Groups.Count, duplicateExtra = files.Duplicates?.Groups.Sum(g => g.Extra),
                installers = files.OldInstallers().Select(From), old = files.OldLarge().Select(From),
            };
            if (asked == Interlocked.Read(ref _storageTold)) Post(message);
        }
        catch (Exception ex) { Log.Quiet(ex); }
    });
}
