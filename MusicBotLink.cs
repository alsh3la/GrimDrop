using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;

namespace Drop;

/// PS Music Bot (MusicBot folder) from Grim: friends' "please start the bot" requests become notifications, and the
/// tray can start the bot (MusicBot\run.bat: BlueStacks + PlayStation App + agent) or turn it off.
/// MusicBot's setup writes %LOCALAPPDATA%\Grim\musicbot.json with its folder, the Cloudflare address and the owner token.
/// Polls the Worker every 20 s while that file exists; nothing happens otherwise. "Start the bot" pressed by the
/// owner in Telegram starts it here without a click.
public sealed class MusicBotLink : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly DispatcherQueue _ui;
    private readonly CancellationTokenSource _stop = new();
    private readonly HashSet<string> _notified = [];
    private DateTime _startedAt = DateTime.MinValue;

    /// Title, text, click action (start the bot).
    public event Action<string, string, Action?>? Notice;

    public bool Configured => Load() is not null;
    /// The bot's agent is connected to Cloudflare (from the last poll).
    public bool Online { get; private set; }

    public MusicBotLink(DispatcherQueue ui)
    {
        _ui = ui;
        _ = Task.Run(PollLoop);
    }

    private sealed record LinkFile(string Folder, string CloudUrl, string Token);

    private static LinkFile? Load()
    {
        try
        {
            var path = AppPaths.File("musicbot.json");
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var r = doc.RootElement;
            var folder = r.TryGetProperty("folder", out var f) ? f.GetString() ?? "" : "";
            var url = r.TryGetProperty("cloud_url", out var u) ? u.GetString() ?? "" : "";
            var token = r.TryGetProperty("token", out var t) ? t.GetString() ?? "" : "";
            return Directory.Exists(folder) ? new LinkFile(folder, url.TrimEnd('/'), token) : null;
        }
        catch { return null; }
    }

    private async Task PollLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { await PollOnce(); }
            catch (Exception ex) { Log.Info("musicbot", $"poll: {ex.Message}"); }
            try { await Task.Delay(TimeSpan.FromSeconds(20), _stop.Token); } catch (TaskCanceledException) { return; }
        }
    }

    private async Task PollOnce()
    {
        if (Load() is not { CloudUrl.Length: > 0, Token.Length: > 0 } link) return;
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{link.CloudUrl}/api/requests");
        req.Headers.Add("X-Token", link.Token);
        using var res = await Http.SendAsync(req, _stop.Token);
        if (!res.IsSuccessStatusCode) return;
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(_stop.Token));
        Online = doc.RootElement.TryGetProperty("online", out var o) && o.GetBoolean();
        // The owner pressed "Start the bot" in Telegram: start it here, no click needed.
        if (!Online && doc.RootElement.TryGetProperty("start", out var st) && st.GetBoolean()
            && DateTime.Now - _startedAt > TimeSpan.FromMinutes(3))
        {
            Log.Info("musicbot", "start requested from Telegram");
            _ui.TryEnqueue(() => { Start(); Notice?.Invoke("PS Music Bot", "Starting (requested from Telegram)…", null); });
            return;
        }
        if (Online || !doc.RootElement.TryGetProperty("pending", out var pending)) return;

        var fresh = new List<string>();
        foreach (var r in pending.EnumerateArray())
        {
            var id = r.GetProperty("id").GetString() ?? "";
            if (_notified.Add(id)) fresh.Add(r.TryGetProperty("from", out var f) ? f.GetString() ?? "someone" : "someone");
        }
        if (fresh.Count == 0 || DateTime.Now - _startedAt < TimeSpan.FromMinutes(3)) return;
        var who = string.Join(", ", fresh.Distinct());
        Log.Info("musicbot", $"start requested by {who}");
        _ui.TryEnqueue(() => Notice?.Invoke($"{who} wants music 🎵", "Click to start the PS Music Bot.", Start));
    }

    /// BlueStacks + PlayStation App + agent, in a minimized window (MusicBot\run.bat).
    public void Start()
    {
        if (Load() is not { } link) return;
        var run = Path.Combine(link.Folder, "run.bat");
        if (!File.Exists(run)) { Notice?.Invoke("PS Music Bot", "run.bat not found: git pull in the Drop folder.", null); return; }
        _startedAt = DateTime.Now;
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c start \"PS Music Bot\" /min \"{run}\"")
        {
            WorkingDirectory = link.Folder, UseShellExecute = false, CreateNoWindow = true,
        });
        Log.Info("musicbot", "started");
        _ = AckAsync(link);
    }

    /// Asks the bot (through Cloudflare) to stop; it closes the BlueStacks instance it opened.
    public async void Stop()
    {
        if (Load() is not { CloudUrl.Length: > 0 } link) return;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{link.CloudUrl}/api/agent/stop")
            { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            req.Headers.Add("X-Token", link.Token);
            await Http.SendAsync(req);
            Online = false;
            Log.Info("musicbot", "stop sent");
        }
        catch (Exception ex) { Log.Info("musicbot", $"stop: {ex.Message}"); }
    }

    private async Task AckAsync(LinkFile link)
    {
        if (link.CloudUrl.Length == 0) return;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{link.CloudUrl}/api/requests/ack")
            { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            req.Headers.Add("X-Token", link.Token);
            await Http.SendAsync(req);
        }
        catch { }
    }

    public void Dispose() => _stop.Cancel();
}
