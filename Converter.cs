using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;

namespace Drop;

/// The Converter page: a list of files, what each kind becomes, and one file after another turned into it.
/// The original is never changed, and nothing is overwritten. Everything happens on this PC.
/// Pictures and PDFs: ConvertPictures.cs. Video and sound: FFmpeg (ConvertFfmpeg.cs). Office files: ConvertOffice.cs.
public sealed class Converter : IDisposable
{
    public sealed class Item
    {
        public required int Id { get; init; }
        public required string Path { get; init; }
        public required ConvertKind Kind { get; init; }
        public long Size { get; init; }
        /// "new", "working", "done" or "failed".
        public string State { get; set; } = "new";
        public double Progress { get; set; }
        /// What went wrong, or what it's doing.
        public string? Note { get; set; }
        /// What came out: a file, or the folder with a PDF's pages.
        public string? Result { get; set; }
        public long ResultSize { get; set; }
    }

    private sealed class Saved
    {
        public string? Folder { get; set; }
        public Dictionary<string, ConvertChoice> Choices { get; set; } = [];
    }

    private readonly string _file;
    private readonly Action<Action> _ui;
    private readonly Saved _saved;
    private readonly List<Item> _items = [];
    private CancellationTokenSource? _stop;
    private int _lastId;
    private long _told;

    /// `ui` runs an action on the window's thread, the only one that changes the list.
    public Converter(string file, string tools, Action<Action> ui)
    {
        (_file, _ui) = (file, ui);
        Ffmpeg = new(tools);
        try { _saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) ?? new(); }
        catch { _saved = new(); }
        _saved.Choices ??= [];
    }

    public event Action? Changed;
    public event Action<string, string>? Notice;
    public ConvertFfmpeg Ffmpeg { get; }
    public IReadOnlyList<Item> Items => _items;
    public bool Busy => _stop is not null;
    /// Where converted files go; null = beside the original.
    public string? Folder => _saved.Folder;
    /// How much of FFmpeg is here while it's being fetched, otherwise null.
    public double? Fetching { get; private set; }

    public ConvertChoice Choice(ConvertKind kind) => ConvertRules.Clean(kind, _saved.Choices.GetValueOrDefault(kind.ToString()));

    public void Choose(ConvertKind kind, ConvertChoice choice)
    {
        _saved.Choices[kind.ToString()] = ConvertRules.Clean(kind, choice);
        Save();
    }

    public void SetFolder(string? folder) { _saved.Folder = folder; Save(); }

    private void Save()
    {
        try { File.WriteAllText(_file, JsonSerializer.Serialize(_saved)); }
        catch (Exception ex) { Log.Quiet(ex); }
        Changed?.Invoke();
    }

    // MARK: The list

    /// Adds files, and the files inside folders. Returns what the page should say about those left out, or null.
    public async Task<string?> AddAsync(IReadOnlyCollection<string> paths)
    {
        var have = _items.Where(i => i.State != "done").Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (found, other, more) = await Task.Run(() =>
        {
            List<(string Path, ConvertKind Kind, long Size)> found = [];
            int other = 0, more = 0;
            var inside = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
            foreach (var path in paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", inside).Order(StringComparer.CurrentCultureIgnoreCase) : (IEnumerable<string>)[p]))
            {
                if (ConvertRules.KindOf(path) is not { } kind || !File.Exists(path)) { other++; continue; }
                if (!have.Add(path)) continue;
                if (have.Count > ConvertRules.MostFiles) { more++; continue; }
                found.Add((path, kind, new FileInfo(path).Length));
            }
            return (found, other, more);
        });
        _items.AddRange(found.Select(f => new Item { Id = ++_lastId, Path = f.Path, Kind = f.Kind, Size = f.Size }));
        Changed?.Invoke();
        if (more > 0) return $"The converter takes {ConvertRules.MostFiles} files at a time, so {more} were left out.";
        return other == 0 ? null : found.Count == 0 && other == 1 ? "Grim can't convert this kind of file." : $"{other} {(other == 1 ? "file was" : "files were")} left out: Grim can't convert that kind.";
    }

    public void Remove(int id) { _items.RemoveAll(i => i.Id == id && i.State != "working"); Changed?.Invoke(); }
    public void Clear(bool done) { _items.RemoveAll(i => i.State != "working" && i.State == "done" == done); Changed?.Invoke(); }
    /// Back to the list, to become something else.
    public void Again(int id)
    {
        if (_items.Find(i => i.Id == id && i.State == "done") is not { } item || _items.Any(i => i.State != "done" && i.Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase))) return;
        (item.State, item.Progress, item.Note, item.Result, item.ResultSize) = ("new", 0, null, null, 0);
        Changed?.Invoke();
    }

    // MARK: Converting

    public void Stop() => _stop?.Cancel();

    /// Converts everything that is waiting, files added meanwhile too.
    public async Task RunAsync()
    {
        if (_stop is not null) return;
        using var stop = _stop = new CancellationTokenSource();
        var ct = stop.Token;
        foreach (var i in _items.Where(i => i.State == "failed")) (i.State, i.Note) = ("new", null);
        Changed?.Invoke();
        int done = 0, failed = 0;
        try
        {
            while (!ct.IsCancellationRequested && _items.Find(i => i.State == "new") is { } next)
            {
                var choice = Choice(next.Kind);
                // One PDF for all pictures: they are done together.
                List<Item> together = next.Kind == ConvertKind.Picture && choice is { Format: "pdf", OneFile: true } ? [.. _items.Where(i => i.State == "new" && i.Kind == ConvertKind.Picture)] : [next];
                foreach (var i in together) (i.State, i.Progress, i.Note) = ("working", 0, null);
                Changed?.Invoke();
                try
                {
                    var result = await Task.Run(() => ConvertAsync(together, choice, ct), CancellationToken.None);
                    foreach (var i in together.Where(i => i.State == "working")) (i.State, i.Progress, i.Note, i.Result, i.ResultSize) = ("done", 1, null, result, SizeOf(result));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { foreach (var i in together) (i.State, i.Progress, i.Note) = ("new", 0, null); }
                catch (Exception ex)
                {
                    if (ex is not InvalidDataException) Log.Warn("convert", $"{next.Kind} to {choice.Format}: {ex.GetType().Name} 0x{ex.HResult:X8}");
                    foreach (var i in together.Where(i => i.State == "working")) (i.State, i.Progress, i.Note) = ("failed", 0, Reason(ex));
                }
                done += together.Count(i => i.State == "done");
                failed += together.Count(i => i.State == "failed");
                Changed?.Invoke();
            }
        }
        finally { _stop = null; Fetching = null; Changed?.Invoke(); }
        if (done + failed > 0 && !ct.IsCancellationRequested)
            Notice?.Invoke("Converter", failed == 0 ? $"{done} {(done == 1 ? "file is" : "files are")} converted." : $"{done} converted, {failed} couldn't be.");
    }

    private static string Reason(Exception ex) => ex switch
    {
        InvalidDataException => ex.Message,
        HttpRequestException or TaskCanceledException => "FFmpeg couldn't be downloaded. Check the internet and try again.",
        UnauthorizedAccessException => "Windows doesn't let Grim read or write there.",
        FileNotFoundException or DirectoryNotFoundException => "The file or folder isn't there any more.",
        IOException when (ex.HResult & 0xFFFF) is 0x70 or 0x27 => "The drive is full.",
        IOException when (ex.HResult & 0xFFFF) is 0x20 => "Another app is using the file.",
        IOException => ex.Message,
        _ => "Grim couldn't read this file.",
    };

    private static long SizeOf(string path) =>
        File.Exists(path) ? new FileInfo(path).Length : Directory.Exists(path) ? new DirectoryInfo(path).EnumerateFiles().Sum(f => f.Length) : 0;

    /// Tells the page how far it is, a few times a second.
    private void Tell(Action change) => _ui(() =>
    {
        change();
        if (Environment.TickCount64 - _told < 250) return;
        _told = Environment.TickCount64;
        Changed?.Invoke();
    });

    /// One file (or several pictures for one PDF) → the path of what came out. Not on the window's thread.
    private async Task<string> ConvertAsync(List<Item> items, ConvertChoice c, CancellationToken ct)
    {
        var item = items[0];
        if (!File.Exists(item.Path)) throw new FileNotFoundException();
        var folder = _saved.Folder ?? Path.GetDirectoryName(item.Path)!;
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException();
        var name = Path.GetFileNameWithoutExtension(item.Path);

        // Written under a name that is clearly not finished, and only named properly at the end.
        var part = Path.Combine(folder, $"~grim-{Guid.NewGuid():N}.part");
        try
        {
            if (item.Kind == ConvertKind.Pdf)
            {
                Directory.CreateDirectory(part);
                var pages = await ConvertPictures.PagesAsync(item.Path, part, name, c, (n, all) => Tell(() => item.Progress = (double)n / all), ct);
                if (pages != 1) return Finish(part, folder, name, "");
                var only = Directory.EnumerateFiles(part).Single();
                return Finish(only, folder, name, ConvertRules.Extension(c.Format));
            }
            if (item.Kind == ConvertKind.Picture) await PicturesAsync(items, c, part, ct);
            else if (item.Kind == ConvertKind.Office) await OfficeAsync(item.Path, part, ct);
            else await MediaAsync(item, c, part, ct);

            // Several photos in one PDF belong to no single moment.
            if (items.Count == 1) try { File.SetLastWriteTimeUtc(part, File.GetLastWriteTimeUtc(item.Path)); } catch (Exception ex) { Log.Quiet(ex); }
            return Finish(part, folder, items.Count == 1 ? name : $"{name} and {items.Count - 1} more", ConvertRules.Extension(c.Format));
        }
        finally
        {
            try { if (Directory.Exists(part)) Directory.Delete(part, recursive: true); else File.Delete(part); }
            catch (Exception ex) { Log.Quiet(ex); }
        }
    }

    private static string Finish(string made, string folder, string name, string extension)
    {
        while (true)
        {
            var path = ConvertRules.FreeName(folder, name, extension);
            try
            {
                if (extension == "") Directory.Move(made, path); else File.Move(made, path);
                return path;
            }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }        // taken a moment ago: the next name
        }
    }

    private async Task PicturesAsync(List<Item> items, ConvertChoice c, string part, CancellationToken ct)
    {
        if (c.Format != "pdf")
        {
            var p = await OpenAsync(items[0], c.Size, ct);
            if (c.Format == "ico") await ConvertPictures.WriteIconAsync(p, part);
            else if (c.Format == "webp") await WebpAsync(items[0], p, c, part, ct);
            else await ConvertPictures.WriteAsync(p, c.Format, c.Quality, part);
            return;
        }
        using var pdf = new ConvertPictures.PdfWriter(part);
        var pages = 0;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            try { await pdf.AddAsync(await OpenAsync(item, c.Size, ct), c.Quality); pages++; }
            // One bad picture among many is left out and says so.
            catch (Exception ex) when (items.Count > 1 && ex is not (OperationCanceledException or HttpRequestException)) { Tell(() => (item.State, item.Note) = ("failed", Reason(ex))); }
            Tell(() => item.Progress = 1);
        }
        if (pages == 0) throw new InvalidDataException("None of these pictures could be read.");
        pdf.Finish();
    }

    /// Windows opens most pictures. FFmpeg opens the rest, such as an iPhone's HEIC on a PC without Windows' paid HEVC extension.
    private async Task<ConvertPictures.Picture> OpenAsync(Item item, int most, CancellationToken ct)
    {
        try { return await ConvertPictures.ReadAsync(item.Path, most); }
        catch (Exception ex) when (ex is not (InvalidDataException or IOException or UnauthorizedAccessException)) { Log.Quiet(ex); }
        await NeedFfmpegAsync(item, ct);
        var temporary = Path.Combine(Path.GetTempPath(), $"grim-{Guid.NewGuid():N}.png");
        try
        {
            var (code, said) = await Ffmpeg.RunAsync(["-i", "file:" + item.Path, "-frames:v", "1", "-c:v", "png", "-f", "image2pipe", "-y", "file:" + temporary], null, ct);
            if (code != 0 || !File.Exists(temporary)) throw new InvalidDataException(ConvertRules.Why(said));
            return await ConvertPictures.ReadAsync(temporary, most, turn: false);             // FFmpeg has turned it already
        }
        finally { File.Delete(temporary); }
    }

    private async Task WebpAsync(Item item, ConvertPictures.Picture p, ConvertChoice c, string part, CancellationToken ct)
    {
        await NeedFfmpegAsync(item, ct);
        var temporary = Path.Combine(Path.GetTempPath(), $"grim-{Guid.NewGuid():N}.png");
        try
        {
            await ConvertPictures.WriteAsync(p, "png", "best", temporary);
            var (code, said) = await Ffmpeg.RunAsync(["-i", "file:" + temporary, "-c:v", "libwebp", "-quality", c.Quality switch { "small" => "60", "balanced" => "78", _ => "92" }, "-f", "webp", "-y", "file:" + part], null, ct);
            if (code != 0) throw new InvalidDataException(p.Width > 16383 || p.Height > 16383 ? "WebP pictures can be 16383 pixels at most. Choose a smaller size." : ConvertRules.Why(said));
        }
        finally { File.Delete(temporary); }
    }

    private async Task MediaAsync(Item item, ConvertChoice c, string part, CancellationToken ct)
    {
        await NeedFfmpegAsync(item, ct);
        var media = await Ffmpeg.ReadAsync(item.Path, ct);
        if (media.Tracks.Count == 0) throw new InvalidDataException("The file is damaged, or isn't what its name says.");
        var (args, problem) = ConvertRules.Ask(media, c);
        if (args is null) throw new InvalidDataException(problem);
        var (code, said) = await Ffmpeg.RunAsync(["-i", "file:" + item.Path, .. args, "-y", "file:" + part],
            seconds => { if (media.Seconds > 0) Tell(() => item.Progress = Math.Min(0.99, seconds / media.Seconds)); }, ct);
        if (code != 0) { Log.Warn("convert", $"FFmpeg to {c.Format}: exit {code}"); throw new InvalidDataException(ConvertRules.Why(said)); }
    }

    /// Office works only from a thread of its own kind, and its file has to end in .pdf.
    private static async Task OfficeAsync(string path, string part, CancellationToken ct)
    {
        var pdf = Path.Combine(Path.GetTempPath(), $"grim-{Guid.NewGuid():N}.pdf");
        var done = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try { ConvertOffice.ToPdf(path, pdf); done.SetResult(); }
            catch (System.Runtime.InteropServices.COMException ex) { Log.Quiet(ex); done.SetException(new InvalidDataException("Office couldn't open it. It may have a password or be damaged.")); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true, Name = "Office to PDF" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            await done.Task;
            ct.ThrowIfCancellationRequested();
            File.Move(pdf, part);
        }
        finally { File.Delete(pdf); }
    }

    private async Task NeedFfmpegAsync(Item item, CancellationToken ct)
    {
        if (Ffmpeg.Ready) return;
        Tell(() => (Fetching, item.Note) = (0, "Getting FFmpeg, only this once"));
        try { await Ffmpeg.FetchAsync(p => Tell(() => Fetching = p), ct); }
        finally { _ui(() => (Fetching, item.Note) = (null, null)); }
    }

    public static void Show(string result) =>
        Process.Start(new ProcessStartInfo("explorer.exe", Directory.Exists(result) ? $"\"{result}\"" : $"/select,\"{result}\"") { UseShellExecute = true })?.Dispose();

    public void Dispose() => Stop();
}
