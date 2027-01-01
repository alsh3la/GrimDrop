// The bot in a party with a stand-in for PlayStation: two members (a console that answers, a phone that calls first) get real connections and must hear the tone.
using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Concentus;
using Drop;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

if (args is ["--against", var address])                      // for trying it against another stand-in by hand
{
    var bot0 = Make(new PartyHosts(address, address, address, ""), TimeSpan.FromSeconds(1), out _);
    bot0.Changed += () => Console.WriteLine($"{bot0.Now.State}: {bot0.Now.Text}");
    await bot0.SignInAsync("cookie");
    bot0.Start("CABLE Input");
    await Task.Delay(TimeSpan.FromSeconds(20));
    await bot0.StopAsync();
    return 0;
}

var failed = 0;
void Is(bool ok, string what) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failed++; }
async Task<bool> Until(Func<bool> done, int seconds = 15) { for (var i = 0; i < seconds * 20 && !done(); i++) await Task.Delay(50); return done(); }

// ---- the parts by themselves
Is(PartyCable.EndOf("CABLE-A Input") == "CABLE-A Output" && PartyCable.EndOf("Speakers (Realtek)") == "", "the other end of the cable");
string[] mics = ["Microphone (Astro A50)", "CABLE-A Output (VB-Audio Cable ", "CABLE Output (VB-Audio Virtual "];
Is(PartyCable.Find("CABLE Output", mics) == 2 && PartyCable.Find("CABLE-A Output", mics) == 1, "each cable by its own name");
Is(PartyCable.Find("CABLE-B Output", mics) == -1 && PartyCable.Find("", mics) == -1, "never another microphone when the cable is missing");
var ear = new PartyApi.Listener();
var big = Encoding.UTF8.GetBytes(new JsonObject { ["sdp"] = new string('x', 7000) }.ToJsonString());
var parts = PartyApi.Pack("42", 1, big).ToList();
Is(parts.Count == 3 && ear.Hear(parts[0]) is null && ear.Hear(parts[1]) is null && ear.Hear(parts[2]) is { From: "42", Kind: 1 } whole && whole.Message["sdp"]!.ToString().Length == 7000, "a long message in parts");
Is(ear.Hear(parts[1]) is null && ear.Hear("nonsense!") is null && ear.Hear("body=AAAA") is null, "broken messages are ignored");
Is(PartyRelay.Straight("c=IN 172.30.10.66 IP4") == "c=IN IP4 172.30.10.66" && PartyRelay.Straight("c=IN IP4 1.2.3.4") == "c=IN IP4 1.2.3.4", "the relay's swapped address line");
using (var line = new RTCPeerConnection(new RTCConfiguration { X_UseRsaForDtlsCertificate = true, X_UseRtpFeedbackProfile = true }))
    Is(PartyRelay.Certificates.UseEcdsa(line), "the relay's certificate can still be set in this SIPSorcery");

// ---- a party
await using var sony = new Sony();
var bot = Make(sony.Hosts, TimeSpan.FromMilliseconds(400), out var file);
var checks = new ConcurrentDictionary<string, string>();
bot.Check += (n, s, _) => checks[n] = s;

sony.Finished = false;
try { await bot.SignInAsync("cookie"); Is(false, "waits for two-step verification"); } catch (PartyException) { Is(!bot.SignedIn, "waits for two-step verification"); }
sony.Finished = true;
await bot.SignInAsync("cookie");
Is(bot.SignedIn && bot.Name == "MusicBot", "signs in and knows its name");
Is(!Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(sony.Refresh), "the keys are locked on disk");

bot.Start("CABLE Input");
Is(await Until(() => bot.Now is { State: "waiting", Text: "Invite MusicBot to your party" }), "waits for an invitation");
var console = new Member(sony, "1001", "RS", "PS5");
var phone = new Member(sony, "1002", "Omar", "MOBILE_APP");
sony.Open("p1", console);
sony.Invite("p1");
Is(await Until(() => bot.Now.State == "in"), "joins when invited");
Is(await Until(() => console.Hears), "the console hears the tone");
Is(console.Offers == 1, "one call for one console");
Is(await Until(() => bot.Now.Reached == 1 && bot.Now.Text.Contains("Everyone hears")) && checks["psapp"] == "ok", "the page says so");
await console.HelloAsync(Until, Is);
IReadOnlyList<string>? talks = [];
bot.Talking += who => talks = who;
Is(bot.People is [{ Me: true, Name: "MusicBot" }, { Name: "RS", Platform: "PS5", Hears: true }], "shows who is there");
console.Say(true);
await Task.Delay(1500);
Is(talks!.Count == 0, "nobody is measured while the page is closed");
bot.Watched = true;
Is(await Until(() => talks is ["1001"]), "shows who talks");
console.Say(false);
Is(await Until(() => talks is []), "and when they stop, also while they send silence");

sony.Enter("p1", phone);
await phone.CallAsync();
Is(await Until(() => phone.Hears) && phone.Offers == 0, "a phone that calls first is answered, not called");
phone.HangUp();
await phone.CallAsync();
Is(await Until(() => phone.Hears), "a phone that calls again hears it again");
sony.Exit("p1", phone);
Is(await Until(() => bot.Now is { Members: 2, Reached: 1 }), "lets go of who left");

console.HangUp();
Is(await Until(() => console.Offers >= 2 && console.Hears, 40), "calls the console again when the connection breaks");

// the first key ran out soon after the start

Is(await Until(() => sony.Renewed > 0 && sony.LineRenewed) && bot.Now.State == "in", "renews its key without leaving");

// PlayStation's line breaks and it is put out of the party: comes back by itself
sony.Break("p1");
Is(await Until(() => sony.Joins == 2 && bot.Now.State == "in", 20), "comes back after the line broke");

// someone removes the bot: it stays away until asked
sony.Exit("p1", "42");
Is(await Until(() => bot.Now.State == "waiting"), "notices that it was removed");
await Task.Delay(1500);
Is(sony.Joins == 2 && bot.Now is { State: "waiting", Rooms.Count: 1 }, "doesn't push itself back in");
bot.Join("p1");
Is(await Until(() => bot.Now.State == "in" && sony.Joins == 3), "comes when asked on the page");
bot.Leave();
Is(await Until(() => bot.Now.State == "waiting" && !sony.Has("p1", "42")), "leaves when asked");

bot.Auto = false;
sony.Open("p2", new Member(sony, "1003", "Ali", "PS4"));
sony.Invite("p2");
Is(await Until(() => bot.Now.Rooms.Count == 2) && bot.Now.State == "waiting", "with joining by itself off, it only lists the parties");
bot.Join("p2");
Is(await Until(() => bot.Now is { State: "in", RoomId: "p2" }), "joins the one chosen");
_ = bot.StopAsync();
bot.Start("CABLE Input");
Is(await Until(() => bot.Now.State == "waiting"), "off and on again at once");
bot.Join("p2");
Is(await Until(() => bot.Now is { State: "in", Reached: 1 }), "a PS4 hears it too");
await bot.SignOutAsync();
Is(!bot.SignedIn && !sony.Has("p2", "42") && await Until(() => bot.Now.State == "bad"), "signing out leaves the party");
await bot.SignInAsync("cookie");
bot.Join("p2");
Is(await Until(() => bot.Now is { State: "in", Reached: 1 }), "goes on after signing in again");
await bot.StopAsync();
Is(!sony.Has("p2", "42") && bot.Now.State == "off", "turning it off leaves the party");

// ---- without an invitation: the open party of the player it follows
bot.Auto = true;
sony.Forget();
sony.Open("p3", new Member(sony, "1004", "Sara", "PS5"));
sony.Open("p4", new Member(sony, "1005", "Nour", "PS5"));
sony.Friends("p3", "p4");
bot.Start("CABLE Input");
await Task.Delay(1500);
Is(bot.Now.State == "waiting", "friends' parties are left alone without a name");
bot.Follow = "nour";
Is(await Until(() => bot.Now is { State: "in", RoomId: "p4", Reached: 1 }) && bot.Heard, "joins the open party of the player it follows");
sony.Exit("p4", "42");
Is(await Until(() => bot.Now.State == "waiting"), "removed there too");
await Task.Delay(3000);
Is(bot.Now.State == "waiting", "and stays away");
await bot.StopAsync();

// ---- off, until there's a party
var turned = 0;
bot.Watch(() => true, () => { turned++; bot.Start("CABLE Input"); });
await Task.Delay(3000);
Is(turned == 0, "doesn't turn on unless allowed");
bot.Wake = true;
await Task.Delay(5500);
Is(turned == 0, "the party it was turned off in doesn't turn it on again");
sony.Open("p5", new Member(sony, "1006", "Huda", "PS5"));
sony.Invite("p5");
Is(await Until(() => bot.Now is { State: "in", RoomId: "p5" }) && turned == 1, "a new party does");
await bot.StopAsync();
await bot.SignOutAsync();
Is(!bot.SignedIn, "signs out");
bot.Dispose();
Console.WriteLine(failed == 0 ? "all good" : $"{failed} failed");
return failed == 0 ? 0 : 1;

static PartyBot Make(PartyHosts hosts, TimeSpan pace, out string file)
{
    var folder = Directory.CreateTempSubdirectory("party").FullName;
    var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    file = Path.Combine(folder, "party.json");
    byte[] flip(byte[] b) => [.. b.Select(x => (byte)(x ^ 0x5A))];
    return new PartyBot(http, hosts, new PartySignIn(http, hosts, file, flip, flip), Path.Combine(folder, "options.json"), _ => new Tone(), pace);
}

/// 440 Hz in place of the cable.
sealed class Tone : IPartyMusic
{
    public event Action<byte[]>? Packet;
    private readonly Timer _timer;
    public Tone()
    {
        var encoder = new PartyEncoder();
        var at = 0;
        var pcm = new byte[PartyEncoder.Samples * 2];
        _timer = new Timer(_ =>
        {
            lock (encoder)
            {
                for (var i = 0; i < PartyEncoder.Samples; i++) BitConverter.TryWriteBytes(pcm.AsSpan(i * 2), (short)(12000 * Math.Sin(2 * Math.PI * 440 * at++ / PartyEncoder.Rate)));
                encoder.Add(pcm, p => Packet?.Invoke(p));
            }
        }, null, 0, 40);
    }
    public void Dispose() => _timer.Dispose();
}

/// Someone's console or phone in the party.
sealed class Member(Sony sony, string id, string name, string platform)
{
    public string Id => id; public string Name => name; public string Platform => platform;
    public int Offers;
    private RTCPeerConnection? _line;
    private RTCDataChannel? _control;
    private IOpusDecoder _decoder = OpusCodecFactory.CreateDecoder(PartyEncoder.Rate, 1);
    private readonly PartyApi.Listener _listener = new();
    private int _good, _hellos, _number;

    /// Half a second of 440 Hz.
    public bool Hears => Volatile.Read(ref _good) >= 12;

    private RTCPeerConnection New()
    {
        _good = _hellos = 0;
        _decoder = OpusCodecFactory.CreateDecoder(PartyEncoder.Rate, 1);
        var line = new RTCPeerConnection(new RTCConfiguration { X_UseRtpFeedbackProfile = true });
        line.addTrack(new MediaStreamTrack([new AudioFormat(AudioCodecsEnum.OPUS, 96, 16000, 2)], MediaStreamStatusEnum.SendRecv));
        line.OnRtpPacketReceived += (_, media, p) =>
        {
            if (media != SDPMediaTypesEnum.audio) return;
            var pcm = new short[1920];
            var n = _decoder.Decode(p.Payload, pcm, pcm.Length, false);
            var crossings = 0;
            for (var i = 1; i < n; i++) if (pcm[i - 1] < 0 != pcm[i] < 0) crossings++;
            if (n == PartyEncoder.Samples && crossings is >= 33 and <= 37) Interlocked.Increment(ref _good);      // 35.2 in 40 ms
        };
        line.ondatachannel += Control;
        return _line = line;
    }

    private void Control(RTCDataChannel c)
    {
        _control = c;
        c.onmessage += (_, _, d) => { if (Encoding.UTF8.GetString(d) == "hello") Interlocked.Increment(ref _hellos); };
    }

    public async Task HelloAsync(Func<Func<bool>, int, Task<bool>> until, Action<bool, string> say)
    {
        await until(() => _control?.readyState == RTCDataChannelState.open, 10);
        _control?.send("hello"u8.ToArray());
        say(await until(() => _hellos > 0, 5), "answers the hello a PS5 hangs up without");
    }

    public async Task CallAsync()
    {
        var line = New();
        Control(await line.createDataChannel("control"));
        await PartyVoice.GatherAsync(line, default);
        await line.setLocalDescription(line.createOffer(null));
        Tell("offer", line.localDescription.sdp.ToString(), (++_number).ToString());
    }

    private Timer? _voice;
    private bool _loud;
    /// Talks (a tone), or sends silence like a quiet microphone.
    public void Say(bool loud)
    {
        _loud = loud;
        if (_voice is not null) return;
        var (encoder, at, pcm) = (new PartyEncoder(), 0, new byte[PartyEncoder.Samples * 2]);
        _voice = new Timer(_ =>
        {
            lock (encoder)
            {
                for (var i = 0; i < PartyEncoder.Samples; i++) BitConverter.TryWriteBytes(pcm.AsSpan(i * 2), (short)((_loud ? 6000 : 30) * Math.Sin(2 * Math.PI * 300 * at++ / PartyEncoder.Rate)));
                encoder.Add(pcm, p => { if (_line is { connectionState: RTCPeerConnectionState.connected } l) l.SendAudio(PartyEncoder.Samples, p); });
            }
        }, null, 0, 40);
    }

    public void HangUp() => _line?.Close("gone");

    /// What the bot sent to this member.
    public async Task HearAsync(string payload)
    {
        if (_listener.Hear(payload) is not { } said) return;
        var sdp = said.Message["sdp"]!.ToString();
        var number = said.Message["sdp_sequence_number"]!.ToString();
        if (said.Message["type"]!.ToString() == "answer")
        {
            if (number == _number.ToString()) _line!.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = sdp });
            return;
        }
        Interlocked.Increment(ref Offers);
        var line = New();
        line.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = sdp });
        await PartyVoice.GatherAsync(line, default);
        var answer = line.createAnswer(null);
        await line.setLocalDescription(answer);
        Tell("answer", answer.sdp, number);
    }

    private void Tell(string type, string sdp, string number)
    {
        foreach (var p in PartyApi.Pack(id, 1, Encoding.UTF8.GetBytes(new JsonObject { ["type"] = type, ["sdp"] = sdp, ["sdp_sequence_number"] = number }.ToJsonString())))
            sony.Push("customMessage", new JsonObject { ["customMessage"] = new JsonObject { ["channel"] = "miranda:12", ["payload"] = p } });
    }
}

/// Sony's services, as far as the bot uses them. The bot is account 42.
sealed class Sony : IAsyncDisposable
{
    private readonly HttpListener _http = new();
    private readonly ConcurrentDictionary<string, List<Member>> _parties = new();
    private readonly ConcurrentDictionary<string, bool> _in = new(), _invited = new();
    private WebSocket? _socket;
    private string _key = "";
    private int _keys;
    private string _device = "";
    public string Refresh { get; private set; } = "refresh-key";
    public bool Finished = true, LineRenewed;
    public int Joins, Renewed;
    public PartyHosts Hosts { get; }

    public Sony()
    {
        for (var port = 18200; ; port++)
        {
            try { _http.Prefixes.Clear(); _http.Prefixes.Add($"http://127.0.0.1:{port}/"); _http.Start(); }
            catch (HttpListenerException) when (port < 18250) { continue; }
            var me = $"http://127.0.0.1:{port}";
            Hosts = new PartyHosts(me, me, me, "");
            break;
        }
        _ = Task.Run(async () => { while (_http.IsListening) { try { var c = await _http.GetContextAsync(); _ = Task.Run(() => AnswerAsync(c)); } catch { return; } } });
    }

    public void Open(string party, Member first) => _parties[party] = [first];
    private string[] _friends = [];
    public void Friends(params string[] parties) => _friends = parties;
    public void Forget() { _invited.Clear(); _in.Clear(); }
    public void Invite(string party) { _invited[party] = true; Push("invited", new JsonObject()); }
    public void Enter(string party, Member m) { lock (_parties) _parties[party].Add(m); Push("members:created", new JsonObject { ["sessionId"] = party }); }
    public void Exit(string party, Member m) { lock (_parties) _parties[party].Remove(m); Push("members:deleted", new JsonObject { ["sessionId"] = party }); }
    public void Exit(string party, string _) { _in.TryRemove(party, out var _); Push("members:deleted", new JsonObject { ["sessionId"] = party }); }
    public bool Has(string party, string _) => _in.ContainsKey(party);
    public void Break(string party) { _in.TryRemove(party, out _); _ = _socket?.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, "", default); }

    public void Push(string what, JsonObject data)
    {
        var text = new JsonObject { ["dataType"] = "psn:sessionManager:sys:v2:ps:" + what, ["body"] = new JsonObject { ["data"] = data } }.ToJsonString();
        if (_socket is { State: WebSocketState.Open } s) lock (s) s.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default).Wait();
    }

    private JsonObject Keys()
    {
        var claims = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{{\"account_id\":\"42\",\"n\":{++_keys}}}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        _key = $"h.{claims}.s";
        // the first key lasts 122 s: the bot renews two minutes before the end
        return new JsonObject { ["access_token"] = _key, ["refresh_token"] = Refresh, ["expires_in"] = _keys == 1 ? 124 : 3600, ["refresh_token_expires_in"] = 5000000 };
    }

    private async Task AnswerAsync(HttpListenerContext c)
    {
        var (path, body) = (c.Request.Url!.AbsolutePath, await new StreamReader(c.Request.InputStream).ReadToEndAsync());
        var status = 200;
        JsonNode? say = null;
        if (path == "/authz/v3/oauth/authorize")
        {
            _device = c.Request.QueryString["duid"] ?? "";
            status = 302;
            c.Response.Headers["Location"] = "com.scee.psxandroid.scecompcall://redirect/?" + (Finished && c.Request.Headers["Cookie"] == "npsso=cookie" ? "code=v3.abc&cid=1" : "error=login_required");
        }
        else if (path == "/authz/v3/oauth/token")
        {
            if (body.Contains("grant_type=refresh_token")) Renewed++;
            say = Keys();
        }
        else if (path == "/np/pushNotification")
        {
            var socket = (await c.AcceptWebSocketAsync("np-pushpacket")).WebSocket;
            _socket = socket;
            var b = new byte[8192];
            try
            {
                while (socket.State == WebSocketState.Open)
                {
                    var r = await socket.ReceiveAsync(b, default);
                    if (r.MessageType == WebSocketMessageType.Text && Encoding.UTF8.GetString(b, 0, r.Count).Contains(_key)) LineRenewed = true;
                }
            }
            catch { }
            return;
        }
        else if (c.Request.Headers["Authorization"] != "Bearer " + _key) status = 401;
        else if (path == "/np/serveraddr") say = new JsonObject { ["fqdn"] = c.Request.Url.Authority };
        else if (path.StartsWith("/userProfile/")) say = new JsonObject { ["onlineId"] = "MusicBot" };
        else if (path.EndsWith("/me/partySessionsInvitations")) say = new JsonObject { ["invitations"] = new JsonArray([.. _invited.Keys.Order().Select(p => new JsonObject { ["sessionId"] = p })]) };
        else if (path == "/sessionManager/v2/friends/partySessions") say = new JsonObject { ["v2PartySessions"] = new JsonArray([.. _friends.Select(p => { lock (_parties) return new JsonObject
            { ["sessionId"] = p, ["partyJoinable"] = true, ["friends"] = new JsonArray([.. _parties[p].Select(m => new JsonObject { ["onlineId"] = m.Name })]) }; })]) };
        else if (path.EndsWith("/me/partySessions")) say = new JsonObject { ["v2UserPartySessions"] = new JsonArray([.. _in.Keys.Select(p => new JsonObject { ["sessionId"] = p })]) };
        else if (path == "/sessionManager/v2/partySessions") say = Party(c.Request.Headers["X-PSN-SESSION-MANAGER-SESSION-IDS"]!);
        else if (path.EndsWith("/members")) { Joins++; _in[path.Split('/')[^2]] = true; status = 201; say = new JsonObject(); }
        else if (path.EndsWith("/members/me")) { if (c.Request.HttpMethod == "DELETE") _in.TryRemove(path.Split('/')[^3], out _); status = 204; }
        else if (path.EndsWith("/customMessage"))
        {
            var m = JsonNode.Parse(body)!;
            var to = m["to"]![0]!["accountId"]!.ToString();
            Member? who;
            lock (_parties) who = _parties[path.Split('/')[^2]].FirstOrDefault(x => x.Id == to);
            if (who is not null) _ = who.HearAsync(m["payload"]!.ToString());
            status = 204;
        }
        else status = 404;
        c.Response.StatusCode = status;
        if (say is not null) await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(say.ToJsonString()));
        c.Response.Close();
    }

    private JsonObject Party(string id)
    {
        if (!_parties.TryGetValue(id, out var all)) return new JsonObject { ["v2PartySessions"] = new JsonArray() };
        JsonArray members;
        lock (_parties) members = new JsonArray([.. all.Select(m => new JsonObject { ["accountId"] = m.Id, ["onlineId"] = m.Name, ["platform"] = m.Platform, ["voiceChatActivated"] = true, ["deviceUniqueId"] = "x" })]);
        if (_in.ContainsKey(id)) members.Add(new JsonObject { ["accountId"] = "42", ["onlineId"] = "MusicBot", ["platform"] = "MOBILE_APP", ["voiceChatActivated"] = true, ["deviceUniqueId"] = _device });
        return new JsonObject { ["v2PartySessions"] = new JsonArray(new JsonObject { ["sessionId"] = id, ["owner"] = new JsonObject { ["onlineId"] = all.FirstOrDefault()?.Name }, ["members"] = members }) };
    }

    public async ValueTask DisposeAsync() { _http.Stop(); await Task.CompletedTask; }
}
