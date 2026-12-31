using System.Diagnostics;
using System.Text.Json.Nodes;
using QRCoder;

namespace Drop;

/// The Remote page (Web\js\remote.js).
///   C# → JS: {type:"remote"} the state, the ways in with their QR codes, who is connected and the settings
///   JS → C#: commands that begin with rc
public sealed partial class WebBridge
{
    private readonly Dictionary<string, string[]> _qr = [];
    private readonly Dictionary<string, string> _remoteLinks = [];

    private void PushRemote()
    {
        if (!_ready) return;
        var r = _window.Remote;
        var s = r.Settings;
        _remoteLinks.Clear();
        var links = new List<object>();
        void Link(string way, string address, string qr)
        {
            if (address == "") return;
            _remoteLinks[way] = address;
            links.Add(new { way, address, qr = QrRows(qr == "" ? address : qr) });
        }
        if (r.Status is { } on)
        {
            Link("tailscale", on.Address, "");
            if (on.Wifi.On) Link("wifi", on.Wifi.Address, on.Wifi.Qr);
        }
        var (text, help) = RemoteRules.Explain(r.Status?.Problem ?? "");
        Post(new
        {
            type = "remote", supported = TailRemote.Supported, version = r.Version, on = r.On, busy = r.Busy, progress = r.Progress, problem = r.Problem, update = r.Update, paused = r.Paused,
            service = r.Status?.Service, links, tailscale = new { text, help }, code = r.Status?.Wifi is { On: true } w ? w.Code : null, wifiProblem = r.Status?.Wifi.Problem,
            offAt = r.OffAt is { } at ? new DateTimeOffset(at).ToUnixTimeMilliseconds() : (long?)null,
            guests = r.Guests.Select(g => new { name = g.Name, direct = g.Direct, relayed = g.Relayed, since = new DateTimeOffset(g.Since).ToUnixTimeMilliseconds() }),
            trusted = r.Trusted.Select(t => new { id = t.Id, name = t.Name }),
            settings = new { withGrim = s.WithGrim, offWithGrim = s.OffWithGrim, offAfter = s.OffAfter, pauseInGames = s.PauseInGames, tell = s.Tell, lockAfter = s.LockAfter, awake = s.Awake, phone = s.Phone, wifi = s.Wifi ?? false, port = s.Port },
        });
    }

    /// The code as rows of 0 and 1, which the page draws.
    private string[] QrRows(string text)
    {
        if (_qr.TryGetValue(text, out var rows)) return rows;
        if (_qr.Count > 8) _qr.Clear();
        using var generator = new QRCodeGenerator();
        using var code = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return _qr[text] = [.. code.ModuleMatrix.Select(row => string.Concat(row.Cast<bool>().Select(dark => dark ? '1' : '0')))];
    }

    private async Task OnRemoteAsync(string cmd, JsonNode? msg)
    {
        var r = _window.Remote;
        switch (cmd)
        {
            case "rcShow": r.Show(Yes(msg, "on")); break;
            case "rcInstall": await r.InstallAsync(); break;
            case "rcTurn": await r.TurnAsync(Yes(msg, "on")); break;
            case "rcSet": r.Set(Str(msg, "key"), Yes(msg, "on"), Int(msg, "number")); break;
            case "rcWifi": await r.WifiAsync(Yes(msg, "on"), Int(msg, "port")); break;
            case "rcNewCode": await r.NewCodeAsync(); break;
            case "rcForget": await r.ForgetAsync(Str(msg, "id")); break;
            case "rcService": await r.ServiceAsync(Yes(msg, "on")); break;
            case "rcWindow": TailRemote.OpenWindow(); break;
            case "rcCopy": case "rcOpen":
                if (!_remoteLinks.TryGetValue(Str(msg, "way"), out var link)) break;
                if (cmd == "rcOpen") { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose(); break; }
                var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(link);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                Say("Address copied");
                break;
            case "rcHelp":
                var page = Str(msg, "what") switch { "get" => "https://tailscale.com/download/windows", "dns" => "https://login.tailscale.com/admin/dns", "about" => "https://github.com/lewisorton/tailremote", _ => null };
                if (page is not null) { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true })?.Dispose(); break; }
                var app = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale-ipn.exe");
                if (File.Exists(app)) Process.Start(new ProcessStartInfo(app) { UseShellExecute = true })?.Dispose();
                break;
        }
    }
}
