using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Drop;

/// A song in Google Drive. `Folder` is the id of the folder it's in. Album and length are known once the song was on this PC.
public sealed record DriveSong(string Id, string Name, string Ext, string Folder, long Size, string Version, long Date, bool Mine)
{
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public double Seconds { get; init; }
}
public sealed record DriveFolder(string Id, string Name, string Parent);

/// A message for the person. `Help` "api": Google's Drive API has to be turned on first.
public sealed class DriveException(string message, string? help = null) : Exception(message) { public string? Help => help; }

/// The songs in RS's Google Drive (Music › This PC). Grim may only read there. A song plays while it comes in and then stays on this PC, up to the
/// space chosen for it; the ones not played for the longest go first. The list and the songs are in %LOCALAPPDATA%\Grim\DriveMusic.
/// Knows nothing about WinUI, so tests\sync runs this same file.
public sealed partial class DriveMusic : IDisposable
{
    public const string ApiPage = "https://console.cloud.google.com/apis/library/drive.googleapis.com";
    private const string FolderType = "application/vnd.google-apps.folder";
    private const int Part = 1 << 20, First = 128 << 10;
    public static readonly int[] Spaces = [500, 2000, 5000, 20000];                 // MB

    public sealed class Options
    {
        public string Folder { get; set; } = "";                                    // only the songs in here; empty: the whole Drive
        public bool Shared { get; set; } = true;
        public int Space { get; set; } = 2000;
        public string? SaveTo { get; set; }
    }
    private sealed record Listed(DateTimeOffset At, int Unplayable, DriveSong[] Songs, DriveFolder[] Folders);
    private sealed class Fetch(bool keep)
    {
        public readonly CancellationTokenSource Stop = new();
        public volatile bool Keep = keep;                                           // being saved: goes on when another song plays
        public long Have;
        public Task<bool> Done = Task.FromResult(false);
    }
    public sealed record Bytes(byte[] Data, long From, long Length, string Type);

    private readonly HttpClient _http;
    private readonly string _folder, _optionsFile, _api;
    private readonly Func<byte[], byte[]> _lock;
    private readonly Func<string, CancellationToken, Task<DriveKeys>> _renew;
    private readonly Func<string, Task<FileFacts>> _facts;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _keyTurn = new(1), _listTurn = new(1);
    private readonly Dictionary<string, Fetch> _fetches = [];
    private readonly HashSet<string> _failed = [], _here = [];
    private readonly Queue<string> _toSave = [];
    private CancellationTokenSource _stop = new();
    private CancellationTokenSource? _saveStop;
    private DriveKeys? _keys;
    private Dictionary<string, DriveSong> _songs = [];
    private Dictionary<string, DriveFolder> _folders = [];
    private int _turn;

    /// `locks` and `unlocks` protect the key to Drive on disk; `renew` gets a new one for an hour; `facts` reads a song's title and length.
    public DriveMusic(HttpClient http, string folder, string optionsFile, Func<byte[], byte[]> locks, Func<byte[], byte[]> unlocks,
        Func<string, CancellationToken, Task<DriveKeys>> renew, Func<string, Task<FileFacts>> facts, string api = "https://www.googleapis.com/drive/v3")
    {
        (_http, _folder, _optionsFile, _lock, _renew, _facts, _api) = (http, folder, optionsFile, locks, renew, facts, api);
        Choice = Read<Options>(optionsFile) ?? new();
        try { if (File.Exists(KeyFile)) _keys = new(Encoding.UTF8.GetString(unlocks(File.ReadAllBytes(KeyFile))), "", default); }
        catch (Exception ex) { Log.Quiet(ex); }
        if (Read<Listed>(ListFile) is { Songs: not null, Folders: not null } l) Take(l);
        Directory.CreateDirectory(Songs);
        foreach (var file in Directory.EnumerateFiles(Songs))
            if (file.EndsWith(".part", StringComparison.Ordinal)) Delete(file); else _here.Add(Path.GetFileNameWithoutExtension(file));
    }

    private string KeyFile => Path.Combine(_folder, "key.bin");
    private string ListFile => Path.Combine(_folder, "songs.json");
    private string Songs => Path.Combine(_folder, "songs");
    private string PathOf(DriveSong s) => Path.Combine(Songs, s.Id + s.Ext);

    public Options Choice { get; }
    public bool Connected => _keys is not null;
    public bool Busy { get; private set; }
    public string? Problem { get; private set; }
    public string? Help { get; private set; }
    public DateTimeOffset? At { get; private set; }
    /// Songs in formats Grim's player can't open.
    public int Unplayable { get; private set; }
    /// What is being saved: how many are done, of how many, and how many didn't work.
    public (int Done, int Total, int Failed)? Saving { get; private set; }

    public event Action? Changed;
    public event Action? ListChanged;
    /// It's on this PC now, or no longer.
    public event Action<DriveSong>? SongChanged;
    public event Action<string>? Notice;

    // MARK: The connection

    public async Task ConnectAsync(DriveKeys keys)
    {
        Directory.CreateDirectory(_folder);
        await File.WriteAllBytesAsync(KeyFile, _lock(Encoding.UTF8.GetBytes(keys.Refresh)));
        _keys = keys;
        Log.Info("drive", "Connected");
        await RefreshAsync();
    }

    /// Forgets the key, the list and the songs kept here. Saved songs stay.
    public void Disconnect()
    {
        _stop.Cancel();
        _stop = new();
        StopSaving();
        lock (_gate)
        {
            _keys = null;
            (_songs, _folders, At, Unplayable) = ([], [], null, 0);
            _here.Clear();
            _failed.Clear();
        }
        Delete(KeyFile);
        Delete(ListFile);
        foreach (var file in Directory.EnumerateFiles(Songs)) Delete(file);
        (Problem, Help) = (null, null);
        Log.Info("drive", "Disconnected");
        ListChanged?.Invoke();
        Changed?.Invoke();
    }

    private async Task<string> KeyAsync(string? refused, CancellationToken ct)
    {
        await _keyTurn.WaitAsync(ct);
        try
        {
            var keys = _keys ?? throw new DriveOffException();
            if (keys.Access != "" && keys.Access != refused && keys.Until > DateTimeOffset.Now.AddMinutes(1)) return keys.Access;
            try
            {
                var fresh = await _renew(keys.Refresh, ct);
                if (ReferenceEquals(_keys, keys)) _keys = fresh;                    // not disconnected meanwhile
                return fresh.Access;
            }
            catch (DriveOffException)
            {
                if (ReferenceEquals(_keys, keys)) { _keys = null; Delete(KeyFile); }
                throw;
            }
        }
        finally { _keyTurn.Release(); }
    }

    /// Asks Drive. Waits and tries again when Google is busy.
    private async Task<HttpResponseMessage> AskAsync(string path, RangeHeaderValue? range, CancellationToken ct)
    {
        string? refused = null;
        for (var tries = 0; ; tries++)
        {
            var key = await KeyAsync(refused, ct);
            using var ask = new HttpRequestMessage(HttpMethod.Get, $"{_api}/{path}");
            ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            ask.Headers.Range = range;
            var answer = await _http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, ct);
            if (answer.IsSuccessStatusCode) return answer;
            using (answer)
            {
                var why = await answer.Content.ReadAsStringAsync(ct);
                if (answer.StatusCode == HttpStatusCode.Unauthorized && refused is null) { refused = key; continue; }
                if (why.Contains("accessNotConfigured") || why.Contains("SERVICE_DISABLED"))
                    throw new DriveException("The Google Drive API is still off in your Google project. Turn it on, wait a minute, then look again.", "api");
                if (answer.StatusCode == HttpStatusCode.NotFound) throw new DriveException("This song isn't in your Drive any more.");
                var busy = (int)answer.StatusCode is 429 or >= 500 || why.Contains("ateLimitExceeded");
                if (!busy || tries >= 3) throw new DriveException($"Google Drive answered with an error ({(int)answer.StatusCode}). Try again later.");
            }
            await Task.Delay(TimeSpan.FromSeconds(1 << tries), ct);
        }
    }

    // MARK: The list

    /// Reads which songs there are.
    public async Task RefreshAsync()
    {
        if (!Connected || !await _listTurn.WaitAsync(0)) return;
        var ct = _stop.Token;
        try
        {
            (Busy, Problem, Help) = (true, null, null);
            Changed?.Invoke();
            var folders = new List<DriveFolder>();
            await foreach (var f in FilesAsync($"mimeType = '{FolderType}'", "id,name,parents", ct))
                folders.Add(new(Text(f, "id"), Text(f, "name"), Parent(f)));
            var songs = new List<DriveSong>();
            var unplayable = 0;
            await foreach (var f in FilesAsync("(mimeType contains 'audio/' or mimeType = 'application/ogg' or mimeType = 'application/x-flac')",
                "id,name,mimeType,size,modifiedTime,md5Checksum,parents,ownedByMe,capabilities/canDownload", ct))
            {
                var name = Text(f, "name");
                if (!IdShape().IsMatch(Text(f, "id")) || SetupBackup.Flag(f["capabilities"] as JsonObject ?? [], "canDownload") == false) continue;
                if (Ending(name, Text(f, "mimeType")) is not { } ext || !long.TryParse(Text(f, "size"), out var size) || size == 0) { unplayable++; continue; }
                var (artist, title) = Named(name);
                songs.Add(new(Text(f, "id"), name, ext, Parent(f), size, Text(f, "md5Checksum"),
                    DateTimeOffset.TryParse(Text(f, "modifiedTime"), out var date) ? date.ToUnixTimeMilliseconds() : 0, SetupBackup.Flag(f, "ownedByMe") != false) { Artist = artist, Title = title });
            }
            lock (_gate)
            {
                ct.ThrowIfCancellationRequested();
                for (var i = 0; i < songs.Count; i++)
                {
                    if (!_songs.TryGetValue(songs[i].Id, out var old)) continue;
                    if (old.Version == songs[i].Version && old.Size == songs[i].Size && old.Name == songs[i].Name)
                        songs[i] = songs[i] with { Title = old.Title, Artist = old.Artist, Album = old.Album, Seconds = old.Seconds };
                    else if (old.Version != songs[i].Version || old.Ext != songs[i].Ext) Drop(old);           // another recording under the same id
                }
                var ids = songs.Select(s => s.Id).ToHashSet();
                foreach (var gone in _songs.Values.Where(s => !ids.Contains(s.Id)).ToList()) Drop(gone);
                Take(new(DateTimeOffset.Now, unplayable, [.. songs.DistinctBy(s => s.Id)], [.. folders.DistinctBy(f => f.Id)]));
                Save();
            }
            ListChanged?.Invoke();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { Fail(ex); }
        finally { Busy = false; _listTurn.Release(); Changed?.Invoke(); }
    }

    public void Fail(Exception ex)
    {
        Log.Warn("drive", $"Failed: {ex.GetType().Name}");
        (Problem, Help) = (Say(ex), (ex as DriveException)?.Help);
        Changed?.Invoke();
    }

    public static string Say(Exception ex) => ex is DriveException or DriveOffException or AccountException ? ex.Message
        : ex is IOException and not HttpIOException ? "The song couldn't be written on this PC. Is the drive full?" : "Google Drive can't be reached. Check your internet.";

    private async IAsyncEnumerable<JsonObject> FilesAsync(string query, string fields, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        string? next = null;
        do
        {
            using var answer = await AskAsync($"files?pageSize=1000&q={Uri.EscapeDataString(query + " and trashed = false")}&fields={Uri.EscapeDataString($"nextPageToken,files({fields})")}"
                + (next is null ? "" : $"&pageToken={Uri.EscapeDataString(next)}"), null, ct);
            var body = JsonNode.Parse(await answer.Content.ReadAsStringAsync(ct)) as JsonObject ?? [];
            foreach (var f in body["files"] as JsonArray ?? []) if (f is JsonObject file) yield return file;
            next = SetupBackup.Text(body, "nextPageToken");
        } while (next is not null);
    }

    private static string Text(JsonObject f, string key) => SetupBackup.Text(f, key) ?? "";
    private static string Parent(JsonObject f) => f["parents"] is JsonArray { Count: > 0 } p ? p[0]!.ToString() : "";

    [GeneratedRegex(@"^[A-Za-z0-9_-]{10,200}\z")]
    private static partial Regex IdShape();

    /// The ending a song is kept with. Files in Drive may have none, then their type says it. Null: Grim can't play it.
    public static string? Ending(string name, string type)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (FilePreview.Media.TryGetValue(ext, out var media) && media.StartsWith("audio/")) return ext;
        return FileKinds.Of(name) == FileKind.Audio ? null : type switch
        {
            "audio/mpeg" or "audio/mp3" => ".mp3", "audio/mp4" or "audio/x-m4a" => ".m4a", "audio/flac" or "audio/x-flac" or "application/x-flac" => ".flac",
            "audio/wav" or "audio/x-wav" => ".wav", "audio/ogg" or "application/ogg" => ".ogg", "audio/aac" => ".aac", _ => null,
        };
    }

    [GeneratedRegex(@"^\d{1,3}\s*[-–.]\s+(?=\S)")]
    private static partial Regex Number();

    /// "03 - Artist - Title.mp3" → artist and title, until the song itself says more.
    public static (string? Artist, string Title) Named(string name)
    {
        var bare = FileKinds.Of(name) == FileKind.Audio ? Path.GetFileNameWithoutExtension(name) : name;
        bare = Number().Replace(bare.Trim(), "");
        var at = bare.IndexOf(" - ", StringComparison.Ordinal);
        return at > 0 && bare[(at + 3)..].Trim() is { Length: > 0 } title ? (bare[..at].Trim(), title) : (null, bare);
    }

    private void Take(Listed l)
    {
        (_songs, _folders) = (l.Songs.ToDictionary(s => s.Id), l.Folders.ToDictionary(f => f.Id));
        (At, Unplayable) = (l.At, l.Unplayable);
    }

    private void Save() => Write(ListFile, new Listed(At ?? DateTimeOffset.Now, Unplayable, [.. _songs.Values], [.. _folders.Values]));

    /// A folder and the ones it's in, the outermost first.
    private List<DriveFolder> Above(string id)
    {
        var path = new List<DriveFolder>();
        while (path.Count < 50 && _folders.TryGetValue(id, out var f)) { path.Insert(0, f); id = f.Parent; }
        return path;
    }

    /// The songs that your options let through, with the folders they are in ("Music › Road trip").
    public (List<(DriveSong Song, bool Here)> Songs, List<(string Id, string Path)> Folders) Shown()
    {
        lock (_gate)
        {
            var only = _folders.ContainsKey(Choice.Folder) ? Choice.Folder : "";
            var paths = _songs.Values.Select(s => s.Folder).Distinct().ToDictionary(id => id, Above);
            var songs = _songs.Values.Where(s => (Choice.Shared || s.Mine) && (only == "" || paths[s.Folder].Any(f => f.Id == only)))
                .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => (s, _here.Contains(s.Id))).ToList();
            return (songs, songs.Select(s => s.s.Folder).Distinct().Select(id => (id, string.Join(" › ", paths[id].Select(f => f.Name))))
                .OrderBy(f => f.Item2, StringComparer.CurrentCultureIgnoreCase).ToList());
        }
    }

    /// Every folder with songs in it or below it, to choose one from.
    public List<(string Id, string Path)> Choices()
    {
        lock (_gate)
            return [.. _songs.Values.Select(s => s.Folder).Distinct().SelectMany(Above).DistinctBy(f => f.Id)
                .Select(f => (f.Id, string.Join(" › ", Above(f.Id).Select(x => x.Name)))).OrderBy(f => f.Item2, StringComparer.CurrentCultureIgnoreCase)];
    }

    // MARK: Options

    public void Set(string? folder = null, bool? shared = null, int? space = null, string? saveTo = null)
    {
        lock (_gate)
        {
            if (folder is not null) Choice.Folder = folder;
            if (shared is { } s) Choice.Shared = s;
            if (space is { } mb && Spaces.Contains(mb)) Choice.Space = mb;
            if (saveTo is not null) Choice.SaveTo = saveTo;
            Write(_optionsFile, Choice);
        }
        if (space is not null) MakeRoom(null);
        if (folder is not null || shared is not null) ListChanged?.Invoke();
        Changed?.Invoke();
    }

    /// What the songs kept here take.
    public long Used => new DirectoryInfo(Songs).EnumerateFiles().Sum(f => { try { return f.Length; } catch (IOException) { return 0; } });

    // MARK: Playing

    /// The file on this PC, when the whole song is here.
    public string? FileOf(string id) { lock (_gate) return _songs.TryGetValue(id, out var s) && _here.Contains(id) && File.Exists(PathOf(s)) ? PathOf(s) : null; }

    /// This song plays and that one comes after it: they come in, one after the other, and what else was on its way stops.
    public async Task PlayingAsync(string id, string? next)
    {
        int turn;
        lock (_gate)
        {
            turn = ++_turn;
            _failed.Remove(id);
            foreach (var (other, f) in _fetches) if (other != id && other != next && !f.Keep) f.Stop.Cancel();
        }
        if (Find(id) is not { } song || !await HaveAsync(song) || next is null || turn != _turn) return;
        if (Find(next) is { } after) await HaveAsync(after);
    }

    private DriveSong? Find(string id) { lock (_gate) return _songs.GetValueOrDefault(id); }

    /// A part of the song: from this PC, from what has come in so far, or straight from Drive when it's further on. Null: no such song, or nothing at that place.
    public async Task<Bytes?> ReadAsync(string id, string? range, CancellationToken ct = default)
    {
        if (Find(id) is not { } song || FilePreview.Range(range, song.Size, Part) is not var (from, to)) return null;
        var type = FilePreview.Media[song.Ext];
        var began = Environment.TickCount64;
        while (true)
        {
            var path = PathOf(song);
            if (FileOf(id) is not null)
                try
                {
                    var whole = await PieceAsync(path, from, to, ct);
                    if (from == 0) File.SetLastWriteTimeUtc(path, DateTime.UtcNow);          // when it was last played
                    return new(whole, from, song.Size, type);
                }
                catch (IOException ex) { Log.Quiet(ex); lock (_gate) _here.Remove(id); }     // deleted by hand
            var fetch = Begin(song, keep: false);
            var have = fetch is null ? 0 : Interlocked.Read(ref fetch.Have);
            if (have >= Math.Min(from + First, to + 1))
                try { return new(await PieceAsync(path + ".part", from, Math.Min(to, have - 1), ct), from, song.Size, type); }
                catch (FileNotFoundException) { }                                            // it became whole this very moment
            else if (fetch is null || from > have + Part || Environment.TickCount64 - began > 10_000)
            {
                using var answer = await AskAsync($"files/{id}?alt=media&acknowledgeAbuse=false", new(from, to), ct);
                if (answer.StatusCode != HttpStatusCode.PartialContent && from > 0) throw new DriveException("Google Drive sent another part of the song.");
                await using var body = await answer.Content.ReadAsStreamAsync(ct);
                var direct = new byte[to - from + 1];
                await body.ReadExactlyAsync(direct, ct);
                return new(direct, from, song.Size, type);
            }
            await Task.Delay(30, ct);
        }
    }

    private static async Task<byte[]> PieceAsync(string path, long from, long to, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        file.Position = from;
        var bytes = new byte[to - from + 1];
        await file.ReadExactlyAsync(bytes, ct);
        return bytes;
    }

    private async Task<bool> HaveAsync(DriveSong song, bool keep = false) => FileOf(song.Id) is not null || Begin(song, keep) is { } f && await f.Done;

    /// Lets the song come in, once. Null: it's here already, or didn't work just now.
    private Fetch? Begin(DriveSong song, bool keep)
    {
        lock (_gate)
        {
            if (_fetches.TryGetValue(song.Id, out var on) && !on.Stop.IsCancellationRequested) { on.Keep |= keep; return on; }
            // One that was stopped still has its file open for a moment.
            if (on is not null || _failed.Contains(song.Id) && !keep || _here.Contains(song.Id) && File.Exists(PathOf(song))) return null;
            var fetch = _fetches[song.Id] = new Fetch(keep);
            var ct = CancellationTokenSource.CreateLinkedTokenSource(fetch.Stop.Token, _stop.Token).Token;
            fetch.Done = Task.Run(() => FetchAsync(song, fetch, ct));
            return fetch;
        }
    }

    private async Task<bool> FetchAsync(DriveSong song, Fetch fetch, CancellationToken ct)
    {
        string path = PathOf(song), part = path + ".part";
        try
        {
            using (var answer = await AskAsync($"files/{song.Id}?alt=media", null, ct))
            await using (var body = await answer.Content.ReadAsStreamAsync(ct))
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.Read | FileShare.Delete, 1))
            {
                var buffer = new byte[64 << 10];
                while (await body.ReadAsync(buffer, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), ct) is > 0 and var read)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    await file.FlushAsync(ct);
                    Interlocked.Add(ref fetch.Have, read);
                }
            }
            if (fetch.Have != song.Size) throw new DriveException("The song changed in Drive meanwhile. Look again.");
            File.Move(part, path, overwrite: true);
            var facts = new FileFacts();
            try { facts = await _facts(path).WaitAsync(TimeSpan.FromSeconds(20), ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Log.Quiet(ex); }
            lock (_gate)
            {
                if (ct.IsCancellationRequested && _stop.Token.IsCancellationRequested || !_songs.TryGetValue(song.Id, out var now) || now.Version != song.Version) { Delete(path); return false; }
                song = _songs[song.Id] = now with { Title = facts.Title ?? now.Title, Artist = facts.Artist ?? now.Artist, Album = facts.Album ?? now.Album, Seconds = facts.Seconds > 0 ? facts.Seconds : now.Seconds };
                _here.Add(song.Id);
                Save();
            }
            MakeRoom(song.Id);
            SongChanged?.Invoke(song);
            Changed?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            Delete(part);
            if (ct.IsCancellationRequested) return false;
            lock (_gate) _failed.Add(song.Id);
            Fail(ex);
            return false;
        }
        finally { lock (_gate) if (_fetches.GetValueOrDefault(song.Id) == fetch) _fetches.Remove(song.Id); }
    }

    /// Deletes the songs not played for the longest until the rest fits. Not `but`, which just came.
    private void MakeRoom(string? but)
    {
        var gone = new List<DriveSong>();
        lock (_gate)
        {
            var files = new DirectoryInfo(Songs).EnumerateFiles().Where(f => f.Extension != ".part").OrderBy(f => f.LastWriteTimeUtc).ToList();
            var all = files.Sum(f => f.Length);
            foreach (var f in files)
            {
                if (all <= Choice.Space * 1_000_000L) break;
                var id = Path.GetFileNameWithoutExtension(f.Name);
                if (id == but || !Delete(f.FullName)) continue;
                all -= f.Length;
                _here.Remove(id);
                if (_songs.TryGetValue(id, out var s)) gone.Add(s);
            }
        }
        foreach (var s in gone) SongChanged?.Invoke(s);
    }

    private void Drop(DriveSong s)
    {
        if (_here.Remove(s.Id)) Delete(PathOf(s));
    }

    // MARK: Saving for good

    /// Copies songs to `Choice.SaveTo`, in the folders they have in Drive. There they are like any other file.
    public async Task SaveAsync(IEnumerable<string> ids, string to)
    {
        CancellationToken ct;
        lock (_gate)
        {
            var more = 0;
            foreach (var id in ids.Distinct()) if (_songs.ContainsKey(id) && !_toSave.Contains(id)) { _toSave.Enqueue(id); more++; }
            if (more == 0) return;
            var running = Saving is not null;
            Saving = running ? Saving!.Value with { Total = Saving.Value.Total + more } : (0, more, 0);
            if (running) return;
            _saveStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            ct = _saveStop.Token;
        }
        Changed?.Invoke();
        var stopped = false;
        while (true)
        {
            string id;
            lock (_gate) if (!_toSave.TryDequeue(out id!)) break;
            var ok = false;
            try { ok = Find(id) is { } song && await SaveOneAsync(song, to, ct); }
            catch (OperationCanceledException) { stopped = true; }
            catch (Exception ex) { Fail(ex); }
            lock (_gate)
            {
                if (stopped || !Connected) _toSave.Clear();
                Saving = Saving!.Value with { Done = Saving.Value.Done + (ok ? 1 : 0), Failed = Saving.Value.Failed + (ok ? 0 : 1) };
            }
            Changed?.Invoke();
        }
        (int Done, int Total, int Failed) end;
        lock (_gate) { end = Saving!.Value; Saving = null; _saveStop = null; }
        Changed?.Invoke();
        if (!stopped) Notice?.Invoke(end.Done == end.Total ? $"Saved {end.Done} {(end.Done == 1 ? "song" : "songs")} in {Path.GetFileName(to)}." : $"Saved {end.Done} of {end.Total} songs. The others didn't come; try them again.");
    }

    public void StopSaving() { lock (_gate) _saveStop?.Cancel(); }

    private async Task<bool> SaveOneAsync(DriveSong song, string to, CancellationToken ct)
    {
        List<string> names;
        lock (_gate) names = [.. Above(song.Folder).Select(f => FileName(f.Name))];
        var folder = Path.Combine([to, .. names]);
        var name = FileName(song.Name.EndsWith(song.Ext, StringComparison.OrdinalIgnoreCase) ? song.Name[..^song.Ext.Length] : song.Name);
        var target = Path.Combine(folder, name + song.Ext);
        for (var i = 2; File.Exists(target); i++)
        {
            if (new FileInfo(target).Length == song.Size) return true;               // saved before
            target = Path.Combine(folder, $"{name} ({i}){song.Ext}");
        }
        // One that was just stopped for another song needs a moment.
        for (var tries = 0; !await HaveAsync(song, keep: true).WaitAsync(ct); tries++) { if (tries >= 2) return false; await Task.Delay(300, ct); }
        Directory.CreateDirectory(folder);
        var half = target + ".grim";
        try
        {
            await using (var from = new FileStream(PathOf(song), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            await using (var file = File.Create(half)) await from.CopyToAsync(file, ct);
            File.Move(half, target);
        }
        catch { Delete(half); throw; }
        return true;
    }

    /// A name from Drive as one Windows allows.
    public static string FileName(string name)
    {
        var clean = new string([.. name.Select(c => c < ' ' || "<>:\"/\\|?*".Contains(c) ? '_' : c)]).Trim().TrimEnd('.', ' ');
        if (clean.Length > 120) clean = clean[..120].TrimEnd('.', ' ');
        return clean == "" ? "Song" : Reserved().IsMatch(clean) ? "_" + clean : clean;
    }

    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Reserved();

    // MARK: Files

    private static T? Read<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file)) : null; }
        catch (Exception ex) { Log.Quiet(ex); return null; }
    }

    private static void Write<T>(string file, T value)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file + ".new", JsonSerializer.Serialize(value)); File.Move(file + ".new", file, overwrite: true); }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    private static bool Delete(string file)
    {
        try { File.Delete(file); return true; }
        catch (Exception ex) { Log.Quiet(ex); return false; }
    }

    public void Dispose() => _stop.Cancel();
}
