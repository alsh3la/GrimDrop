namespace Drop;

/// Reads what the list of files doesn't say by itself, in the background: titles and lengths of songs and videos, and the words in screenshots.
/// One file at a time; never while a game runs, and words only while nobody uses the PC. Everything stays on this PC.
public sealed class FileReader : IDisposable
{
    private readonly FileLibrary _files;
    private readonly CancellationTokenSource _stop = new();

    public FileReader(FileLibrary files)
    {
        _files = files;
        _ = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(8), _stop.Token);
            _files.ReadingIn(string.Join("|", TextGrab.Languages));
            while (true)
            {
                var busy = GameGuard.GameRunning || _files.Index.IsScanning || _files.Index.IsPaused;
                var read = !busy && (await FactsAsync() || (_files.ReadShots && MainWindow.IdleMinutes() > 1 && await WordsAsync()));
                await Task.Delay(read ? TimeSpan.FromMilliseconds(200) : TimeSpan.FromSeconds(6), _stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("files", "Reading titles and words stopped", ex); }
    }

    private async Task<bool> FactsAsync()
    {
        var wanted = _files.Index.Unread(words: false, 20);
        foreach (var f in wanted)
        {
            if (_stop.IsCancellationRequested || GameGuard.GameRunning) return false;
            // A file Windows can't read counts as read, or it would be tried for ever.
            var facts = new FileFacts();
            try { facts = await WindowsFiles.FactsAsync(f.Path, f.Kind).WaitAsync(TimeSpan.FromSeconds(20), _stop.Token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log.Quiet(ex); }
            _files.Index.SaveFacts(f, facts, words: false);
        }
        return wanted.Count > 0;
    }

    private async Task<bool> WordsAsync()
    {
        if (TextGrab.Languages.Count == 0) return false;        // Windows can't read text yet: Clipboard › Text grab adds a language
        var wanted = _files.Index.Unread(words: true, 4);
        foreach (var f in wanted)
        {
            if (_stop.IsCancellationRequested || GameGuard.GameRunning || MainWindow.IdleMinutes() < 0.1) return false;
            var words = "";
            try
            {
                var (pixels, width, height) = await WindowsFiles.PixelsAsync(f.Path);
                words = (await TextGrab.RecognizeAsync(pixels, width, height)).Text;
            }
            catch (Exception ex) { Log.Quiet(ex); }
            _files.Index.SaveFacts(f, new FileFacts(Words: words), words: true);
        }
        return wanted.Count > 0;
    }

    public void Dispose() => _stop.Cancel();
}
