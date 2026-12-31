using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Drop;

int passed = 0, failed = 0;
void Check(string what, bool ok, object? got = null)
{
    if (ok) { passed++; return; }
    failed++;
    Console.WriteLine($"FAILED  {what}{(got is null ? "" : $"  (got {got})")}");
}
async Task<bool> Soon(Func<bool> true_) { for (var i = 0; i < 200; i++) { if (true_()) return true; await Task.Delay(25); } return false; }

// Names
Check("artist and title", DriveMusic.Named("03 - Nora Vale - Low Sun.mp3") == ("Nora Vale", "Low Sun") && DriveMusic.Named("07. Tin Roof.flac") == (null, "Tin Roof") && DriveMusic.Named("Mr. Brown.mp3") == (null, "Mr. Brown"));
Check("a name that is a number", DriveMusic.Named("99.mp3") == (null, "99") && DriveMusic.Named("1979 - Live.mp3") == ("1979", "Live"));
Check("which it can play", DriveMusic.Ending("a.MP3", "audio/mpeg") == ".mp3" && DriveMusic.Ending("no ending", "audio/x-m4a") == ".m4a" && DriveMusic.Ending("a.wma", "audio/x-ms-wma") is null);
Check("names for Windows", DriveMusic.FileName("AC/DC: Live?. ") == "AC_DC_ Live_" && DriveMusic.FileName("..") == "Song" && DriveMusic.FileName("con.x") == "_con.x" && DriveMusic.FileName("أغنية") == "أغنية");

using var google = new FakeDrive();
var root = Directory.CreateTempSubdirectory("grim-drive").FullName;
string data = Path.Combine(root, "DriveMusic"), options = Path.Combine(root, "drive.json"), to = Path.Combine(root, "Saved");
var renewed = 0;
var over = false;
byte[] Flip(byte[] d) => [.. d.Select(b => (byte)(b ^ 0x5A))];
DriveMusic New() => new(new HttpClient(new HttpClientHandler { UseProxy = false }), data, options, Flip, Flip,
    (refresh, _) => { renewed++; return over ? throw new DriveOffException() : Task.FromResult(new DriveKeys(refresh, google.Key = "key" + renewed, DateTimeOffset.Now.AddHours(1))); },
    path => Task.FromResult(path.Contains("song-low-sun") ? new FileFacts("Low Sun", "Nora Vale", "Low Sun EP", 1, 201) : new FileFacts()), google.Address);

var d = New();
var notice = "";
d.Notice += n => notice = n;
Check("not connected yet", !d.Connected);
await d.ConnectAsync(new("lasting", google.Key, DateTimeOffset.Now.AddHours(1)));
Check("the list, two pages of it", d.Problem is null && d.Shown().Songs.Count == 5 && d.Unplayable == 1, d.Problem ?? d.Shown().Songs.Count.ToString());
Check("the folders", string.Join("|", d.Shown().Folders.Select(f => f.Path)) == "|Music|Music › Road: trip", string.Join("|", d.Shown().Folders.Select(f => f.Path)));
Check("the key is locked", !File.ReadAllText(Path.Combine(data, "key.bin")).Contains("lasting"));
d.Set(folder: "folder-trip");
Check("one folder", d.Shown().Songs.Count == 2 && d.Choices().Count == 2);
d.Set(folder: "folder-music", shared: false);
Check("a folder with those in it, only mine", d.Shown().Songs.Count == 3, d.Shown().Songs.Count);
d.Set(folder: "gone");
Check("a folder that's gone counts as all", d.Shown().Songs.Count == 4);
d.Set(folder: "", shared: true);

// Playing: at once, while the rest comes in slowly
google.Slow = true;
var began = Environment.TickCount64;
_ = d.PlayingAsync("song-low-sun", null);
var first = await d.ReadAsync("song-low-sun", "bytes=0-");
Check("the beginning comes at once", first is { From: 0, Data.Length: >= 131072 and < FakeDrive.Size, Type: "audio/mpeg" } && first.Length == FakeDrive.Size && google.Same(first.Data, 0), $"{first?.Data.Length} after {Environment.TickCount64 - began} ms");
var end = await d.ReadAsync("song-low-sun", $"bytes={FakeDrive.Size - 1000}-");
Check("the end, before it's here", end is { Data.Length: 1000 } && google.Same(end.Data, FakeDrive.Size - 1000) && google.Ranges == 1);
Check("nothing after the end", await d.ReadAsync("song-low-sun", $"bytes={FakeDrive.Size}-") is null && await d.ReadAsync("no-such-song", null) is null);
google.Slow = false;
Check("then it stays here", await Soon(() => d.FileOf("song-low-sun") is not null) && d.Used == FakeDrive.Size);
Check("with what the file says", d.Shown().Songs.Single(s => s.Song.Id == "song-low-sun") is { Here: true, Song: { Album: "Low Sun EP", Seconds: 201 } });
var asked = google.Asked;
var middle = await d.ReadAsync("song-low-sun", "bytes=1000000-1000099");
Check("and plays without the internet", middle is { Data.Length: 100 } && google.Same(middle.Data, 1000000) && google.Asked == asked);

// The next one gets ready; a skipped one stops
await d.PlayingAsync("song-tin-roof", "song-planets");
Check("the next song is ready", d.FileOf("song-planets") is not null);
google.Slow = true;
var skipped = d.PlayingAsync("song-no-ending", null);
await Task.Delay(150);
await d.PlayingAsync("song-low-sun", null);
await skipped;
Check("a skipped song stops coming", d.FileOf("song-no-ending") is null && !Directory.EnumerateFiles(Path.Combine(data, "songs"), "*.part").Any() && d.Problem is null, d.Problem);
google.Slow = false;

// A key that ran out, Google being busy, and the API being off
google.Key = "another";
await d.RefreshAsync();
Check("a refused key is renewed", d.Problem is null && renewed == 1, d.Problem);
google.Busy = 2;
await d.RefreshAsync();
Check("waits when Google is busy", d.Problem is null && google.Busy == 0, d.Problem);
google.Off = true;
await d.RefreshAsync();
Check("says that the API is off, and keeps the list", d.Help == "api" && d.Shown().Songs.Count == 5, d.Problem);
google.Off = false;

// Space
d.Set(space: 500);
Check("three kept", d.Used == 3 * FakeDrive.Size);
d.Choice.Space = 6;
File.SetLastWriteTimeUtc(d.FileOf("song-tin-roof")!, DateTime.UtcNow.AddDays(-3));
File.SetLastWriteTimeUtc(d.FileOf("song-planets")!, DateTime.UtcNow.AddDays(-2));
await d.PlayingAsync("song-no-ending", null);
Check("the ones not played for the longest go", d.FileOf("song-tin-roof") is null && d.FileOf("song-planets") is null && d.FileOf("song-low-sun") is not null && d.FileOf("song-no-ending") is not null);
Check("a space that isn't offered", ((Func<bool>)(() => { d.Set(space: 1); return d.Choice.Space == 6; }))());

// Saving for good, in the same folders
await d.SaveAsync(["song-low-sun", "song-tin-roof", "song-no-ending", "nonsense"], to);
var saved = Path.Combine(to, "Music", "Road_ trip", "07. Tin Roof.mp3");
Check("saved in its folder", File.Exists(saved) && google.Same(File.ReadAllBytes(saved), 0) && File.Exists(Path.Combine(to, "no ending.m4a")) && notice.StartsWith("Saved 3 songs"), notice);
asked = google.Asked;
await d.SaveAsync(["song-tin-roof"], to);
Check("not twice", google.Asked == asked && Directory.GetFiles(Path.GetDirectoryName(saved)!).Length == 1);
google.Missing = "song-planets";
await d.SaveAsync(["song-planets", "song-low-sun"], to);
Check("one that is gone", notice.StartsWith("Saved 1 of 2") && d.Problem?.Contains("isn't in your Drive") == true, notice);
google.Missing = "";

await d.PlayingAsync("song-low-sun", null);

// After a restart, and when a song changes in Drive
d.Dispose();
d = New();
Check("remembered", d.Connected && d.Shown().Songs.Count == 5 && d.FileOf("song-low-sun") is not null && d.Shown().Songs.Single(s => s.Song.Id == "song-low-sun").Song.Seconds == 201);
google.Version = "2";
await d.RefreshAsync();
Check("another recording replaces the old one", d.Problem is null && d.FileOf("song-low-sun") is null, d.Problem);

over = true;
google.Key = "ended";
await d.RefreshAsync();
Check("Google ended it", !d.Connected && d.Problem!.Contains("Connect Google Drive again") && !File.Exists(Path.Combine(data, "key.bin")));
over = false;
await d.ConnectAsync(new("lasting", google.Key, DateTimeOffset.Now.AddHours(1)));
await d.PlayingAsync("song-low-sun", null);
d.Disconnect();
Check("disconnected: nothing left but what was saved", !d.Connected && d.Shown().Songs.Count == 0 && d.Used == 0 && File.Exists(saved) && !File.Exists(Path.Combine(data, "songs.json")));

d.Dispose();
Directory.Delete(root, recursive: true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

/// Stands in for Google Drive: five songs, one in a format that can't be played, in two pages.
class FakeDrive : IDisposable
{
    public const int Size = 2_500_000;
    public string Address = "", Key = "first", Version = "1", Missing = "";
    public bool Slow, Off;
    public int Asked, Ranges, Busy;
    private readonly byte[] _song = new byte[Size];
    private readonly HttpListener _web = new();

    public bool Same(byte[] data, int from) => data.AsSpan().SequenceEqual(_song.AsSpan(from, data.Length));

    public FakeDrive()
    {
        new Random(1).NextBytes(_song);
        var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var port = ((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        Address = $"http://127.0.0.1:{port}";
        _web.Prefixes.Add(Address + "/");
        _web.Start();
        _ = Task.Run(async () => { while (true) { HttpListenerContext c; try { c = await _web.GetContextAsync(); } catch { return; } _ = Task.Run(() => AnswerAsync(c)); } });
    }

    private async Task AnswerAsync(HttpListenerContext c)
    {
        Interlocked.Increment(ref Asked);
        try
        {
            var (path, q) = (c.Request.Url!.AbsolutePath, c.Request.QueryString);
            void Say(int status, string text) { c.Response.StatusCode = status; c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(text)); }
            if (c.Request.Headers["Authorization"] != "Bearer " + Key) Say(401, "{}");
            else if (Off) Say(403, """{"error":{"errors":[{"reason":"accessNotConfigured"}]}}""");
            else if (Busy > 0) { Busy--; Say(403, """{"error":{"errors":[{"reason":"userRateLimitExceeded"}]}}"""); }
            else if (path == "/files" && q["q"]!.Contains("google-apps.folder"))
                Say(200, """{"files":[{"id":"folder-music","name":"Music","parents":["root-id"]},{"id":"folder-trip","name":"Road: trip","parents":["folder-music"]}]}""");
            else if (path == "/files")
            {
                JsonObject Song(string id, string name, string type, string? parent, bool mine = true)
                {
                    var f = new JsonObject { ["id"] = id, ["name"] = name, ["mimeType"] = type, ["size"] = Size.ToString(), ["md5Checksum"] = Version, ["modifiedTime"] = "2026-12-01T10:00:00.000Z", ["ownedByMe"] = mine };
                    if (parent is not null) f["parents"] = new JsonArray(parent);
                    return f;
                }
                var second = q["pageToken"] == "two";
                var body = new JsonObject { ["files"] = second
                    ? new JsonArray(Song("song-planets", "Juno Park - Paper Planets.mp3", "audio/mpeg", "folder-music", mine: false), Song("song-no-ending", "no ending", "audio/x-m4a", null), Song("song-old-format", "a.wma", "audio/x-ms-wma", null))
                    : new JsonArray(Song("song-low-sun", "low sun.mp3", "audio/mpeg", "folder-music"), Song("song-tin-roof", "07. Tin Roof.mp3", "audio/mpeg", "folder-trip"), Song("song-rain-one", "Rain.flac", "audio/flac", "folder-trip")) };
                if (!second) body["nextPageToken"] = "two";
                Say(200, body.ToJsonString());
            }
            else if (path == "/files/" + Missing) Say(404, "{}");
            else
            {
                int from = 0, to = Size - 1;
                if (c.Request.Headers["Range"] is { } range)
                {
                    Ranges++;
                    var ends = range["bytes=".Length..].Split('-');
                    (from, to) = (int.Parse(ends[0]), int.Parse(ends[1]));
                    (c.Response.StatusCode, c.Response.Headers["Content-Range"]) = (206, $"bytes {from}-{to}/{Size}");
                }
                c.Response.ContentLength64 = to - from + 1;
                for (var at = from; at <= to; at += 50_000)
                {
                    await c.Response.OutputStream.WriteAsync(_song.AsMemory(at, Math.Min(50_000, to + 1 - at)));
                    if (Slow && c.Request.Headers["Range"] is null) await Task.Delay(40);
                }
            }
            c.Response.Close();
        }
        catch (Exception) { c.Response.Abort(); }                                    // Grim stopped asking
    }

    public void Dispose() => _web.Close();
}
