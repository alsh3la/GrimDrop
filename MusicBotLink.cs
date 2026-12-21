using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;

namespace Drop;

/// PS Music Bot inside Grim (the "Music Bot" page, tray item and notifications).
/// The bot's brain is the Cloudflare Worker (MusicBot\cloud); its audio side is MusicBot\launcher.py, which Grim runs
/// hidden (no console): BlueStacks + PlayStation App + agent, with its output on the page. Grim talks to the Worker
/// with the owner token for state, queue, profiles and friends' start requests ("Start the bot" pressed by the owner in
/// Telegram starts it here without a click). MusicBot's setup writes %LOCALAPPDATA%\Grim\musicbot.json
/// (folder, Worker address, owner token); without it the page explains how to set the bot up.
public sealed class MusicBotLink : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private readonly DispatcherQueue _ui;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly HashSet<string> _notified = [];
    private readonly List<string> _log = [];
    private readonly object _logLock = new();
    private DateTime _startedAt = DateTime.MinValue;
    private Process? _proc;
    private bool _watching;

    /// Title, text, click action.
    public event Action<string, string, Action?>? Notice;
    /// Something on the page changed (state, log, process).
    public event Action? Changed;

    public bool Configured => Load() is not null;
    public bool CloudReady => Load() is { CloudUrl.Length: > 0, Token.Length: > 0 };
    /// The bot's agent is connected to Cloudflare (last poll).
    public bool Online { get; private set; }
    /// Grim started the bot and it's still running.
    public bool Running => _proc is { HasExited: false };
    public bool Busy { get; private set; }
    public string? Error { get; private set; }
    /// /api/state from the Worker (now playing, queue, requests…).
    public JsonNode? State { get; private set; }
    public JsonArray Profiles { get; private set; } = [];
    public string? PanelUrl => Load() is { CloudUrl.Length: > 0 } l ? $"{l.CloudUrl}/?t={l.Token}" : null;
    public string? Folder => Load()?.Folder;
    public IReadOnlyList<string> LogLines { get { lock (_logLock) return _log.ToList(); } }

    /// Start the bot by itself when a friend asks (no click).
    public bool AutoStart
    {
        get => Settings().AutoStart;
        set { var s = Settings(); s.AutoStart = value; SaveSettings(s); Changed?.Invoke(); }
    }

    /// The page is open: poll every 3 s instead of 20 s.
    public bool Watching
    {
        get => _watching;
        set { _watching = value; if (value) _wake.Release(); }
    }

    public MusicBotLink(DispatcherQueue ui)
    {
        _ui = ui;
        _ = Task.Run(PollLoop);
    }

    // ---- files ---------------------------------------------------------------------------------------------

    private sealed record LinkFile(string Folder, string CloudUrl, string Token);

    private static LinkFile? Load()
    {
        try
        {
            var path = AppPaths.File("musicbot.json");
            if (!File.Exists(path)) return null;
            var r = JsonNode.Parse(File.ReadAllText(path))!;
            var folder = r["folder"]?.GetValue<string>() ?? "";
            return Directory.Exists(folder)
                ? new LinkFile(folder, (r["cloud_url"]?.GetValue<string>() ?? "").TrimEnd('/'), r["token"]?.GetValue<string>() ?? "")
                : null;
        }
        catch { return null; }
    }

    private sealed class SettingsFile { public bool AutoStart { get; set; } }

    private static SettingsFile Settings()
    {
        try { return JsonSerializer.Deserialize<SettingsFile>(File.ReadAllText(AppPaths.File("musicbot-settings.json"))) ?? new(); }
        catch { return new(); }
    }

    private static void SaveSettings(SettingsFile s)
    {
        try { File.WriteAllText(AppPaths.File("musicbot-settings.json"), JsonSerializer.Serialize(s)); } catch { }
    }

    // ---- polling -------------------------------------------------------------------------------------------

    private async Task PollLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { await PollOnce(); }
            catch (Exception ex) when (!_stop.IsCancellationRequested) { Error = ex.Message; _ui.TryEnqueue(() => Changed?.Invoke()); }
            catch { return; }
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(_watching ? 3 : 20), _stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task<JsonNode?> CallAsync(string path, object? body = null)
    {
        if (Load() is not { CloudUrl.Length: > 0, Token.Length: > 0 } link) return null;
        using var req = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, $"{link.CloudUrl}{path}");
        req.Headers.Add("X-Token", link.Token);
        if (body is not null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var res = await Http.SendAsync(req, _stop.Token);
        var text = await res.Content.ReadAsStringAsync(_stop.Token);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Cloudflare {(int)res.StatusCode}: {text}");
        return JsonNode.Parse(text);
    }

    private async Task PollOnce()
    {
        if (!CloudReady) { State = null; _ui.TryEnqueue(() => Changed?.Invoke()); return; }
        var state = await CallAsync("/api/state");
        State = state;
        Error = null;
        Online = state?["agent"]?["online"]?.GetValue<bool>() ?? false;
        if (_watching && Profiles.Count == 0 && await CallAsync("/api/profiles") is { } p) Profiles = p["profiles"]?.AsArray() ?? [];
        _ui.TryEnqueue(() => Changed?.Invoke());
        if (Online) return;

        var req = await CallAsync("/api/requests");
        var recentlyStarted = Running || DateTime.Now - _startedAt < TimeSpan.FromMinutes(3);
        // The owner pressed "Start the bot" in Telegram: start here, no click.
        if (req?["start"]?.GetValue<bool>() == true && !recentlyStarted)
        {
            Log.Info("musicbot", "start requested from Telegram");
            _ui.TryEnqueue(() => { Start(); Notice?.Invoke("PS Music Bot", "Starting (requested from Telegram)…", null); });
            return;
        }
        var fresh = new List<string>();
        foreach (var r in req?["pending"]?.AsArray() ?? [])
            if (r?["id"]?.GetValue<string>() is { } id && _notified.Add(id)) fresh.Add(r["from"]?.GetValue<string>() ?? "someone");
        if (fresh.Count == 0 || recentlyStarted) return;
        var who = string.Join(", ", fresh.Distinct());
        Log.Info("musicbot", $"start requested by {who}");
        if (AutoStart)
            _ui.TryEnqueue(() => { Start(); Notice?.Invoke($"{who} wants music 🎵", "Starting the PS Music Bot…", null); });
        else
            _ui.TryEnqueue(() => Notice?.Invoke($"{who} wants music 🎵", "Click to start the PS Music Bot.", Start));
    }

    public void Refresh() => _wake.Release();

    // ---- start / stop --------------------------------------------------------------------------------------

    /// BlueStacks + PlayStation App + agent (MusicBot\launcher.py), hidden; its output goes to the page's log.
    public void Start()
    {
        if (Load() is not { } link || Running) return;
        _startedAt = DateTime.Now;
        lock (_logLock) _log.Clear();
        var pyFile = Path.Combine(link.Folder, "python_path.txt");
        var py = File.Exists(pyFile) ? File.ReadAllText(pyFile).Trim() : "";
        try
        {
            if (!File.Exists(py)) throw new FileNotFoundException("Run MusicBot\\setup.bat first (Python isn't set up).");
            var psi = new ProcessStartInfo(py, "-u launcher.py")
            {
                WorkingDirectory = link.Folder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            psi.Environment["PYTHONUNBUFFERED"] = "1";
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => AddLog(e.Data);
            proc.ErrorDataReceived += (_, e) => AddLog(e.Data);
            proc.Exited += (_, _) =>
            {
                AddLog($"— bot stopped (exit {SafeExit(proc)}) —");
                Refresh();
            };
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _proc = proc;
            Error = null;
            Log.Info("musicbot", "started");
            _ = AckAsync();
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            AddLog($"✖ {ex.Message}");
        }
        Changed?.Invoke();
        Refresh();
    }

    /// Asks the bot to stop (it closes the BlueStacks instance it opened); kills it if it doesn't within 25 s.
    public async void Stop()
    {
        Busy = true;
        Changed?.Invoke();
        try { await CallAsync("/api/agent/stop", new { }); } catch (Exception ex) { AddLog($"stop: {ex.Message}"); }
        var proc = _proc;
        if (proc is { HasExited: false })
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            try { await proc.WaitForExitAsync(wait.Token); }
            catch (OperationCanceledException) { try { proc.Kill(entireProcessTree: true); } catch { } }
        }
        Online = false;
        Busy = false;
        Changed?.Invoke();
        Refresh();
    }

    private async Task AckAsync()
    {
        try { await CallAsync("/api/requests/ack", new { }); } catch { }
    }

    private static string SafeExit(Process p) { try { return p.ExitCode.ToString(); } catch { return "?"; } }

    private void AddLog(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_logLock)
        {
            _log.Add(line);
            if (_log.Count > 300) _log.RemoveRange(0, _log.Count - 300);
        }
        _ui.TryEnqueue(() => Changed?.Invoke());
    }

    // ---- page actions --------------------------------------------------------------------------------------

    /// A bot command as the owner ("skip", "vol 60", "play …", "remove 2"…). Returns the bot's reply.
    public async Task<string> CommandAsync(string text)
    {
        try
        {
            var r = await CallAsync("/api/command", new { text });
            Refresh();
            return r?["reply"]?.GetValue<string>() ?? "";
        }
        catch (Exception ex) { return $"⚠ {ex.Message}"; }
    }

    /// "" (list), "add" {name}, "delete" {id}, "relink" {id}.
    public async Task ProfilesAsync(string action = "", string id = "", string name = "")
    {
        try
        {
            var r = action == "" ? await CallAsync("/api/profiles") : await CallAsync($"/api/profiles/{action}", new { id, name });
            Profiles = r?["profiles"]?.AsArray() ?? [];
        }
        catch (Exception ex) { Error = ex.Message; }
        Changed?.Invoke();
    }

    public void OpenPanel()
    {
        if (PanelUrl is { } url) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    }

    public void OpenFolder()
    {
        if (Folder is { } f) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{f}\"") { UseShellExecute = true })?.Dispose();
    }

    public void Dispose()
    {
        _stop.Cancel();
        // Grim is quitting: don't leave a bot running without its controller.
        try { if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true); } catch { }
    }
}
