using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Drop;

/// What the Remote page decides and reads, without touching Windows: TailRemote's answers, and when it turns off by itself.
public static partial class RemoteRules
{
    /// The user's own choices (remote.json). Wifi is null until Grim knows what TailRemote is set to.
    public sealed class Config
    {
        public bool WithGrim { get; set; }                // on as soon as Grim starts
        public bool OffWithGrim { get; set; } = true;     // off when Grim is quit
        public int OffAfter { get; set; }                 // minutes without anyone connected; 0 = stays on
        public bool PauseInGames { get; set; }
        public bool Tell { get; set; } = true;            // a notification when someone connects or leaves
        public bool LockAfter { get; set; }
        public bool Awake { get; set; } = true;
        public bool Phone { get; set; } = true;           // the paired iPhone gets the address and may turn it on and off
        public bool? Wifi { get; set; }
        public int Port { get; set; } = DefaultPort;
    }

    public const int DefaultPort = 7444;
    public static readonly int[] OffAfterChoices = [0, 15, 60, 240, 720];

    /// 7443 and 17581 are TailRemote's own.
    public static bool PortAllowed(int port) => port is >= 1024 and <= 65535 and not (7443 or 17581);

    /// Someone who sees this PC's screen. Peer is Tailscale's id for the device, empty on the home network.
    public sealed record Guest(string Id, string Peer, bool Direct, bool Relayed);
    /// The way in without Tailscale. Qr carries the code, so a phone that scans it doesn't have to type it.
    public sealed record Wifi(bool On, int Port, string Code, string Address, string Qr, string Problem);
    /// Service: also reachable while Windows is locked, and then on from the moment Windows starts.
    public sealed record Status(string Address, string Problem, bool Service, IReadOnlyList<Guest> Guests, Wifi Wifi);
    /// A device that may come in from the home network without asking.
    public sealed record Trusted(string Id, string Name);

    /// TailRemote's own /api/status. Null when it isn't one.
    public static Status? Read(string json)
    {
        if (Parse(json) is not JsonObject o || o["direct"] is not JsonObject direct) return null;
        var guests = new List<Guest>();
        foreach (var s in o["sessions"] as JsonArray ?? [])
            if (Text(s, "connectionState") == "connected" && Text(s, "id") is { Length: > 0 } id)
                guests.Add(new(id, Text(s, "peerId"), Flag(s, "direct"), Text(s, "networkPath").StartsWith("relay", StringComparison.Ordinal)));
        var first = (direct["addresses"] as JsonArray)?.FirstOrDefault();
        return new(Web(Text(o, "url")), Text(o, "networkError"), Flag(o, "remoteUnlock"), guests,
            new(Flag(direct, "enabled"), Number(direct, "port") is var p && PortAllowed(p) ? p : DefaultPort, Text(direct, "token"), Web(Text(first, "url")),
                Web(Text(first, "qrUrl")) is { Length: > 0 } qr ? qr : Web(Text(first, "shareUrl")), Text(direct, "error")));
    }

    public static List<Trusted> ReadTrusted(string json) =>
        [.. (Parse(json) as JsonArray ?? []).Where(t => IsId(Text(t, "id"))).Select(t => new Trusted(Text(t, "id"), Text(t, "name") is { Length: > 0 } n ? n : Text(t, "platform")))];

    /// Only such an id is ever put into an address.
    public static bool IsId(string id) => HexId().IsMatch(id);

    /// Tailscale's own names for the devices, by id ("tailscale status --json"). TailRemote only names computers.
    public static Dictionary<string, string> Names(string json)
    {
        var names = new Dictionary<string, string>();
        foreach (var (_, peer) in Parse(json)?["Peer"] as JsonObject ?? [])
        {
            // An iPhone calls itself "localhost"; its name in Tailscale is the better one.
            var name = Text(peer, "DNSName").Split('.')[0] is { Length: > 0 } dns ? dns : Text(peer, "HostName");
            if (Text(peer, "ID") is { Length: > 0 } id && name != "") names[id] = name;
        }
        return names;
    }

    /// The newest installer for Windows in a release's SHA256SUMS.txt.
    public static (string Version, string File, string Sha256)? Setup(string sums) =>
        SetupLine().Match(sums) is { Success: true } m ? (m.Groups["version"].Value, m.Groups["file"].Value, m.Groups["sha"].Value) : null;

    /// The tags of finished releases that have an installer for Windows, newest first (GitHub's list of releases).
    public static List<string> WindowsReleases(string json) =>
        [.. (Parse(json) as JsonArray ?? []).Where(r => !Flag(r, "draft") && !Flag(r, "prerelease") && ReleaseTag().IsMatch(Text(r, "tag_name"))
            && (r!["assets"] as JsonArray ?? []).Any(a => Text(a, "name").EndsWith("-windows-x64-setup.exe", StringComparison.Ordinal))).Select(r => Text(r, "tag_name"))];

    public static bool Newer(string? there, string? here) => Version.TryParse(there, out var a) && Version.TryParse(here, out var b) && a > b;

    /// What is wrong with Tailscale, and where to fix it: "get", "open", "dns" or nothing.
    public static (string Text, string Help) Explain(string problem) =>
        problem == "" ? ("", "")
        : problem.Contains("isn't installed", StringComparison.OrdinalIgnoreCase) ? ("Tailscale isn't on this PC yet. It is the private way in when you are away from home, and it's free.", "get")
        : problem.Contains("MagicDNS", StringComparison.OrdinalIgnoreCase) || problem.Contains("HTTPS Cert", StringComparison.OrdinalIgnoreCase)
            ? ("One step is left: turn on MagicDNS and HTTPS Certificates in Tailscale.", "dns")
        : problem.Contains("Connect to Tailscale", StringComparison.OrdinalIgnoreCase) ? ("Tailscale isn't connected. Open it and sign in.", "open")
        : (problem, "");

    /// What the iPhone's Remote Control screen gets. Wifi carries the code, so it's only for a paired iPhone. Error: what went wrong; Note: what Tailscale still needs.
    public static string ForPhone(bool installed, Status? status, string? busy, string? error) => new JsonObject
    {
        ["installed"] = installed, ["on"] = status is not null, ["busy"] = busy is not null, ["service"] = status?.Service == true,
        ["address"] = status?.Address ?? "",
        ["wifi"] = status is { Wifi: { On: true } w } ? (w.Qr == "" ? w.Address : w.Qr) : "",
        ["note"] = Explain(status?.Problem ?? "").Text, ["error"] = error ?? "",
    }.ToJsonString();

    /// Why the iPhone may not do it, or null.
    public static string? PhoneRefusal(string wish, Config config, bool installed, Status? status) =>
        wish is not ("state" or "on" or "off") ? "This Grim on the PC is older. Update it."
        : !config.Phone ? "The PC doesn't allow it. Turn on “My iPhone can turn it on” on Grim's Remote page."
        : wish == "on" && !installed ? "Set up remote control on the PC first: Grim, Remote."
        : wish == "off" && status is { Service: true } ? "“Reach the locked PC” is on, so it can only be turned off on the PC."
        : null;

    public enum Do { Nothing, TurnOff, Pause, Resume }

    /// What to do by itself. Nobody who is connected is ever cut off, and the Windows service is left alone: each stop would need Windows' permission.
    public static Do Next(Config config, bool on, bool service, int guests, bool game, bool paused, TimeSpan alone)
    {
        if (paused && !on) return game && config.PauseInGames ? Do.Nothing : Do.Resume;
        if (!on || service || guests > 0) return Do.Nothing;
        if (game && config.PauseInGames) return Do.Pause;
        return config.OffAfter > 0 && alone >= TimeSpan.FromMinutes(config.OffAfter) ? Do.TurnOff : Do.Nothing;
    }

    private static JsonNode? Parse(string json) { try { return JsonNode.Parse(json); } catch (JsonException) { return null; } }
    private static string Text(JsonNode? n, string key) => n is JsonObject o && o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : "";
    private static bool Flag(JsonNode? n, string key) => n is JsonObject o && o[key] is JsonValue v && v.TryGetValue(out bool b) && b;
    private static int Number(JsonNode? n, string key) => n is JsonObject o && o[key] is JsonValue v && v.TryGetValue(out int i) ? i : 0;
    private static string Web(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme is "http" or "https") ? url : "";

    [GeneratedRegex(@"^(?<sha>[0-9a-fA-F]{64})[ \t]+\*?(?<file>TailRemote-(?<version>\d+\.\d+\.\d+)-windows-x64-setup\.exe)[ \t]*\r?$", RegexOptions.Multiline)]
    private static partial Regex SetupLine();
    [GeneratedRegex(@"^v?\d+\.\d+\.\d+$")]
    private static partial Regex ReleaseTag();
    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex HexId();
}
