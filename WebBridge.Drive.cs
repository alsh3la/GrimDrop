using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Drop;

/// Music › This PC › Google Drive (Web\js\drive.js, DriveMusic.cs).
///   C# → JS: {type:"drive"} how it's going, {type:"driveSongs"} the list, {type:"driveSong"} one that came to this PC or left it
///   JS → C#: commands that begin with dr.
public sealed partial class WebBridge
{
    private DriveMusic? _drive;
    private CancellationTokenSource? _driveAsks;               // while the browser is open for it
    private static string DefaultSaveTo => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Google Drive");

    private void StartDrive(OwnAccount account)
    {
        _drive = new DriveMusic(new HttpClient { Timeout = Timeout.InfiniteTimeSpan }, AppPaths.File("DriveMusic"), AppPaths.File("drive.json"),
            data => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser),
            data => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser),
            account.RenewDriveAsync, path => WindowsFiles.FactsAsync(path, FileKind.Audio));
        _drive.Changed += PushDrive;
        _drive.ListChanged += PushDriveSongs;
        _drive.SongChanged += PushDriveSong;
        _drive.Notice += Note;
    }

    private void StopDrive()
    {
        if (_drive is not { } d) return;
        d.Changed -= PushDrive;
        d.ListChanged -= PushDriveSongs;
        d.SongChanged -= PushDriveSong;
        d.Notice -= Note;
        d.Dispose();
    }

    private void PushDrive()
    {
        if (!_ready || _drive is not { } d) return;
        Post(new
        {
            type = "drive", connected = d.Connected, asking = _driveAsks is not null, busy = d.Busy, problem = d.Problem, help = d.Help, at = d.At?.ToUnixTimeMilliseconds(),
            unplayable = d.Unplayable, used = d.Used, folder = d.Choice.Folder, shared = d.Choice.Shared, space = d.Choice.Space, spaces = DriveMusic.Spaces,
            saveTo = d.Choice.SaveTo ?? DefaultSaveTo, saving = d.Saving is { } s ? new { done = s.Done, total = s.Total, failed = s.Failed } : null,
        });
    }

    private void PushDriveSongs()
    {
        if (!_ready || _drive is not { } d) return;
        var (songs, folders) = d.Shown();
        Post(new
        {
            type = "driveSongs", songs = songs.Select(s => Row(s.Song, s.Here)), folders = folders.Select(f => new { id = f.Id, path = f.Path }),
            choices = d.Choices().Select(f => new { id = f.Id, path = f.Path }),
        });
    }

    private void PushDriveSong(DriveSong s) { if (_ready) Post(new { type = "driveSong", song = Row(s, _drive?.FileOf(s.Id) is not null) }); }

    private static object Row(DriveSong s, bool here) =>
        new { id = s.Id, name = s.Name, title = s.Title, artist = s.Artist, album = s.Album, seconds = s.Seconds, size = s.Size, date = s.Date, @in = s.Folder, here };

    private async Task OnDriveAsync(string cmd, JsonNode? msg)
    {
        if (_drive is not { } d || _account is not { } account) return;
        switch (cmd)
        {
            case "drConnect":
                if (_driveAsks is not null || !account.SignedIn) break;
                using (var stop = _driveAsks = new CancellationTokenSource())
                {
                    PushDrive();
                    DriveKeys? keys = null;
                    try { keys = await account.ConnectDriveAsync(url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(), stop.Token); }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                    catch (Exception ex) { d.Fail(ex is AccountException ? ex : new DriveException("Your account service can't be reached. Check your internet.")); }
                    _driveAsks = null;
                    if (!stop.IsCancellationRequested) _window.ShowWindow();                     // the browser is in front
                    PushDrive();
                    if (keys is not null) await d.ConnectAsync(keys);
                }
                break;
            case "drStop": _driveAsks?.Cancel(); break;
            case "drOff": d.Disconnect(); break;
            case "drApi": Process.Start(new ProcessStartInfo(DriveMusic.ApiPage) { UseShellExecute = true })?.Dispose(); break;
            // The page is open: new songs show up by themselves.
            case "drShow": if (d.Connected && !(DateTimeOffset.Now - d.At < TimeSpan.FromMinutes(15))) await d.RefreshAsync(); break;
            case "drLook": await d.RefreshAsync(); break;
            case "drPlay": await d.PlayingAsync(Str(msg, "id"), Str(msg, "next") is { Length: > 0 } next ? next : null); break;
            case "drFolder": d.Set(folder: Str(msg, "id")); break;
            case "drShared": d.Set(shared: Yes(msg, "on")); break;
            case "drSpace": d.Set(space: Int(msg, "mb")); break;
            case "drSaveTo": if (await _window.PickAnyFolderAsync() is { } to) d.Set(saveTo: to); break;
            case "drSave":
                await d.SaveAsync((msg?["ids"] as JsonArray ?? []).Select(i => i!.GetValue<string>()), d.Choice.SaveTo ?? DefaultSaveTo);
                break;
            case "drSaveStop": d.StopSaving(); break;
        }
    }

    ///   files.grim.invalid/drive/<id>        a song from Google Drive, in parts
    private async Task<Served?> DriveAsync(string id, string? range)
    {
        if (_drive is not { } d) return null;
        try
        {
            if (await d.ReadAsync(id, range) is not { } part) return null;
            return new Served(await InMemoryAsync(part.Data), part.Type, 206, $"Accept-Ranges: bytes\r\n{KeepNot}\r\nContent-Range: bytes {part.From}-{part.From + part.Data.Length - 1}/{part.Length}");
        }
        catch (Exception ex) { d.Fail(ex); return null; }
    }
}
