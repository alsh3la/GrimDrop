using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GrimPlugins;

namespace Drop;

/// The Bookmarks add-on: reads the file a browser exports, finds copies and dead links, sorts with the help of the AI on this PC, and writes a new file to import.
/// Reading and writing is in BookmarkFile.cs, what becomes of each link in Tidy.cs, asking the sites in LinkCheck.cs, what the AI is asked in Sorter.cs.
///   to the page (web/page.js): {type:"all"} everything but the links, {type:"rows"} some of the links, {type:"trees"} the folders before and after, {type:"saved"}
/// What was found and chosen is kept in work.json, so closing Grim in the middle loses nothing.
public sealed class Bookmarks : GrimPlugin
{
    private const int Page = 100, MostKept = 5;

    /// What is kept of one link, when there is something.
    public sealed record Kept(int Id, string? NewTitle, string? NewUrl, string? NewFolder, bool Gone, bool KeepCopy, string State, string? Why, string? Moved, string? Saved, bool Looked, List<Item.Found> Others);
    public sealed class Work
    {
        public string File { get; set; } = "";           // the copy in this add-on's folder
        public string Name { get; set; } = "";
        public bool NoCopies { get; set; } = true;
        public bool Titles { get; set; } = true;
        public bool BarToo { get; set; }
        public List<string> Folders { get; set; } = [];
        public DateTime? Checked { get; set; }
        public List<Kept> Links { get; set; } = [];
    }

    /// For tests: another internet.
    public Func<LinkCheck> Checker { get; init; } = () => new();

    private IGrim _grim = null!;
    private LocalAi _ai = null!;
    private LinkCheck _check = null!;
    private Internet _web = null!;
    private Timer _tell = null!, _save = null!;
    private Tidy? _tidy;
    private Work _work = new();
    private CancellationTokenSource? _stop;
    private string _busy = "", _problem = "", _sent = "";
    private int _done, _total;
    private bool _telling, _ended;
    private readonly HashSet<int> _finding = [];

    public override string? Busy => _busy != "" || _ai.Fetching is not null ? "your bookmarks are being tidied" : null;

    public override void Start(IGrim grim)
    {
        _grim = grim;
        Log.To = grim.Log;
        Directory.CreateDirectory(grim.Folder);
        _ai = new(grim);
        (_check, _web) = (Checker(), new());
        _tell = new(_ => grim.Run(() => { _telling = false; if (!_ended) Push(); }));
        _save = new(_ => grim.Run(Save));
        _ai.Changed += Tell;
        _ai.Freeing += () => { if (_busy is "folders" or "sort") _stop?.Cancel(); };
        Load();
    }

    private string WorkFile => Path.Combine(_grim.Folder, "work.json");

    private void Load()
    {
        try
        {
            if (!File.Exists(WorkFile) || JsonSerializer.Deserialize<Work>(File.ReadAllText(WorkFile)) is not { } work) return;
            var tidy = new Tidy(BookmarkFile.Read(File.ReadAllText(Path.Combine(_grim.Folder, Path.GetFileName(work.File))))) { NoCopies = work.NoCopies };
            foreach (var k in work.Links)
                if (tidy.ById.GetValueOrDefault(k.Id) is { } i)
                    (i.NewTitle, i.NewUrl, i.NewFolder, i.Gone, i.KeepCopy, i.State, i.Why, i.Moved, i.Saved, i.Looked, i.Others) = (k.NewTitle, k.NewUrl, k.NewFolder, k.Gone, k.KeepCopy, k.State, k.Why, k.Moved, k.Saved, k.Looked, k.Others);
            (_tidy, _work) = (tidy, work);
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    private void Save()
    {
        if (_tidy is null) return;
        _work.NoCopies = _tidy.NoCopies;
        _work.Links = [.. _tidy.Items.Where(i => i.Changed || i.Gone || i.KeepCopy || i.State != "").Select(i => new Kept(i.Id, i.NewTitle, i.NewUrl, i.NewFolder, i.Gone, i.KeepCopy, i.State, i.Why, i.Moved, i.Saved, i.Looked, i.Others))];
        try
        {
            File.WriteAllText(WorkFile + ".tmp", JsonSerializer.Serialize(_work));
            File.Move(WorkFile + ".tmp", WorkFile, overwrite: true);
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    private void Tell() { if (_telling || _ended) return; _telling = true; _tell.Change(150, Timeout.Infinite); }
    /// Something about the links changed.
    private void Changed() { _save.Change(1500, Timeout.Infinite); Tell(); }

    // MARK: The page

    private void Push()
    {
        var t = _tidy;
        object? file = t is null ? null : new
        {
            name = _work.Name, links = t.Items.Count, folders = t.Folders, left = t.Items.Count - t.Left, t.Copies, t.NoCopies, checkedAt = _work.Checked?.ToString("d MMM, HH:mm", CultureInfo.InvariantCulture),
            states = t.Items.GroupBy(i => i.State).ToDictionary(g => g.Key == "" ? "none" : g.Key, g => g.Count()),
            dead = t.Items.Count(i => i.State == "dead" && !i.Gone && i.NewUrl is null), saved = t.Items.Count(i => i.State == "dead" && !i.Gone && i.NewUrl is null && i.Saved is not null),
            moved = t.Items.Count(i => i.Moved is not null && i.NewUrl is null && !t.LeftOut(i)),
            sorted = t.Items.Count(i => i.NewFolder is not null), unsorted = t.Items.Count(i => i.NewFolder == Tidy.Unsorted), titles = t.Items.Count(i => i.NewTitle is not null), gone = t.Items.Count(i => i.Gone),
            all = t.Paths.Keys.Take(500),
        };
        var all = new { type = "all", ai = _ai.View(), file, busy = _busy, done = _done, total = _total, problem = _problem, newFolders = _work.Folders, options = new { titles = _work.Titles, barToo = _work.BarToo } };
        var text = JsonSerializer.Serialize(all);
        if (text == _sent) return;
        _sent = text;
        _grim.Show(all);
    }

    private void Rows(string tab, string words, int from)
    {
        if (_tidy is not { } t) return;
        var some = t.Items.Where(i => tab switch
        {
            "dead" => i.State == "dead", "unsure" => i.State == "unsure", "moved" => i.Moved is not null, "copies" => i.CopyOf > 0, "changed" => i.Changed, "out" => t.LeftOut(i), _ => true,
        });
        if (words.Trim() is { Length: > 0 } w)
            some = some.Where(i => w.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(x => i.Title.Contains(x, StringComparison.CurrentCultureIgnoreCase) || i.Link.Title.Contains(x, StringComparison.CurrentCultureIgnoreCase) || i.Url.Contains(x, StringComparison.OrdinalIgnoreCase) || (i.NewFolder ?? i.Folder).Contains(x, StringComparison.CurrentCultureIgnoreCase)));
        var list = some.ToList();
        // Gone ones are shown, so they can be taken back.
        _grim.Show(new { type = "rows", tab, words, from, total = list.Count, rows = list.Skip(from).Take(Page).Select(i => Row(t, i)) });
    }

    private object Row(Tidy t, Item i) => new
    {
        i.Id, i.Title, was = i.NewTitle is null ? null : i.Link.Title, i.Url, wasUrl = i.NewUrl is null ? null : i.Link.Url, folder = i.NewFolder ?? i.Folder, wasFolder = i.NewFolder is null ? null : i.Folder,
        i.State, i.Why, moved = i.NewUrl is null ? i.Moved : null, i.Saved, i.Looked, others = i.Others, leftOut = t.LeftOut(i), i.Gone, copyOf = i.CopyOf > 0 ? t.ById[i.CopyOf].Folder : null, i.KeepCopy, finding = _finding.Contains(i.Id),
    };

    private void One(Item i) { if (_tidy is { } t) _grim.Show(new { type = "row", row = Row(t, i) }); Changed(); }

    private static List<object> Tree(MarkFolder root)
    {
        var all = new List<object>();
        void Add(MarkFolder f, int depth) { all.Add(new { name = f.Title, depth, links = f.Inside.Count(m => m is MarkLink) }); foreach (var x in f.Inside.OfType<MarkFolder>()) Add(x, depth + 1); }
        if (root.Inside.Any(m => m is MarkLink)) all.Add(new { name = "Not in a folder", depth = 0, links = root.Inside.Count(m => m is MarkLink) });
        foreach (var f in root.Inside.OfType<MarkFolder>()) Add(f, 0);
        return all;
    }

    public override async Task OnMessageAsync(string what, JsonObject data)
    {
        string T(string key) => data[key]?.ToString() ?? "";
        var on = T("on") == "true";
        var item = _tidy?.ById.GetValueOrDefault(int.TryParse(T("id"), out var id) ? id : 0);
        if (await _ai.OnMessageAsync(what, data)) return;
        _problem = "";
        switch (what)
        {
            case "show": _sent = ""; Push(); await _ai.LookAsync(); break;
            case "pick": if (_busy == "" && await _grim.PickFileAsync(".html", ".htm") is { } path) Open(path); break;
            case "close": if (_busy == "") { (_tidy, _work) = (null, new() { Titles = _work.Titles, BarToo = _work.BarToo }); Forget(WorkFile); Tell(); } break;
            case "rows": Rows(T("tab"), T("words"), int.TryParse(T("from"), out var from) ? Math.Max(0, from) : 0); break;
            case "trees": if (_tidy is { } t) _grim.Show(new { type = "trees", before = Tree(t.Root), after = Tree(t.Make()) }); break;
            case "copies": if (_tidy is not null) { _tidy.NoCopies = on; Changed(); } break;
            case "option": if (T("key") == "titles") _work.Titles = on; else if (T("key") == "barToo") _work.BarToo = on; Changed(); break;
            case "stop": _stop?.Cancel(); break;
            case "check": await RunAsync("check", CheckAsync); break;
            case "folders": await RunAsync("folders", FoldersAsync); break;
            case "sort":
                _work.Folders = Names(T("folders"));
                if (_work.Folders.Count == 0) { _problem = "Write at least one folder."; Tell(); break; }
                await RunAsync("sort", SortAsync);
                break;
            case "tidyTitles": foreach (var i in _tidy?.Items ?? []) if (i.NewTitle is null && Tidy.Clean(i.Link.Title, i.Link.Url) is var c && c != i.Link.Title) i.NewTitle = c; Changed(); break;
            case "undoSort": foreach (var i in _tidy?.Items ?? []) (i.NewFolder, i.NewTitle) = (null, null); Changed(); break;
            case "deadOut": foreach (var i in _tidy?.Items ?? []) if (i.State == "dead" && i.NewUrl is null) i.Gone = true; Changed(); break;
            case "deadSaved": foreach (var i in _tidy?.Items ?? []) if (i is { State: "dead", Gone: false, NewUrl: null, Saved: not null }) i.NewUrl = i.Saved; Changed(); break;
            case "useMoved": foreach (var i in _tidy?.Items ?? []) if (i.Moved is not null && i.NewUrl is null) i.NewUrl = i.Moved; Changed(); break;
            case "out" when item is not null: if (on) (item.Gone, item.KeepCopy) = (true, false); else (item.Gone, item.KeepCopy) = (false, true); One(item); break;
            case "edit" when item is not null:
                var (title, url, folder) = (T("title").Trim(), T("url").Trim(), T("folder").Trim());
                item.NewTitle = title == "" || title == item.Link.Title ? null : title;
                if (url == item.Link.Url || url == "") item.NewUrl = null; else if (Uri.TryCreate(url, UriKind.Absolute, out _)) item.NewUrl = url;
                item.NewFolder = folder == item.Folder || folder == "" ? null : _tidy!.Paths.ContainsKey(folder) ? folder : folder.Replace('/', '-');
                One(item);
                break;
            case "undo" when item is not null: (item.NewTitle, item.NewUrl, item.NewFolder, item.Gone, item.KeepCopy) = (null, null, null, false, false); One(item); break;
            case "use" when item is not null && Uri.TryCreate(T("url"), UriKind.Absolute, out _): item.NewUrl = T("url"); if (T("title") is { Length: > 0 } called) item.NewTitle = called; item.Gone = false; One(item); break;
            case "alike" when item is not null: await AlikeAsync(item); break;
            case "open" when Uri.TryCreate(T("url"), UriKind.Absolute, out _): _grim.OpenLink(T("url")); break;
            case "save": await SaveAsync(T("as") == "page"); break;
        }
    }

    private static List<string> Names(string text) => [.. text.Split('\n').Select(l => l.Trim().Replace('/', '-')).Where(l => l.Length is > 0 and <= 60).Distinct(StringComparer.CurrentCultureIgnoreCase).Take(60)];

    private void Open(string path)
    {
        try
        {
            if (new FileInfo(path).Length > 200_000_000) throw new InvalidDataException("This file is too big to be a bookmarks file.");
            var text = File.ReadAllText(path);
            var tidy = new Tidy(BookmarkFile.Read(text));
            // A copy of what came in, whatever happens to the file afterwards.
            var copy = $"original {DateTime.Now:yyyy-MM-dd HHmmss}.html";
            File.WriteAllText(Path.Combine(_grim.Folder, copy), text);
            foreach (var old in Directory.EnumerateFiles(_grim.Folder, "original *.html").OrderDescending().Skip(MostKept)) Forget(old);
            (_tidy, _work) = (tidy, new() { File = copy, Name = Path.GetFileName(path), Titles = _work.Titles, BarToo = _work.BarToo });
            Changed();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { _problem = ex.Message; Tell(); }
    }

    private static void Forget(string path) { try { File.Delete(path); } catch (Exception ex) { Log.Quiet(ex); } }

    private async Task SaveAsync(bool page)
    {
        if (_tidy is not { } t || await _grim.SaveFileAsync(page ? "My bookmarks.html" : $"bookmarks tidy {DateTime.Now:yyyy-MM-dd}.html") is not { } path) return;
        try
        {
            var made = t.Make();
            await File.WriteAllTextAsync(path, page ? BookmarkPage.Write(made) : BookmarkFile.Write(made));
            _grim.Show(new { type = "saved", name = Path.GetFileName(path), links = made.Links.Count(), page });
            _grim.ShowInFolder(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _problem = $"It couldn't be saved: {ex.Message}"; Tell(); }
    }

    // MARK: The work

    private async Task RunAsync(string what, Func<Tidy, CancellationToken, Task> work)
    {
        if (_busy != "" || _tidy is not { } t) return;
        (_busy, _done, _total) = (what, 0, 0);
        using var stop = _stop = new();
        Tell();
        try { await Task.Run(() => work(t, stop.Token)); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("bookmarks", $"“{what}” failed", ex); _problem = ex is InvalidOperationException ? ex.Message : "That didn't work. Try again."; }
        _grim.Run(() =>
        {
            (_busy, _stop) = ("", null);
            if (!_grim.Watched && what is "check" or "sort") _grim.Notice("Bookmarks", what == "check" ? $"The links are checked: {t.Items.Count(i => i.State == "dead")} don't work any more." : "Your bookmarks are sorted. Look at them before you save.");
            _grim.Show(new { type = "stale" });
            Changed();
        });
    }

    /// Sites first, then what the Internet Archive has of the dead ones. Goes on where it was stopped.
    private async Task CheckAsync(Tidy t, CancellationToken ct)
    {
        if (!await _check.OnlineAsync(ct)) throw new InvalidOperationException("There is no internet now, so the links can't be checked.");
        var again = t.Items.All(i => i.State != "");
        var todo = t.Items.Where(i => again || i.State == "").ToList();
        _total = todo.Count;
        // Shuffled, so that the links of one site don't wait for each other.
        var order = todo.OrderBy(_ => Random.Shared.Next()).ToList();
        await Parallel.ForEachAsync(order, new ParallelOptions { MaxDegreeOfParallelism = 24, CancellationToken = ct }, async (i, stop) =>
        {
            var r = await _check.LookAsync(i.Link.Url, stop);
            _grim.Run(() => { (i.State, i.Why, i.Moved) = (r.State, r.Why, r.Moved); _done++; Changed(); });
        });
        // Many at once that don't answer: then it's the internet here, not the sites.
        if (todo.Count >= 10 && todo.Count(i => i.State is "dead" or "unsure") > todo.Count * .8 && !await _check.OnlineAsync(ct))
        {
            _grim.Run(() => { foreach (var i in todo) (i.State, i.Why, i.Moved) = ("", null, null); Changed(); });
            throw new InvalidOperationException("The internet went away while the links were checked. Check them again later.");
        }
        await Parallel.ForEachAsync(t.Items.Where(i => i.State == "dead" && !i.Looked).ToList(), new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (i, stop) =>
        {
            var saved = await _check.SavedAsync(i.Link.Url, stop);
            _grim.Run(() => { (i.Saved, i.Looked) = (saved, true); Changed(); });
        });
        _grim.Run(() => _work.Checked = DateTime.Now);
    }

    /// Those that the AI sorts: not what is left out, and not what is loose on the bar unless that was wanted.
    private List<Item> ToSort(Tidy t) => [.. t.Items.Where(i => !t.LeftOut(i) && (_work.BarToo || !i.Loose))];

    private async Task FoldersAsync(Tidy t, CancellationToken ct)
    {
        var (system, user) = Sorter.AskFolders(ToSort(t), t.Paths.Where(p => !p.Value.IsBar && p.Value.Links.Any()).Select(p => p.Value.Title).Distinct());
        var names = Sorter.ReadFolders(await _ai.SayAsync(system, user, 400, ct));
        if (names.Count < 2) throw new InvalidOperationException("The AI had no good idea for folders. Try again, or write them yourself.");
        _grim.Run(() => _work.Folders = names);
    }

    private async Task SortAsync(Tidy t, CancellationToken ct)
    {
        var (folders, titles) = (_work.Folders.ToList(), _work.Titles);
        var items = ToSort(t);
        _total = items.Count;
        foreach (var some in items.Chunk(Sorter.Batch))
        {
            var left = some.ToList();
            for (var round = 0; round < 2 && left.Count > 0; round++)        // what it left out is asked once more
            {
                var (system, user) = Sorter.AskSort(left, folders, titles);
                var got = Sorter.ReadSort(await _ai.SayAsync(system, user, 60 + left.Count * (titles ? 45 : 12), ct), left, folders, titles);
                var asked = left;
                _grim.Run(() =>
                {
                    foreach (var (n, (folder, title)) in got)
                    {
                        asked[n].NewFolder = folder ?? Tidy.Unsorted;
                        asked[n].NewTitle = title ?? (titles && Tidy.Clean(asked[n].Link.Title, asked[n].Link.Url) is var c && c != asked[n].Link.Title ? c : asked[n].NewTitle);
                    }
                    _done += got.Count;
                    Changed();
                });
                left = [.. left.Where((_, n) => !got.ContainsKey(n))];
            }
            _grim.Run(() => { foreach (var i in left) i.NewFolder = Tidy.Unsorted; _done += left.Count; Changed(); });
        }
    }

    /// Sites that could take the place of a dead one: only real ones from a search, each opened first. The AI, when there is one, writes the search words and puts the best first.
    private async Task AlikeAsync(Item i)
    {
        if (!_finding.Add(i.Id)) return;
        One(i);
        using var end = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = end.Token;
        var found = new List<Item.Found>();
        try
        {
            await Task.Run(async () =>
            {
                var words = $"{Tidy.Clean(i.Link.Title, i.Link.Url)} alternative";
                var ai = _ai.Ready && !_grim.GameRunning;
                if (ai) try { var (s, u) = Sorter.AskAlike(i); if ((await _ai.SayAsync(s, u, 60, ct)).Trim().Trim('"').Split('\n')[0] is { Length: > 3 and < 120 } better) words = better; } catch (InvalidOperationException ex) { Log.Quiet(ex); ai = false; }
                var gone = Tidy.Site(i.Link.Url);
                var hits = (await _web.SearchAsync(words, ct)).Where(h => Tidy.Site(h.Url) != gone).DistinctBy(h => Tidy.Site(h.Url)).ToList();
                var live = await Task.WhenAll(hits.Select(async h => (Hit: h, (await _check.LookAsync(h.Url, ct)).State)));
                found = [.. live.Where(x => x.State is "ok" or "moved").Select(x => new Item.Found(x.Hit.Title, x.Hit.Url, x.Hit.About))];
                if (ai && found.Count > 1)
                {
                    var (s, u) = Sorter.AskBest(i, found);
                    if (Sorter.ReadBest(await _ai.SayAsync(s, u, 30, ct), found.Count) is { Count: > 0 } best) found = [.. best.Select(n => found[n - 1])];
                }
                if (found.Count > 3) found = found[..3];
            }, ct);
        }
        catch (Exception ex) { Log.Quiet(ex); }
        _finding.Remove(i.Id);
        i.Others = found;
        if (found.Count == 0) _problem = $"Nothing like “{Sorter.Short(i.Title, 60)}” was found.";
        One(i);
    }

    public override void Dispose()
    {
        _ended = true;
        _stop?.Cancel();
        _tell.Dispose();
        _save.Dispose();
        Save();
        _ai.Dispose();
        _check.Dispose();
        _web.Dispose();
    }
}
