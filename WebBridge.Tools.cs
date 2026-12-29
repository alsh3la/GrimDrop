using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Drop;

/// The pages Text shortcuts, Apps and Internet (Web\js\shortcuts.js, apps.js, internet.js).
///   C# → JS: {type:"shortcuts"}, {type:"shortcutSaved"}, {type:"apps"}, {type:"appUpdates"}, {type:"internet"}, {type:"internetSpeed"}
///   JS → C#: commands that begin with ts, ap and in.
public sealed partial class WebBridge
{
    private bool _internetShown;

    private void ListenToTools(bool on)
    {
        var (shortcuts, apps, net) = (_window.TextShortcuts, _window.Apps, _window.NetUsage);
        if (on) { shortcuts.Changed += PushShortcuts; apps.Changed += PushApps; apps.Updates.Changed += PushUpdates; net.Changed += PushInternet; net.Speed += PushSpeed; }
        else { shortcuts.Changed -= PushShortcuts; apps.Changed -= PushApps; apps.Updates.Changed -= PushUpdates; net.Changed -= PushInternet; net.Speed -= PushSpeed; }
    }

    private void PushShortcuts()
    {
        if (!_ready) return;
        var s = _window.TextShortcuts;
        Post(new { type = "shortcuts", on = s.On, items = s.Items.Select(i => new { keys = i.Keys, text = i.Text }) });
    }

    private void PushApps()
    {
        if (!_ready) return;
        var a = _window.Apps;
        Post(new
        {
            type = "apps", busy = a.Busy, result = a.Result, failed = a.Failed, scanned = a.ScannedAt is not null,
            apps = a.Apps.Select(p => new
            {
                key = p.Key, code = p.Code, name = p.Name, publisher = p.Publisher, version = p.Version, size = p.Size, installed = p.Installed?.ToString("yyyy-MM-dd"),
                icon = p.Icon, store = p.Package is not null, folder = p.Folder is not null, canRemove = p.CanRemove,
            }),
        });
        PushUpdates();
    }

    private void PushUpdates()
    {
        if (!_ready) return;
        var u = _window.Apps.Updates;
        Post(new
        {
            type = "appUpdates", busy = u.Busy, problem = u.Problem, missing = u.Missing, result = u.Result, @checked = u.CheckedAt?.ToShortTimeString(),
            items = u.List.Select(i => new { key = i.Key, id = i.Id, name = i.Name, from = i.From, to = i.To, codes = i.Codes, state = i.State, progress = i.Progress, note = i.Note }),
        });
    }

    private void PushInternet()
    {
        // The live meter goes on behind other pages, but only this one needs to hear about it.
        if (!_ready || !_internetShown) return;
        var n = _window.NetUsage;
        static object App(NetUsage.App a) => new { key = a.Key, name = a.Name, path = a.Path, icon = a.Icon, received = a.Received, sent = a.Sent, nowReceived = a.NowReceived, nowSent = a.NowSent };
        Post(new
        {
            type = "internet", days = n.Days, busy = n.Busy, problem = n.Problem, network = n.Network, connected = n.Connected, apps = n.Used.Select(App),
            live = n.Live, liveProblem = n.LiveProblem, liveSince = n.LiveSince?.ToShortTimeString(), liveApps = n.LiveApps.Select(App),
        });
    }

    private void PushSpeed(long received, long sent) => Post(new { type = "internetSpeed", received, sent });

    private async Task OnToolsAsync(string cmd, JsonNode? msg)
    {
        var (shortcuts, apps, net) = (_window.TextShortcuts, _window.Apps, _window.NetUsage);
        switch (cmd)
        {
            case "tsOn": shortcuts.On = Yes(msg, "on"); break;
            case "tsPut":
                var problem = shortcuts.Put(Str(msg, "old") is { Length: > 0 } old ? old : null, Str(msg, "keys"), Str(msg, "text"));
                Post(new { type = "shortcutSaved", problem });
                break;
            case "tsRemove": shortcuts.Remove(Str(msg, "keys")); break;

            // The page is opened: the list every time, updates when they were last looked for a while ago.
            case "apShow":
                if (apps.Busy is null && apps.Updates.Busy is null) await apps.ScanAsync();
                if (apps.Updates.Busy is null && !GameGuard.GameRunning && (apps.Updates.CheckedAt is not { } at || DateTime.Now - at > TimeSpan.FromHours(6))) await apps.Updates.CheckAsync();
                break;
            case "apCheck":
                await apps.ScanAsync();
                await apps.Updates.CheckAsync();
                break;
            case "apUpdate":
                await apps.Updates.UpdateAsync(msg?["keys"]?.AsArray().Select(k => k?.GetValue<string>()).OfType<string>().ToHashSet() ?? []);
                await apps.ScanAsync();
                break;
            case "apCancel": apps.Updates.Cancel(); break;
            case "apRemove": await apps.RemoveAsync(Str(msg, "key")); break;
            case "apFolder": apps.OpenFolder(Str(msg, "key")); break;
            case "apWinget": Process.Start(new ProcessStartInfo("ms-windows-store://pdp/?ProductId=9NBLGGH4NNS1") { UseShellExecute = true })?.Dispose(); break;

            // Watched only while the page shows.
            case "inWatch": net.Watch(_internetShown = Yes(msg, "on")); PushInternet(); break;
            case "inShow": await net.LookAsync(Int(msg, "days")); break;
            case "inLive": if (Yes(msg, "on")) _ = net.StartLiveAsync(); else net.StopLive(); break;
            case "inBlock": await _window.NetBlock.BlockAsync(Str(msg, "path")); break;
        }
    }
}
