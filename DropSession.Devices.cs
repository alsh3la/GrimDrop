using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Enumeration;
using Windows.Networking;
using Windows.Networking.ServiceDiscovery.Dnssd;
using Windows.Networking.Sockets;

namespace Drop;

/// What devices ask this PC for (status, files) and what this PC asks them (search, files, phone status).
public sealed partial class DropSession
{
    // MARK: Monitoring

    private async Task HandleStatsAsync(DropLink link, WireHeader h)
    {
        if (h.Id is not { } id) return;
        if (!IsTrusted(link))
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = "Pair this device with “Always Allow” first." });
            return;
        }
        var stats = await Task.Run(SystemMonitor.Read);
        await link.SendAsync(FrameKind.Done, new WireHeader { Id = id, Stats = stats });
    }

    private async Task HandleShotAsync(DropLink link, string peer, WireHeader h)
    {
        if (h.Id is not { } id) return;
        string? refusal =
            !IsTrusted(link) ? "Pair this device with “Always Allow” first."
            : !AllowScreenshots ? $"Screenshots are off on {DeviceName}. Turn them on in Grim › Settings."
            : ScreenCapture.IsLocked() ? $"{DeviceName} is locked. Unlock it first."
            : null;

        string path;
        if (refusal is null)
        {
            try { path = await ScreenCapture.CaptureAsync(); }
            catch (Exception ex) { refusal = ex.Message; path = ""; }
        }
        else path = "";

        if (refusal is not null)
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = refusal });
            return;
        }

        await link.SendAsync(FrameKind.Done, new WireHeader { Id = id, Name = Path.GetFileName(path) });
        Log.Info("remote", $"Screenshot sent to {peer}");
        _ui.TryEnqueue(async () =>
        {
            try { await Enqueue(peer, () => SendFileAsync(path, peer)); }
            finally { TryDelete(path); }
        });
    }

    private async Task HandleBoostAsync(DropLink link, WireHeader h)
    {
        if (h.Id is not { } id) return;
        string? refusal =
            !IsTrusted(link) ? "Pair this device with “Always Allow” first."
            : !AllowPowerControl ? $"Power control is off on {DeviceName}. Turn it on in Grim › Settings."
            : h.Name is not ("boost" or "reopen") ? $"Unknown Game Boost command “{h.Name}”."
            : null;
        if (refusal is not null)
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = refusal });
            return;
        }

        string result;
        try
        {
            result = await OnUiAsync(async () =>
            {
                if (h.Name == "boost") return await Boost.BoostNowAsync();
                var count = Boost.Closed.Count(c => c.CanReopen);
                await Boost.ReopenAsync();
                return Boost.Result ?? (count == 0 ? "Nothing to reopen." : "Done.");
            });
        }
        catch (Exception ex)
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = ex.Message });
            return;
        }
        await link.SendAsync(FrameKind.Done, new WireHeader { Id = id, Text = result });
        Log.Info("remote", $"Game Boost “{h.Name}” from a paired device: {result}");
    }

    // MARK: Browsing this PC's files

    private string? FilesRefusal(DropLink link) =>
        !IsTrusted(link) ? "Pair this device with “Always Allow” first."
        : !AllowFiles ? $"File access is off on {DeviceName}. Turn it on in Grim › Settings."
        : null;

    // MARK: Phone status (cached, so it shows after the phone leaves)

    private Dictionary<string, PhoneStatus>? _statuses;
    private Dictionary<string, PhoneStatus> Statuses => _statuses ??= LoadStatuses();

    /// Raised on the UI thread when a phone's status arrives.
    public event Action? StatusChanged;

    /// A phone running Grim in the background started ringing (name of the phone).
    public event Action<string>? IncomingCall;

    /// The phone asked to play (true) or stop (false) its audio through this PC.
    /// "Cancel shutdown" on the iPhone: it stops the shutdown timer too.
    public event Action? ShutdownCancelled;
    public event Action<string, bool>? SpeakerRequested;

    public IReadOnlyDictionary<string, PhoneStatus> PhoneStatuses => Statuses;

    private void SetStatus(string peer, PhoneStatus status)
    {
        status.Seen = DateTime.Now;
        _ui.TryEnqueue(() =>
        {
            var before = Statuses.TryGetValue(peer, out var old) ? old.Call : null;
            if (status.Call == "ringing" && before != "ringing") IncomingCall?.Invoke(peer);
            Statuses[peer] = status;
            SaveStatuses();
            StatusChanged?.Invoke();
        });
    }

    public void ForgetStatus(string peer)
    {
        if (Statuses.Remove(peer)) { SaveStatuses(); StatusChanged?.Invoke(); }
    }

    private static Dictionary<string, PhoneStatus> LoadStatuses()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, PhoneStatus>>(File.ReadAllText(AppPaths.File("device-status.json"))) ?? []; }
        catch { return []; }
    }

    private void SaveStatuses()
    {
        try { File.WriteAllText(AppPaths.File("device-status.json"), JsonSerializer.Serialize(Statuses)); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    // MARK: Searching a phone (Spotlight)

    public IEnumerable<string> SearchablePeers => _links.Where(l => l.Value.Knows("search")).Select(l => l.Key).ToList();

    /// Files in the phone's Library whose name contains the query (paths in Entry.Path).
    public async Task<List<FsEntry>> SearchRemoteAsync(string peer, string query, TimeSpan timeout)
    {
        var reply = await RequestAsync(peer, FrameKind.Search, new WireHeader { Name = query }, timeout);
        return reply.Entries ?? [];
    }

    // MARK: Browsing a phone's files (Grim on iPhone answers list / fetch)

    /// True when the connected device lets this PC browse its files (its hello lists "list").
    public bool CanBrowse(string peer) => _links.TryGetValue(peer, out var l) && l.PeerCaps?.Contains("list") == true;

    /// Lists a folder on the device ("" = where it starts). Paths use "/".
    public async Task<(string Path, List<FsEntry> Entries, string? Note)> ListRemoteAsync(string peer, string path)
    {
        var reply = await RequestAsync(peer, FrameKind.List, new WireHeader { Name = path }, TimeSpan.FromSeconds(20));
        return (reply.Path ?? path, reply.Entries ?? [], reply.Text);
    }

    /// Asks the device to send a file (folders come as .zip). It arrives like any received file.
    public async Task FetchRemoteAsync(string peer, string path)
    {
        await RequestAsync(peer, FrameKind.Fetch, new WireHeader { Name = path }, TimeSpan.FromSeconds(20));
        Log.Info("remote", $"Downloading “{path}” from {peer}");
    }

    /// Sends a request and waits for done (returned) or failed (thrown with the device's reason).
    private async Task<WireHeader> RequestAsync(string peer, FrameKind kind, WireHeader header, TimeSpan timeout)
    {
        if (!_links.TryGetValue(peer, out var link)) throw new InvalidOperationException($"{peer} isn't connected.");
        var id = Guid.NewGuid().ToString("N");
        header.Id = id;
        var reply = link.ExpectReply(id);
        await link.SendAsync(kind, header);
        if (await Task.WhenAny(reply, Task.Delay(timeout)) != reply)
        {
            link.Deliver(id, FrameKind.Failed, new WireHeader());          // drop the waiting slot
            throw new TimeoutException($"{peer} didn't answer. Update Grim on it.");
        }
        var (k, answer) = await reply;
        if (k != FrameKind.Done) throw new InvalidOperationException(answer.Reason ?? $"{peer} refused.");
        return answer;
    }

    private async Task HandleListAsync(DropLink link, WireHeader h)
    {
        if (h.Id is not { } id) return;
        if (FilesRefusal(link) is { } refusal)
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = refusal });
            return;
        }
        try
        {
            var roots = PcFiles.Roots(FilesEverywhere, ReceiveDirectory);
            if (string.IsNullOrEmpty(h.Name))
            {
                await link.SendAsync(FrameKind.Done, new WireHeader { Id = id, Path = "", Entries = roots });
                return;
            }
            if (PcFiles.Resolve(h.Name, roots) is not { } folder || !Directory.Exists(folder))
            {
                await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = "That folder isn't available." });
                return;
            }
            var (entries, note) = await Task.Run(() => PcFiles.List(folder));
            await link.SendAsync(FrameKind.Done, new WireHeader { Id = id, Path = folder, Entries = entries, Text = note });
        }
        catch (Exception ex)
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = ex.Message });
        }
    }

    private async Task HandleFetchAsync(DropLink link, string peer, WireHeader h)
    {
        if (h.Id is not { } id) return;
        var refusal = FilesRefusal(link);
        string? path = null;
        if (refusal is null)
        {
            path = PcFiles.Resolve(h.Name, PcFiles.Roots(FilesEverywhere, ReceiveDirectory));
            if (path is null || !(File.Exists(path) || Directory.Exists(path))) refusal = "That file isn't available.";
        }
        if (refusal is not null)
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = refusal });
            return;
        }
        await link.SendAsync(FrameKind.Done, new WireHeader { Id = id, Name = System.IO.Path.GetFileName(path) });
        Log.Info("remote", $"File “{System.IO.Path.GetFileName(path)}” downloaded by {peer}");
        var target = path!;
        _ui.TryEnqueue(() => _ = SendPathAsync(target, [peer]));     // folders are zipped first
    }

    /// Every 10 s: if the GPU is at or above the alert temperature, tell paired devices (at most every 10 min).
    private void OnAlertTick(object? _)
    {
        var limit = TempAlert;
        if (limit <= 0 || DateTime.UtcNow - _lastTempAlert < TimeSpan.FromMinutes(10)) return;
        if (SystemMonitor.GpuTemperature() is not { } temp || temp < limit) return;
        _ui.TryEnqueue(() =>
        {
            var targets = _links.Values.Where(l => IsTrusted(l) && l.Supports("alert")).ToList();
            if (targets.Count == 0) return;
            _lastTempAlert = DateTime.UtcNow;
            Log.Info("alert", $"GPU at {temp:0}°C, alert sent to {targets.Count} device(s)");
            var alert = new WireHeader { Name = "GPU is hot", Text = $"{DeviceName}: GPU at {temp:0}°C (alert at {limit}°C)." };
            foreach (var target in targets) _ = SendQuietlyAsync(target, FrameKind.Alert, alert);
        });
    }

    private static async Task SendQuietlyAsync(DropLink link, FrameKind kind, WireHeader header)
    {
        try { await link.SendAsync(kind, header); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    private void Detach(DropLink link, string name)
    {
        link.Dispose();
        if (!_links.TryGetValue(name, out var current) || current != link) return;
        Mic.Stop(name);
        Log.Info("connect", $"{name} disconnected");
        _links.Remove(name);
        _sendQueues.Remove(name);
        var peer = Devices.FirstOrDefault(p => p.Name == name);
        if (peer is not null)
        {
            peer.IsConnected = false;
            Prune(peer);
        }
        Refresh();
    }
}
