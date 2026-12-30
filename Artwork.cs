using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Drop;

/// The pictures of the games in the library: finds them, keeps them in %LOCALAPPDATA%\Grim\Artwork, and remembers what was picked by hand.
/// For each kind: your own pick, then what Steam saved on the PC, Steam's store, and SteamGridDB with your key.
/// Used from one thread at a time (the window's). No Windows code: tests/games runs it.
public sealed class Artwork
{
    /// File is inside the Artwork folder, with "/". Url is where it came from, so a restored setup can fetch it again.
    public sealed class Art
    {
        public string File { get; set; } = "";
        public string Source { get; set; } = "";
        public string? Url { get; set; }
        public string? Author { get; set; }
    }

    private sealed class Saved
    {
        public bool Online { get; set; } = true;
        /// Chosen by hand: game key → kind. Never replaced by what Grim finds.
        public Dictionary<string, Dictionary<string, Art>> Picks { get; set; } = [];
        public Dictionary<string, Dictionary<string, Art>> Found { get; set; } = [];
        /// Games with something missing, and when that was last looked for.
        public Dictionary<string, DateTimeOffset> Looked { get; set; } = [];
        /// Steam app ids that are programs, not games.
        public HashSet<string> Software { get; set; } = [];
        /// Which game the found pictures are of, when someone said that Grim had the wrong one (LibraryGame.Fix).
        public Dictionary<string, string> Fixed { get; set; } = [];
    }

    /// One picture to choose from in the picker.
    public sealed record Candidate(int Id, ArtImage Image, string File);

    private static readonly TimeSpan LookAgain = TimeSpan.FromDays(7);
    private const int MaxOwn = 25 * 1024 * 1024, MaxCandidates = 48;

    private readonly string _folder, _file;
    private readonly ArtworkSources _sources;
    private readonly Func<string?> _steam;
    private readonly Func<bool> _mayRun;
    private readonly Saved _saved;
    private bool _again, _force;
    private IReadOnlyList<LibraryGame> _games = [];
    private CancellationTokenSource? _finding;
    private int _nextId;

    public Artwork(string data, ArtworkSources sources, Func<string?> steamFolder, Func<bool> mayRun)
    {
        _folder = Path.Combine(data, "Artwork");
        _file = Path.Combine(data, "artwork.json");
        _sources = sources;
        _steam = steamFolder;
        _mayRun = mayRun;
        try { _saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_file)) ?? new(); }
        catch { _saved = new(); }
        _saved.Picks ??= []; _saved.Found ??= []; _saved.Looked ??= []; _saved.Software ??= []; _saved.Fixed ??= [];
        foreach (var kinds in new[] { _saved.Picks, _saved.Found })          // the file can come from a backup
            foreach (var (key, arts) in kinds.ToList())
                if (arts is null || arts.Values.Any(a => a?.File is null)) kinds.Remove(key);
        Directory.CreateDirectory(_folder);
        ClearPreviews();
    }

    /// Something to show changed.
    public event Action? Changed;

    public string Folder => _folder;
    public bool Busy { get; private set; }
    /// Why nothing more is being found, for the page.
    public string? Problem { get; private set; }
    public bool Online => _saved.Online;

    public void SetOnline(bool on)
    {
        _saved.Online = on;
        Problem = null;
        Save();
        Changed?.Invoke();
    }

    public bool IsSoftware(LibraryGame game) => game.Source == InstalledGames.Steam && _saved.Software.Contains(game.Id);
    public bool IsPicked(string key, string kind) => Of(_saved.Picks, key, kind) is not null;
    public Art? Get(string key, string kind) => Of(_saved.Picks, key, kind) ?? Of(_saved.Found, key, kind);

    /// A picture on the PC, or null. The file may have been deleted by hand, so it's checked.
    private Art? Of(Dictionary<string, Dictionary<string, Art>> from, string key, string kind) =>
        from.TryGetValue(key, out var kinds) && kinds.TryGetValue(kind, out var art) && Inside(art.File) is { } path && File.Exists(path) ? art : null;

    /// Full path of a file in the Artwork folder; null for anything that points out of it.
    private string? Inside(string file)
    {
        if (file.Length == 0) return null;
        var path = Path.GetFullPath(Path.Combine(_folder, file.Replace('/', Path.DirectorySeparatorChar)));
        return path.StartsWith(_folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    // MARK: By itself

    /// Finds what's missing. `force` also asks again for games where nothing was found lately.
    public async Task UpdateAsync(IReadOnlyList<LibraryGame> games, bool force = false)
    {
        _games = games;
        ForgetWrong();
        _force |= force;
        if (Busy) { _again = true; return; }
        Busy = true;
        Problem = null;
        Changed?.Invoke();
        try
        {
            do
            {
                _again = false;
                var all = _force;
                _force = false;
                await RunAsync(_games.Where(g => !g.Hidden).ToList(), all);
            } while (_again);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            Log.Quiet(ex);
            Problem = "Couldn't reach the artwork services. Grim tries again next time.";
        }
        catch (Exception ex)
        {
            Log.Error("artwork", "Looking for artwork failed", ex);
            Problem = "Looking for artwork failed. The log has the details.";
        }
        finally { Busy = false; Save(); Changed?.Invoke(); }
    }

    /// The game is another one than before: its pictures go, except those chosen by hand.
    private void ForgetWrong()
    {
        foreach (var game in _games.Where(g => _saved.Fixed.GetValueOrDefault(g.Key) != g.Fix))
        {
            if (_saved.Found.Remove(game.Key, out var kinds)) foreach (var art in kinds.Values) Delete(art);
            _saved.Looked.Remove(game.Key);
            if (game.Fix is null) _saved.Fixed.Remove(game.Key);
            else _saved.Fixed[game.Key] = game.Fix;
        }
    }

    /// False once someone corrected the game while its pictures were on their way.
    private bool Current(LibraryGame game) => _games.All(g => g.Key != game.Key || g.Fix == game.Fix);

    private async Task RunAsync(List<LibraryGame> games, bool force)
    {
        // Without the internet: what Steam has on this PC.
        if (_steam() is { } steam)
            foreach (var game in games.Where(g => g.Source == InstalledGames.Steam))
            {
                if (!_mayRun()) return;
                var missing = Missing(game.Key);
                if (missing.Count == 0) continue;
                foreach (var image in (await Task.Run(() => ArtworkSources.Saved(steam, game.Id))).Where(i => missing.Contains(i.Kind)))
                    if (await ReadPictureAsync(image.Url) is { } p && Current(game)) Keep(_saved.Found, game.Key, image with { Url = "" }, p.Data, p.Type);
            }
        Changed?.Invoke();
        if (!Online) return;

        var now = DateTimeOffset.Now;
        // Restored picks come first: their files are fetched again.
        foreach (var (key, kinds) in _saved.Picks.ToList())
            foreach (var (kind, art) in kinds.ToList())
                if (art.Url is { Length: > 0 } url && Of(_saved.Picks, key, kind) is null && _mayRun()
                    && await _sources.DownloadAsync(url) is { } p)
                    Keep(_saved.Picks, key, new ArtImage(kind, art.Source, url, Author: art.Author), p.Data, p.Type);

        var open = games.Where(g => g.Fix != GameDetails.NoGame && !IsSoftware(g) && Missing(g.Key).Count > 0
                                    && (force || !_saved.Looked.TryGetValue(g.Key, out var last) || now - last > LookAgain || last > now)).ToList();
        if (open.Count == 0) return;
        var store = (await _sources.StoreAsync(open.Where(g => g.Source == InstalledGames.Steam).Select(g => g.Id))).ToDictionary(i => i.Id);
        foreach (var item in store.Values.Where(i => i.Software)) _saved.Software.Add(item.Id);

        var shown = DateTime.UtcNow;
        var gridWorks = _sources.HasKey;
        foreach (var game in open)
        {
            if (!_mayRun()) return;
            if (IsSoftware(game)) continue;
            var item = store.GetValueOrDefault(game.Id);
            if (game.Source != InstalledGames.Steam && ArtworkSources.Match(game.Name, await _sources.SearchStoreAsync(game.Name)) is { } id)
                item = (await _sources.StoreAsync([id])).FirstOrDefault();
            await FetchAsync(game, (item?.Images ?? []).GroupBy(i => i.Kind).ToDictionary(g => g.Key, g => g.ToList()));

            if (gridWorks && Missing(game.Key).Count > 0)
                try { await FromGridAsync(game); }
                catch (ArtKeyException ex) { gridWorks = false; Problem = ex.Message; }

            if (!Current(game)) continue;
            if (Missing(game.Key).Count == 0) _saved.Looked.Remove(game.Key);
            else _saved.Looked[game.Key] = now;
            Save();
            if (DateTime.UtcNow - shown < TimeSpan.FromMilliseconds(700)) continue;       // not a new page for every picture
            shown = DateTime.UtcNow;
            Changed?.Invoke();
        }
    }

    private async Task FromGridAsync(LibraryGame game)
    {
        var id = game.Source == InstalledGames.Steam ? "steam/" + game.Id
            : ArtworkSources.Match(game.Name, await _sources.SearchGridAsync(game.Name)) is { } match ? "game/" + match : null;
        if (id is null) return;
        var images = new Dictionary<string, List<ArtImage>>();
        foreach (var kind in Missing(game.Key)) images[kind] = await _sources.GridAsync(id, kind, game.Name);
        await FetchAsync(game, images);
    }

    /// The first picture of each missing kind that really is one, a few tries at most.
    private async Task FetchAsync(LibraryGame game, Dictionary<string, List<ArtImage>> images)
    {
        var got = await Task.WhenAll(Missing(game.Key).Where(images.ContainsKey).Select(async kind =>
        {
            foreach (var image in images[kind].Take(3))
                if (await _sources.DownloadAsync(image.Url) is { } p) return (Image: image, p.Data, p.Type);
            return default;
        }));
        foreach (var (image, data, type) in got)
            if (image is not null && data is not null && Current(game)) Keep(_saved.Found, game.Key, image, data, type!);
    }

    private List<string> Missing(string key) => ArtKind.All.Where(k => Get(key, k) is null).ToList();

    // MARK: By hand

    /// Pictures to choose from. `show` gets the list so far, a few at a time; a newer search ends an older one.
    public async Task FindAsync(LibraryGame game, string kind, string? text, Action<IReadOnlyList<Candidate>, bool, string?> show)
    {
        StopFinding();
        var finding = _finding = new CancellationTokenSource();
        var ct = finding.Token;
        var list = new List<Candidate>();
        string? note = null;
        var name = string.IsNullOrWhiteSpace(text) ? game.Name : text.Trim();
        var searched = !string.IsNullOrWhiteSpace(text) && text.Trim() != game.Name;

        async Task Add(IEnumerable<ArtImage> images)
        {
            foreach (var some in images.DistinctBy(i => i.Url).Where(i => list.All(c => c.Image.Url != i.Url)).Take(MaxCandidates - list.Count).Chunk(8))
            {
                var files = await Task.WhenAll(some.Select(i => PreviewAsync(i, ct)));
                ct.ThrowIfCancellationRequested();
                list.AddRange(some.Zip(files).Where(p => p.Second is not null).Select(p => new Candidate(_nextId++, p.First, p.Second!)));
                Candidates = list.ToList();
                show(Candidates, true, null);
            }
        }

        try
        {
            show([], true, null);
            if (!searched && game.Source == InstalledGames.Steam && _steam() is { } steam)
                await Add(ArtworkSources.Saved(steam, game.Id).Where(i => i.Kind == kind).Select(i => i with { Title = game.Name }));
            if (!Online) note = "Online artwork is off, so only pictures on this PC are shown.";
            else
            {
                var ids = (await _sources.SearchStoreAsync(name, ct)).Take(10).Select(r => r.Id).ToList();
                if (!searched && game.Source == InstalledGames.Steam) ids.Insert(0, game.Id);
                var order = ids.Distinct().Select((id, i) => (id, i)).ToDictionary(p => p.id, p => p.i);
                await Add((await _sources.StoreAsync(ids, ct)).OrderBy(i => order.GetValueOrDefault(i.Id, 99)).SelectMany(i => i.Images).Where(i => i.Kind == kind));
                if (_sources.HasKey)
                {
                    if (!searched && game.Source == InstalledGames.Steam) await Add(await _sources.GridAsync("steam/" + game.Id, kind, game.Name, ct));
                    else
                    {
                        var results = await _sources.SearchGridAsync(name, ct);
                        var best = ArtworkSources.Match(name, results);
                        foreach (var (id, title) in results.OrderBy(r => r.Id == best ? 0 : 1).Take(best is null ? 3 : 1))
                            await Add(await _sources.GridAsync("game/" + id, kind, title, ct));
                    }
                }
            }
            if (list.Count == 0) note ??= "Nothing found. Try another name, or use a picture of your own.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (ArtKeyException ex) { note = ex.Message; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            Log.Quiet(ex);
            note = "Couldn't reach the artwork services. Check the connection and try again.";
        }
        if (!ct.IsCancellationRequested) show(Candidates = list.ToList(), false, note);
    }

    public IReadOnlyList<Candidate> Candidates { get; private set; } = [];

    /// Ends the search in the picker and forgets its small pictures.
    public void StopFinding()
    {
        _finding?.Cancel();
        _finding = null;
        Candidates = [];
        ClearPreviews();
    }

    /// Uses one of the Candidates. Returns what went wrong, or null.
    public async Task<string?> PickAsync(string key, int id)
    {
        if (Candidates.FirstOrDefault(c => c.Id == id)?.Image is not { } image) return "That picture isn't there any more. Search again.";
        try
        {
            var local = Path.IsPathRooted(image.Url) && !image.Url.StartsWith("https:");
            var picture = local ? await ReadPictureAsync(image.Url) : await _sources.DownloadAsync(image.Url);
            if (picture is not { } p) return "That picture couldn't be fetched. Pick another one.";
            // Steam's saved file has no address of its own, so it goes with a backup like a picture of your own.
            Keep(_saved.Picks, key, local ? image with { Url = "", Source = ArtworkSources.Own } : image, p.Data, p.Type);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            Log.Quiet(ex);
            return "That picture couldn't be fetched. Check the connection and try again.";
        }
        Save();
        Changed?.Invoke();
        return null;
    }

    /// Uses a picture from the PC. Returns what went wrong, or null.
    public async Task<string?> UseFileAsync(string key, string kind, string path)
    {
        if (!ArtKind.All.Contains(kind)) return null;
        if (await ReadPictureAsync(path) is not { } p) return "Use a PNG, JPG or WebP picture of at most 25 MB.";
        try { Keep(_saved.Picks, key, new ArtImage(kind, ArtworkSources.Own, ""), p.Data, p.Type); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
        Save();
        Changed?.Invoke();
        return null;
    }

    /// Back to what Grim finds.
    public void Unpick(string key, string kind)
    {
        if (!_saved.Picks.TryGetValue(key, out var kinds) || !kinds.Remove(kind, out var art)) return;
        if (kinds.Count == 0) _saved.Picks.Remove(key);
        Delete(art);
        _saved.Looked.Remove(key);
        Save();
        Changed?.Invoke();
    }

    // MARK: Files

    /// Stores the picture and points the game to it. The name has the content in it, so a changed picture is never shown from a cache.
    private void Keep(Dictionary<string, Dictionary<string, Art>> where, string key, ArtImage image, byte[] data, string type)
    {
        var place = where == _saved.Picks ? "p" : "f";
        var file = $"{Hash(Encoding.UTF8.GetBytes(key))}/{image.Kind}-{place}-{Hash(data)}{type}";
        var path = Inside(file)!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".tmp", data);
        File.Move(path + ".tmp", path, overwrite: true);
        if (!where.TryGetValue(key, out var kinds)) where[key] = kinds = [];
        if (kinds.TryGetValue(image.Kind, out var old) && old.File != file) Delete(old);
        kinds[image.Kind] = new Art { File = file, Source = image.Source, Url = image.Url is { Length: > 0 } url ? url : null, Author = image.Author };
    }

    private void Delete(Art art)
    {
        try { if (Inside(art.File) is { } path) File.Delete(path); }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    private async Task<string?> PreviewAsync(ArtImage image, CancellationToken ct)
    {
        try
        {
            var picture = image.Url.StartsWith("https:") ? await _sources.DownloadAsync(image.Thumb ?? image.Url, ct) : await ReadPictureAsync(image.Url);
            if (picture is not { } p) return null;
            ct.ThrowIfCancellationRequested();
            var file = $"preview/{Hash(p.Data)}{p.Type}";
            var path = Inside(file)!;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path)) await File.WriteAllBytesAsync(path, p.Data, ct);
            return file;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            Log.Quiet(ex);
            return null;                                       // one picture that fails doesn't end the search
        }
    }

    private void ClearPreviews()
    {
        try { if (Directory.Exists(Path.Combine(_folder, "preview"))) Directory.Delete(Path.Combine(_folder, "preview"), recursive: true); }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    private static async Task<(byte[] Data, string Type)?> ReadPictureAsync(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > MaxOwn) return null;
            var data = await File.ReadAllBytesAsync(path);
            return ArtworkSources.TypeOf(data) is { } type ? (data, type) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Quiet(ex); return null; }
    }

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data))[..16];

    private void Save()
    {
        try
        {
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_saved));
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }
}
