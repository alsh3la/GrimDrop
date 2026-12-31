using System.Text.Json.Nodes;

namespace Drop;

/// Lyrics on the Music page (Web\js\lyrics.js): the song's own first, and LRCLIB's only when it has none.
///   JS → C#: commands that begin with ly, each with the song it is about
///   C# → JS: {type:"lyrics"}, {type:"lyricsFound"}
public sealed partial class WebBridge
{
    private readonly LyricsOnline _lyrics = new(LyricsOnline.NewClient(), AppPaths.File("Lyrics"));
    private readonly Dictionary<long, LyricsHit> _lyricsFound = [];
    private CancellationTokenSource? _lyricsAsk, _lyricsSearch;

    /// Where the song in this PC's player is on this PC; null when it isn't, or when reading it would download it.
    /// Songs from Google Drive have their Drive id, a text, and a copy here once they came in.
    private string? SongPath(JsonNode? of) =>
        of is not JsonValue v ? null : v.TryGetValue<string>(out var drive) ? _drive?.FileOf(drive) :
        v.TryGetValue<long>(out var id) && id != 0 && _window.Files.PathOf(id) is { } path && File.Exists(path) && !FileKinds.CloudOnly(File.GetAttributes(path)) ? path : null;

    private async Task OnLyricsAsync(string cmd, JsonNode? msg)
    {
        var about = msg?["song"];
        var key = Str(about, "key");
        var song = new SongAsk(Str(about, "title"), Str(about, "artist"), Str(about, "album"), about?["seconds"]?.GetValue<double>() ?? 0);
        switch (cmd)
        {
            case "lyGet": await PushLyricsAsync(); break;
            case "lyShift": _lyrics.Shift(song, msg?["seconds"]?.GetValue<double>() ?? 0); break;
            case "lyForget": _lyrics.Forget(song); await PushLyricsAsync(); break;
            case "lyPick":
                if (!_lyricsFound.TryGetValue(msg?["id"]?.GetValue<long>() ?? 0, out var hit)) break;
                _lyrics.Choose(song, hit);
                await PushLyricsAsync();
                break;
            case "lySearch":
                _lyricsSearch?.Cancel();
                var search = _lyricsSearch = new CancellationTokenSource();
                var text = Str(msg, "text");
                List<LyricsHit>? rows = null;
                try { rows = await _lyrics.SearchAsync(text, search.Token); }
                catch (Exception ex) { if (search.IsCancellationRequested) break; Log.Quiet(ex); }
                if (search.IsCancellationRequested) break;
                _lyricsFound.Clear();
                foreach (var row in rows ?? []) _lyricsFound[row.Id] = row;
                Post(new { type = "lyricsFound", key, text, failed = rows is null, rows = rows?.Select(r => new { id = r.Id, title = r.Title, artist = r.Artist, album = r.Album, seconds = r.Seconds, timed = r.Timed is not null }) });
                break;
        }

        async Task PushLyricsAsync()
        {
            _lyricsAsk?.Cancel();                                             // the song before isn't playing any more
            var ask = _lyricsAsk = new CancellationTokenSource();
            var id = about?["id"];
            bool online = Yes(msg, "online"), timedOnline = Yes(msg, "timed");
            SongWords? words = null;
            var from = "none";
            LyricsHit? hit = null;
            var note = await Task.Run(() => _lyrics.Note(song));
            if (note is { Chosen: true, Hit: { } chosen }) hit = chosen;      // you chose these yourself
            else
            {
                try { words = await Task.Run(() => SongPath(id) is { } path ? Lyrics.Embedded(path) : null); }
                catch (Exception ex) { Log.Quiet(ex); }
                if (words is not null) from = "file";
                if (online && (words is null || timedOnline && !words.Timed))
                    try { hit = await _lyrics.FindAsync(song, ask.Token); }
                    catch (Exception ex)
                    {
                        if (ask.IsCancellationRequested) return;
                        Log.Info("lyrics", $"LRCLIB: {ex.Message}");
                        if (words is null) from = "failed";
                    }
            }
            if (ask.IsCancellationRequested) return;
            if (hit is { Instrumental: true, Timed: null, Plain: null }) { if (words is null) from = "instrumental"; }
            else if (hit is not null && (Lyrics.Parse(hit.Timed) ?? Lyrics.Parse(hit.Plain)) is { } theirs && (words is null || theirs.Timed)) (words, from) = (theirs, "online");
            Post(new
            {
                type = "lyrics", key, from, chosen = note.Chosen, shift = (await Task.Run(() => _lyrics.Note(song))).Shift, timed = words?.Timed ?? false,
                title = from == "online" ? hit?.Title : null, artist = from == "online" ? hit?.Artist : null,
                lines = words?.Lines.Select(l => new { at = l.At, text = l.Text }),
            });
        }
    }
}
