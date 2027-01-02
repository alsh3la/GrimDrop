using System.Text.Json;
using System.Text.Json.Nodes;
using GrimPlugins;

namespace Drop;

/// The Transcript add-on: the words of a YouTube video (YouTube.cs) or of a subtitle file (CaptionFile.cs), to read, search, copy and save.
///   to the page (web/page.js): {type:"all"} everything but the words, {type:"lines"} the words, when the page asks for them, {type:"done"} something for a short message
/// Of what was read only the names are kept, in keep/transcript.json. The words are read again.
public sealed class Transcript : GrimPlugin
{
    private const int MostRecent = 12;

    /// One that was read before. Id: the video's id, or where the file is.
    public sealed record Recent(string Kind, string Id, string Title, string About);
    public sealed class Kept
    {
        public bool Times { get; set; } = true;
        public string Type { get; set; } = "srt";
        /// The language that was chosen the last time.
        public string? Language { get; set; }
        public List<Recent> Recent { get; set; } = [];
    }

    private sealed record Doc(int Key, string Kind, string Id, string Title, string About, double Length, bool Timed, List<Line> Lines, List<YouTube.Track> Tracks, string? Track);

    /// For tests: another YouTube.
    public Func<YouTube> Tube { get; init; } = () => new();

    private IGrim _grim = null!;
    private YouTube _tube = null!;
    private Kept _kept = new();
    private Doc? _doc;
    private CancellationTokenSource? _reading;
    private string _problem = "";
    private int _made;
    private bool _ended;

    // Reading takes seconds and can be done again, so Grim may restart meanwhile.
    public override void Start(IGrim grim)
    {
        (_grim, _tube) = (grim, Tube());
        Log.To = grim.Log;
        try { if (File.Exists(KeptFile)) _kept = JsonSerializer.Deserialize<Kept>(File.ReadAllText(KeptFile)) ?? new(); } catch (Exception ex) { Log.Quiet(ex); }
        _kept.Recent = [.. (_kept.Recent ?? []).Where(r => r is { Id: not null, Title: not null, About: not null, Kind: "video" or "file" }).Take(MostRecent)];
        if (!Types.Contains(_kept.Type)) _kept.Type = "srt";
    }

    private static readonly string[] Types = ["srt", "vtt", "txt"];
    private string KeptFile => Path.Combine(_grim.Folder, "keep", "transcript.json");

    private void Keep()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(KeptFile)!);
            File.WriteAllText(KeptFile + ".tmp", JsonSerializer.Serialize(_kept));
            File.Move(KeptFile + ".tmp", KeptFile, overwrite: true);
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    private void Push() => _grim.Show(new
    {
        type = "all", busy = _reading is not null, problem = _problem, _kept.Times, saveAs = _kept.Type, recent = _kept.Recent,
        doc = _doc is not { } d ? null : new
        {
            d.Key, d.Kind, d.Title, d.About, d.Timed, length = d.Length > 0 ? CaptionFile.Clock(d.Length) : "", lines = d.Lines.Count, words = d.Lines.Sum(l => l.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length),
            d.Track, tracks = d.Tracks.Select(t => new { t.Id, t.Name, t.Auto }),
        },
    });

    public override void OnShortcut() => _grim.TogglePanel();

    public override async Task OnMessageAsync(string what, JsonObject data)
    {
        string T(string key) => data[key]?.ToString() ?? "";
        switch (what)
        {
            case "show": Push(); break;
            case "lines": if (_doc is { } d) _grim.Show(new { type = "lines", d.Key, lines = d.Lines.Select(l => new { at = CaptionFile.Clock(l.Start), l.Text }) }); break;
            case "read": await VideoAsync(T("url"), null); break;
            case "track": if (_doc is { Kind: "video" } v) await VideoAsync(v.Id, T("id")); break;
            case "pick": if (await _grim.PickFileAsync(CaptionFile.Types) is { } path) await FileAsync(path); break;
            case "again":
                if (_kept.Recent.Find(r => r.Kind == T("kind") && r.Id == T("id")) is { } recent) await (recent.Kind == "video" ? VideoAsync(recent.Id, null) : FileAsync(recent.Id));
                break;
            case "forget": _kept.Recent.Clear(); Keep(); Push(); break;
            case "stop": _reading?.Cancel(); break;
            case "close": _doc = null; _problem = ""; Push(); break;
            case "times": _kept.Times = T("on") == "true"; Keep(); Push(); break;
            case "saveAs": if (Types.Contains(T("type"))) { _kept.Type = T("type"); Keep(); } break;
            case "copy": if (_doc is { } c) { _grim.Copy(CaptionFile.Write("txt", c.Lines, _kept.Times && c.Timed)); _grim.Show(new { type = "done", text = "Copied" }); } break;
            case "save": await SaveAsync(); break;
            case "open":
                if (_doc is { Kind: "video" } o && int.TryParse(T("line"), out var n) && n >= 0 && n < o.Lines.Count) _grim.OpenLink($"https://www.youtube.com/watch?v={o.Id}&t={(int)o.Lines[n].Start}s");
                break;
        }
    }

    // MARK: Reading

    private Task VideoAsync(string typed, string? track)
    {
        if (YouTube.VideoId(typed) is not { } id) { _problem = "That isn't the address of a YouTube video."; Push(); return Task.CompletedTask; }
        var language = _kept.Language;
        return ReadAsync(async ct =>
        {
            var (video, chosen, lines) = await _tube.ReadAsync(id, track, language, ct);
            return new Doc(0, "video", id, video.Title, video.Author, video.Length > 0 ? video.Length : lines[^1].End, true, lines, video.Tracks, chosen.Id);
        }, d => { if (track is not null && d.Tracks.Find(t => t.Id == track) is { } t) _kept.Language = t.Language; });
    }

    private Task FileAsync(string path) => ReadAsync(async ct =>
    {
        if (!CaptionFile.Types.Contains(Path.GetExtension(path).ToLowerInvariant())) throw new TranscriptProblem("Transcript reads SRT, VTT, SBV and TXT files. It doesn't listen to videos or music.");
        if (!File.Exists(path)) throw new TranscriptProblem("That file isn't there any more.");
        if (new FileInfo(path).Length > CaptionFile.MostBytes) throw new TranscriptProblem("That file is too big for a transcript.");
        var (lines, timed) = CaptionFile.Read(CaptionFile.Decode(await File.ReadAllBytesAsync(path, ct)));
        if (lines.Count == 0) throw new TranscriptProblem("There are no words in that file.");
        return new Doc(0, "file", path, Path.GetFileName(path), "File", timed ? lines[^1].End : 0, timed, lines, [], null);
    }, _ => { });

    /// One at a time: a new one takes the place of the one that's being read. What is open stays until the new one is here.
    private async Task ReadAsync(Func<CancellationToken, Task<Doc>> read, Action<Doc> then)
    {
        _reading?.Cancel();
        var mine = _reading = new();
        _problem = "";
        Push();
        Doc? doc = null;
        var problem = "";
        try { doc = await Task.Run(() => read(mine.Token)); }
        catch (TranscriptProblem ex) { problem = ex.Message; }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("transcript", "It couldn't be read", ex); problem = ex is IOException or UnauthorizedAccessException ? $"The file couldn't be read: {ex.Message}" : "The words couldn't be read."; }
        _grim.Run(() =>
        {
            if (_ended || _reading != mine) return;
            _reading = null;
            _problem = problem;
            if (doc is not null && !mine.IsCancellationRequested)
            {
                _doc = doc with { Key = ++_made };
                then(_doc);
                _kept.Recent = [new(doc.Kind, doc.Id, doc.Title, doc.About), .. _kept.Recent.Where(r => r.Id != doc.Id).Take(MostRecent - 1)];
                Keep();
            }
            Push();
        });
    }

    private async Task SaveAsync()
    {
        if (_doc is not { } d) return;
        // Subtitles need times.
        var type = d.Timed ? _kept.Type : "txt";
        var name = string.Join(' ', (d.Kind == "file" ? Path.GetFileNameWithoutExtension(d.Title) : d.Title).Split([.. "\\/:*?\"<>|.", .. Enumerable.Range(0, 32).Select(c => (char)c)], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (name.Length > 80) name = name[..80].TrimEnd();
        if (await _grim.SaveFileAsync($"{(name == "" ? "Transcript" : name)}.{type}") is not { } path) return;
        try
        {
            await File.WriteAllTextAsync(path, CaptionFile.Write(type, d.Lines, _kept.Times && d.Timed));
            _grim.Show(new { type = "done", text = $"{Path.GetFileName(path)} is saved" });
            _grim.ShowInFolder(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _grim.Run(() => { _problem = $"It couldn't be saved: {ex.Message}"; Push(); }); }
    }

    public override void Dispose()
    {
        _ended = true;
        _reading?.Cancel();
        _tube.Dispose();
    }
}
