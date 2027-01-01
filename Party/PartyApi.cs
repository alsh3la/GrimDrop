using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Drop;

public sealed record PartyMember(string Account, string Name, string Platform, bool Voice, string Device);
public sealed record PartyRoom(string Id, string Owner, IReadOnlyList<PartyMember> Members, (string Id, string Token)? Relay)
{
    /// "RS's party", for the page.
    public string Title => (Owner.Length > 0 ? Owner : Members.FirstOrDefault()?.Name) is { Length: > 0 } who ? $"{who}'s party" : "A party";
}
public sealed record RelayPeer(string Id, string Sdp);

/// PlayStation parties: who is in one, joining and leaving, the messages members' apps send each other, and Sony's relay for the sound.
/// From CrossParty (https://github.com/npanu420/CrossParty, MIT, see LICENSE.CrossParty.txt), changed for Grim: joining by invitation, and keys that are renewed.
public sealed class PartyApi(HttpClient http, PartyHosts hosts, Func<CancellationToken, Task<string>> key)
{
    /// How the PlayStation App numbers itself in messages between members; a PS5 is 5, a PS4 3.
    public const ulong Phone = 100001;
    private const int MaxPart = 2978;
    private readonly string _parties = hosts.Api + "/sessionManager/v2", _relay = hosts.Api + "/rtcBridge/v1/bridges";

    // ---- parties ----------------------------------------------------------------------------------------------

    /// The parties this account is in from this PC (left over when Grim was closed the hard way), then the ones it's invited to.
    public async Task<List<PartyRoom>> OpenAsync(string account, string device, CancellationToken ct)
    {
        var mine = await SendAsync(HttpMethod.Get, $"{_parties}/users/me/partySessions", null, ct);
        var invited = await SendAsync(HttpMethod.Get, $"{_parties}/users/me/partySessionsInvitations", null, ct);
        var ids = new List<string>();
        FindIds(mine, ids);
        FindIds(invited, ids);
        var rooms = new List<PartyRoom>();
        foreach (var id in ids.Distinct().Take(10))
        {
            if (await RoomAsync(id, ct) is not { Members.Count: > 0 } room) continue;             // over, or no longer for us
            var me = room.Members.Where(m => m.Account == account).ToList();
            if (me.Count == 0 || me.Any(m => m.Device.Equals(device, StringComparison.OrdinalIgnoreCase))) rooms.Add(room);
        }
        return rooms;
    }

    /// The open party this player is in, when the account is their friend and the party lets friends in. Sony lists those without an invitation.
    /// (The list's address is from PartyBridge, https://github.com/RinnetGroup/PartyBridge, MIT.)
    public async Task<PartyRoom?> FriendsAsync(string player, CancellationToken ct)
    {
        var all = new List<JsonObject>();
        FindParties(await SendAsync(HttpMethod.Get, $"{_parties}/friends/partySessions", null, ct), all);
        foreach (var p in all.Where(p => p["partyJoinable"]?.ToString() != "false").DistinctBy(p => p["sessionId"]!.ToString()).Take(10))
        {
            var names = new List<string>();
            FindNames(p, names);
            if (names.Count > 0 && !names.Contains(player, StringComparer.OrdinalIgnoreCase)) continue;      // no names at all: look inside
            var room = await RoomAsync(p["sessionId"]!.ToString(), ct);
            if (room is null && names.Count > 0) return new PartyRoom(p["sessionId"]!.ToString(), player, [], null);          // the rest shows once it's in
            if (room?.Members.Any(m => m.Name.Equals(player, StringComparison.OrdinalIgnoreCase)) == true) return room;
        }
        return null;
    }

    private static void FindParties(JsonNode? n, List<JsonObject> found)
    {
        if (n is JsonObject o)
        {
            if (o["sessionId"] is JsonValue) { found.Add(o); return; }
            foreach (var (_, x) in o) FindParties(x, found);
        }
        else if (n is JsonArray a) foreach (var x in a) FindParties(x, found);
    }

    private static void FindNames(JsonNode? n, List<string> found)
    {
        if (n is JsonObject o)
        {
            if (o["onlineId"] is JsonValue v) found.Add(v.ToString());
            foreach (var (_, x) in o) FindNames(x, found);
        }
        else if (n is JsonArray a) foreach (var x in a) FindNames(x, found);
    }

    private static void FindIds(JsonNode? n, List<string> found)
    {
        if (n is JsonObject o)
        {
            if (o["sessionId"] is JsonValue v) found.Add(v.ToString());
            foreach (var (_, x) in o) FindIds(x, found);
        }
        else if (n is JsonArray a) foreach (var x in a) FindIds(x, found);
    }

    /// null: the party is over.
    public async Task<PartyRoom?> RoomAsync(string id, CancellationToken ct)
    {
        JsonNode r;
        try { r = await SendAsync(HttpMethod.Get, $"{_parties}/partySessions?view=v3", null, ct, ("X-PSN-SESSION-MANAGER-SESSION-IDS", id)); }
        catch (PartyException ex) when (ex.Status is 403 or 404) { return null; }
        var s = (r["v2PartySessions"] as JsonArray)?.FirstOrDefault(x => x?["sessionId"]?.ToString() == id);
        if (s is null) return null;
        var members = (s["members"] as JsonArray ?? []).OfType<JsonObject>().Select(m => new PartyMember(m["accountId"]?.ToString() ?? "",
            m["onlineId"]?.ToString() ?? "", m["platform"]?.ToString() ?? "", m["voiceChatActivated"]?.ToString() != "false", m["deviceUniqueId"]?.ToString() ?? "")).ToList();
        var relay = (s["bridges"] as JsonArray)?.FirstOrDefault(b => b?["bridgeId"] is not null && b["bridgeToken"] is not null);
        return new PartyRoom(id, s["owner"]?["onlineId"]?.ToString() ?? "", members, relay is null ? null : (relay["bridgeId"]!.ToString(), relay["bridgeToken"]!.ToString()));
    }

    public async Task JoinAsync(string id, CancellationToken ct)
    {
        try
        {
            await SendAsync(HttpMethod.Post, $"{_parties}/partySessions/{id}/members", new JsonObject
            {
                ["members"] = new JsonArray(new JsonObject
                {
                    ["accountId"] = "me", ["platform"] = "me", ["voiceChatActivated"] = true,
                    ["pushContexts"] = new JsonArray(new JsonObject { ["contextId"] = Guid.NewGuid().ToString() }),
                    ["customData4"] = Data4(),
                }),
            }, ct);
        }
        catch (PartyException ex) when (ex.Status == 403)
        {
            throw new PartyException("Sony doesn't let this account into the party. A new account has to sign in on a real PlayStation once first.", status: 403);
        }
    }

    public Task LeaveAsync(string id, CancellationToken ct) => SendAsync(HttpMethod.Delete, $"{_parties}/partySessions/{id}/members/me", null, ct);

    public Task ChangeMeAsync(string id, string name, JsonNode value, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"{_parties}/partySessions/{id}/members/me", new JsonObject { [name] = value }, ct);

    /// The account's own name on PlayStation.
    public async Task<string> NameAsync(string account, CancellationToken ct) =>
        (await SendAsync(HttpMethod.Get, $"{hosts.Api}/userProfile/v1/internal/users/{account}/profiles", null, ct))["onlineId"]?.ToString() ?? "";

    /// The account's picture as a data: address, or "" when there's none. Only from Sony's own servers, and not with the account's key.
    public async Task<string> PictureAsync(string account, CancellationToken ct)
    {
        var all = (await SendAsync(HttpMethod.Get, $"{hosts.Api}/userProfile/v1/internal/users/{account}/profiles", null, ct))["avatars"] as JsonArray;
        var url = (all?.FirstOrDefault(a => a?["size"]?.ToString() == "m") ?? all?.FirstOrDefault())?["url"]?.ToString().Replace("http://", "https://");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var from) || from.Scheme != "https"
            || !new[] { ".playstation.net", ".playstation.com" }.Any(h => from.Host.EndsWith(h, StringComparison.OrdinalIgnoreCase))) return "";
        using var res = await http.GetAsync(from, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode || res.Content.Headers.ContentType?.MediaType is not ("image/png" or "image/jpeg" or "image/webp") || res.Content.Headers.ContentLength is not (> 0 and < 400_000)) return "";
        return $"data:{res.Content.Headers.ContentType!.MediaType};base64,{Convert.ToBase64String(await res.Content.ReadAsByteArrayAsync(ct))}";
    }

    /// What the PlayStation App says about itself; the ninth part is where it is on the relay.
    public static string Data4(string relay = "") => Convert.ToBase64String(Encoding.UTF8.GetBytes(
        new JsonArray("", "AQAAAA==", "1", "0", "6.2.0", "0", "0", "0", relay, "").ToJsonString()));

    // ---- messages between members -----------------------------------------------------------------------------

    /// Sends JSON to one member's app, in as many parts as it takes. kind 1: about the sound; 3: moving to the relay.
    public async Task TellAsync(string id, string from, string to, string platform, int kind, JsonObject message, CancellationToken ct)
    {
        foreach (var packet in Pack(from, kind, Encoding.UTF8.GetBytes(message.ToJsonString())))
            await SendAsync(HttpMethod.Post, $"{_parties}/partySessions/{id}/customMessage", new JsonObject
            {
                ["channel"] = "miranda:12", ["payload"] = packet, ["withoutSequenceNumber"] = true,
                ["to"] = new JsonArray(new JsonObject { ["accountId"] = to, ["platform"] = platform }),
            }, ct);
    }

    private const string Envelope = "ver=1.0, type=binary, body=";

    public static IEnumerable<string> Pack(string from, int kind, byte[] data)
    {
        var total = Math.Max(1, (data.Length + MaxPart - 1) / MaxPart);
        for (var part = 1; part <= total; part++)
        {
            byte[] body = [.. Encoding.ASCII.GetBytes($"{kind}/{part}/{total}\n"), .. data.Skip((part - 1) * MaxPart).Take(MaxPart)];
            // version, 0, "a message", 0, account, platform, 0, length; little endian
            var b = new byte[44 + body.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(b, 1);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), 1);
            BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(16), ulong.Parse(from));
            BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(24), Phone);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(40), (uint)body.Length);
            body.CopyTo(b, 44);
            yield return Envelope + Convert.ToBase64String(b);
        }
    }

    public sealed record Said(string From, ulong Platform, int Kind, JsonObject Message);

    /// Puts the parts of messages back together. One for each party.
    public sealed class Listener
    {
        private readonly Dictionary<string, (int Kind, int Part, int Total, List<byte> Data)> _parts = [];

        /// null: not all of it yet, or not something this app understands.
        public Said? Hear(string payload)
        {
            byte[] b;
            try { b = Convert.FromBase64String(payload[(payload.IndexOf("body=", StringComparison.Ordinal) is >= 0 and var i ? i + 5 : 0)..].Trim()); }
            catch (FormatException) { return null; }
            if (b.Length < 44 || BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(8)) != 1 || BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(40)) != b.Length - 44) return null;
            var from = BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(16)).ToString();
            var platform = BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(24));
            var line = Array.IndexOf(b, (byte)'\n', 44);
            if (line < 0) return null;
            var head = Encoding.ASCII.GetString(b, 44, line - 44).Split('/');
            if (head.Length != 3 || !int.TryParse(head[0], out var kind) || !int.TryParse(head[1], out var part) || !int.TryParse(head[2], out var total)
                || part < 1 || part > total || total > 100) return null;
            var who = $"{from}/{platform}";
            if (part == 1) _parts[who] = (kind, 1, total, []);
            else if (!_parts.TryGetValue(who, out var had) || had.Kind != kind || had.Total != total || had.Part != part - 1) { _parts.Remove(who); return null; }
            var now = _parts[who] with { Part = part };
            now.Data.AddRange(b[(line + 1)..]);
            _parts[who] = now;
            if (part < total) return null;
            _parts.Remove(who);
            try { return JsonNode.Parse(now.Data.ToArray()) is JsonObject o ? new Said(from, platform, kind, o) : null; }
            catch (JsonException) { return null; }
        }
    }

    // ---- Sony's relay, for members who can't reach each other directly ----------------------------------------

    /// The party's relay. Makes one when there's none; when another member was faster, theirs is used.
    public async Task<(string Id, string Token)> RelayAsync(string party, CancellationToken ct)
    {
        for (var i = 0; i < 6; i++)                          // whoever asked for it may still be adding it
        {
            if (await RoomAsync(party, ct) is { Relay: { } there }) return there;
            await Task.Delay(500, ct);
        }
        var made = (await SendAsync(HttpMethod.Post, _relay, new JsonObject(), ct, Title))["bridge"]!;
        var mine = (Id: made["bridgeId"]!.ToString(), Token: made["bridgeToken"]!.ToString());
        await SendAsync(HttpMethod.Post, $"{_parties}/partySessions/{party}/bridges",
            new JsonObject { ["bridges"] = new JsonArray(new JsonObject { ["bridgeId"] = mine.Id, ["bridgeToken"] = mine.Token }) }, ct, ("X-PSN-SESSION-MANAGER-IGNORE-CONFLICT", "true"));
        if (await RoomAsync(party, ct) is not { Relay: { } used } || used.Id == mine.Id) return mine;
        try { await SendAsync(HttpMethod.Delete, $"{_relay}/{mine.Id}", null, ct, Title, Token(mine.Token)); } catch (PartyException ex) { Log.Quiet(ex); }
        return used;
    }

    public async Task<RelayPeer> RelayJoinAsync((string Id, string Token) relay, CancellationToken ct) =>
        Peer(await SendAsync(HttpMethod.Post, $"{_relay}/{relay.Id}/peers?allow_duid_duplication=false&g=2", Sound(), ct, Title, Token(relay.Token)));

    /// A new offer, after someone came or went.
    public async Task<RelayPeer> RelayOfferAsync((string Id, string Token) relay, string peer, CancellationToken ct) =>
        Peer(await SendAsync(HttpMethod.Post, $"{_relay}/{relay.Id}/peers/{peer}/offer", Sound(), ct, Title, Token(relay.Token)));

    public Task RelayAnswerAsync((string Id, string Token) relay, string peer, string sdp, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"{_relay}/{relay.Id}/peers/{peer}/answer", new JsonObject { ["answer"] = new JsonObject { ["sdp"] = sdp } }, ct, Title, Token(relay.Token));

    public async Task<int> RelayCountAsync((string Id, string Token) relay, CancellationToken ct) =>
        ((await SendAsync(HttpMethod.Get, $"{_relay}/{relay.Id}?fields=bridgeId,peer.peerId", null, ct, Title, Token(relay.Token)))["bridge"]?["peers"] as JsonArray)?.Count ?? 0;

    public Task RelayLeaveAsync((string Id, string Token) relay, string peer, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"{_relay}/{relay.Id}/peers/{peer}", null, ct, Title);

    private static readonly (string, string) Title = ("X-PSN-RTC-TITLE-ID", "METROPOL_AND");
    private static (string, string) Token(string t) => ("X-PSN-BRIDGE-TOKEN", t);

    private static RelayPeer Peer(JsonNode r)
    {
        var p = r["peer"] ?? r;
        return new RelayPeer(p["peerId"]?.ToString() ?? "", p["offer"]?["sdp"]?.ToString() ?? throw new PartyException("Sony's relay gave no offer."));
    }

    private static JsonObject Sound() => new()
    {
        ["mediaTypes"] = new JsonObject
        {
            ["application"] = new JsonObject { ["isRequired"] = true },
            ["audio"] = new JsonObject
            {
                ["isRequired"] = true,
                ["opus"] = new JsonArray(new JsonObject { ["codec"] = "CELT", ["bitrate"] = 40, ["channels"] = 1, ["ptime"] = 40, ["samplingRates"] = new JsonArray(16000) }),
            },
        },
    };

    // ---- asking -----------------------------------------------------------------------------------------------

    private async Task<JsonNode> SendAsync(HttpMethod method, string url, JsonNode? body, CancellationToken ct, params (string Name, string Value)[] headers)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await key(ct));
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.AcceptLanguage.ParseAdd("en-US");
        foreach (var (name, value) in headers) req.Headers.TryAddWithoutValidation(name, value);
        if (body is not null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var res = await http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            Log.Info("party", $"{method} {new Uri(url).AbsolutePath}: {(int)res.StatusCode} {text[..Math.Min(text.Length, 300)]}");
            throw new PartyException($"PlayStation answered {(int)res.StatusCode}.", signedOut: (int)res.StatusCode == 401, status: (int)res.StatusCode);
        }
        try { return JsonNode.Parse(text) ?? new JsonObject(); }
        catch (JsonException) { return new JsonObject(); }
    }
}
