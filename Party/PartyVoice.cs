using System.Text;
using System.Text.Json.Nodes;
using Concentus;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace Drop;

/// The bot's voice in one party: a direct connection to every member, or Sony's relay when a member's app asks for it. It only sends:
/// what the members say is never played or kept. Only while the party page is open, Grim measures how loud it is, to show who talks. Everything here is called from one place at a time (PartyBot's loop).
/// From CrossParty (https://github.com/npanu420/CrossParty, MIT, see LICENSE.CrossParty.txt), changed for Grim: music only, members who come
/// back or reconnect, retries, and long parties.
public sealed class PartyVoice : IAsyncDisposable
{
    private const int Opus = 96;
    private static readonly byte[] Hello = "hello"u8.ToArray();
    /// A phone makes the first move itself; if it doesn't, Grim does after this long.
    private static readonly TimeSpan PhoneFirst = TimeSpan.FromSeconds(8), GiveUp = TimeSpan.FromSeconds(25);

    private sealed class Peer(string who, string platform, RTCPeerConnection line, bool asked, int number)
    {
        public readonly string Who = who, Platform = platform;
        public readonly RTCPeerConnection Line = line;
        public readonly bool Asked = asked;                  // Grim made the offer
        public readonly int Number = number;
        public readonly DateTime Since = DateTime.UtcNow;
        public bool Listening;
        public long Talked;                                  // when they last said something, on Environment.TickCount64
        private IOpusDecoder? _ear;
        private readonly short[] _sound = new short[PartyEncoder.Rate * 120 / 1000];
        private int _heard;

        /// Every third packet is enough to see whether someone talks.
        public void Hear(byte[] packet)
        {
            if (packet.Length < 3 || _heard++ % 3 != 0) return;
            try
            {
                _ear ??= OpusCodecFactory.CreateDecoder(PartyEncoder.Rate, 1);
                var n = _ear.Decode(packet, _sound, _sound.Length, false);
                long all = 0;
                for (var i = 0; i < n; i++) all += _sound[i] * _sound[i];
                if (n > 0 && Math.Sqrt((double)all / n) > 350) Talked = Environment.TickCount64;       // about -40 dB: a voice, not a room
            }
            catch (Exception ex) { Log.Quiet(ex); }
        }
        public string Their = "";                            // which of their offers this answers
        public bool Answered;
        public double Lost = -1;                             // part of the sound that doesn't get there, as their app says; -1: it doesn't say
        public bool On => Line.connectionState == RTCPeerConnectionState.connected;
        public bool Over => Line.IsClosed || Line.connectionState is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed or RTCPeerConnectionState.disconnected
            || !On && DateTime.UtcNow - Since > GiveUp;
    }

    private readonly PartyApi _api;
    private readonly PartyHosts _hosts;
    private readonly string _party, _me;
    private readonly IPartyMusic _music;
    private readonly PartyApi.Listener _listener = new();
    private readonly Dictionary<string, Peer> _peers = [];
    private readonly Dictionary<string, (DateTime Next, int Tries)> _wait = [];
    private readonly Dictionary<string, int> _numbers = [];
    private readonly CancellationTokenSource _stop = new();
    private volatile Peer[] _sendTo = [];
    private PartyRelay? _relay;
    private int _told;

    public PartyVoice(PartyApi api, PartyHosts hosts, string party, string me, IPartyMusic music)
    {
        (_api, _hosts, _party, _me, _music) = (api, hosts, party, me, music);
        music.Packet += Send;
    }

    public bool OnRelay => _relay is not null;
    /// How many members the music reaches. On the relay Sony passes it on to everyone there.
    public int Reached => _relay is { } r ? r.Others : _sendTo.Count(p => p.On);

    /// Someone looks at the party page.
    public volatile bool Watched;
    /// Who talks right now. null: on the relay everyone comes as one sound, so nobody can tell.
    public IReadOnlyList<string>? Talking => OnRelay ? null : [.. _sendTo.Where(p => p.On && Environment.TickCount64 - Volatile.Read(ref p.Talked) < 450 && p.Talked > 0).Select(p => p.Who)];
    /// Whether the music reaches this member.
    public bool Reaches(string who) => OnRelay ? Reached > 0 : _sendTo.Any(p => p.Who == who && p.On);

    /// Who gets the music worst, and how much of it is lost on the way. null: nobody's app says.
    public (string Who, double Lost)? Worst
    {
        get
        {
            var all = _peers.Where(p => p.Value.On && p.Value.Lost >= 0).ToList();
            if (all.Count == 0) return null;
            var (who, peer) = all.MaxBy(p => p.Value.Lost);
            return (who, peer.Lost);
        }
    }

    private void Send(byte[] packet)
    {
        if (_relay is { } relay) { relay.Send(packet); return; }
        foreach (var p in _sendTo)
            if (p.On)
                try { p.Line.SendAudio(PartyEncoder.Samples, packet); } catch (Exception ex) { Log.Quiet(ex); }
    }

    /// Connects to who is new, lets go of who left, and tries again where it didn't work.
    public async Task UpdateAsync(IReadOnlyList<PartyMember> members, CancellationToken ct)
    {
        if (_relay is { } relay)
        {
            if (!relay.Over) { await relay.UpdateAsync(ct); return; }
            Log.Info("party", "the relay ended: connecting directly again");
            _relay = null;
            await relay.DisposeAsync();
        }
        var others = members.Where(m => m.Account != _me && m.Account.Length > 0).DistinctBy(m => m.Account).ToDictionary(m => m.Account);
        foreach (var gone in _wait.Keys.Except(others.Keys).ToList()) _wait.Remove(gone);
        foreach (var (who, peer) in _peers.ToList())
        {
            if (others.ContainsKey(who) && !peer.Over) { if (peer.On) _wait.Remove(who); continue; }
            Drop(who);
            if (!others.ContainsKey(who)) continue;
            var tries = _wait.GetValueOrDefault(who).Tries + 1;
            _wait[who] = (DateTime.UtcNow.AddSeconds(Math.Min(60, 3 * tries)), tries);
        }
        foreach (var p in _peers.Values.Where(p => !p.Listening))
        {
            p.Listening = true;
            p.Line.OnRtpPacketReceived += (_, media, said) => { if (Watched && media == SDPMediaTypesEnum.audio) p.Hear(said.Payload); };
            p.Line.OnReceiveReport += (_, _, said) =>
            {
                var about = said.ReceiverReport?.ReceptionReports?.FirstOrDefault() ?? said.SenderReport?.ReceptionReports?.FirstOrDefault();
                if (about is not null) p.Lost = p.Lost < 0 ? about.FractionLost / 256.0 : p.Lost * 0.8 + about.FractionLost / 256.0 * 0.2;      // over about half a minute
            };
        }
        var offers = new List<Task>();
        foreach (var m in others.Values)
        {
            if (_peers.ContainsKey(m.Account) || !m.Voice) continue;
            if (!_wait.TryGetValue(m.Account, out var w))
            {
                var console = m.Platform.StartsWith("PS", StringComparison.OrdinalIgnoreCase) || m.Platform.Length == 0;
                _wait[m.Account] = w = (DateTime.UtcNow + (console ? TimeSpan.Zero : PhoneFirst), 0);
            }
            if (w.Next > DateTime.UtcNow) continue;
            offers.Add(OfferAsync(m.Account, m.Platform.Length == 0 ? "PS5" : m.Platform, ct));
        }
        Refresh();
        await Task.WhenAll(offers);
    }

    private async Task OfferAsync(string who, string platform, CancellationToken ct)
    {
        var number = _numbers[who] = _numbers.GetValueOrDefault(who) + 1;
        var peer = _peers[who] = new Peer(who, platform, Open(true), true, number);
        Refresh();
        try
        {
            await peer.Line.createDataChannel("control").ContinueWith(t => Watch(t.Result, true), ct, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            await GatherAsync(peer.Line, ct);
            await peer.Line.setLocalDescription(peer.Line.createOffer(null));
            await TellAsync(who, platform, "offer", peer.Line.localDescription.sdp.ToString(), number.ToString(), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Quiet(ex); peer.Line.Close("the offer didn't get there"); }
    }

    /// A message on PlayStation's line. True when the members may have changed.
    public async Task<bool> HearAsync(JsonNode push, CancellationToken ct)
    {
        var data = push["body"]?["data"];
        if (data?["sessionId"]?.ToString() is { } id && id != _party) return false;
        if (data?["customMessage"]?["payload"]?.ToString() is not { } payload)
            return (push["dataType"]?.ToString() ?? "").Contains("sessionManager", StringComparison.Ordinal);
        if (_listener.Hear(payload) is not { } said || said.From == _me) return false;
        var kind = said.Message["type"]?.ToString();
        if (said.Kind == 3 && kind == "bridge_fallback") { await ToRelayAsync(ct); return false; }
        if (said.Kind != 1 || _relay is not null || said.Message["sdp"]?.ToString() is not { } sdp) return false;
        var number = said.Message["sdp_sequence_number"]?.ToString() ?? "1";
        if (kind == "answer")
        {
            if (!_peers.TryGetValue(said.From, out var asked) || !asked.Asked || asked.Answered || asked.Line.IsClosed || number != asked.Number.ToString()) return false;
            asked.Answered = true;
            var ok = asked.Line.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = sdp });
            if (ok != SetDescriptionResultEnum.OK) { Log.Warn("party", $"answer refused: {ok}"); asked.Line.Close("answer refused"); }
            return false;
        }
        if (kind == "offer") await AnswerAsync(said, sdp, number, ct);
        return false;
    }

    /// Someone offers a connection: the first time, or again because theirs broke. Theirs always goes before one Grim is still waiting on.
    private async Task AnswerAsync(PartyApi.Said said, string sdp, string number, CancellationToken ct)
    {
        var their = Line(sdp, "a=ice-ufrag:") + Line(sdp, "a=ice-pwd:");
        if (_peers.TryGetValue(said.From, out var old) && old.Their == their && !old.Over) return;          // heard twice
        Drop(said.From);
        var platform = said.Platform switch { 5 => "PS5", 3 => "PS4", _ => "MOBILE_APP" };
        if (int.TryParse(number, out var n)) _numbers[said.From] = Math.Max(n, _numbers.GetValueOrDefault(said.From));
        var peer = _peers[said.From] = new Peer(said.From, platform, Open(false), false, n) { Their = their };
        Refresh();
        try
        {
            var ok = peer.Line.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = sdp });
            if (ok != SetDescriptionResultEnum.OK) throw new PartyException($"offer refused: {ok}");
            await GatherAsync(peer.Line, ct);
            var answer = peer.Line.createAnswer(null);
            await peer.Line.setLocalDescription(answer);
            await TellAsync(said.From, platform, "answer", answer.sdp, number, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn("party", ex.Message); peer.Line.Close("no answer"); }
    }

    private Task TellAsync(string who, string platform, string type, string sdp, string number, CancellationToken ct)
    {
        JsonObject me() => new() { ["account_id"] = _me, ["platform"] = PartyApi.Phone };
        var lines = sdp.Replace("\r\n", "\n").Split('\n').ToList();
        if (!lines.Any(l => l.StartsWith("a=ptime:", StringComparison.Ordinal)))
        {
            var at = lines.FindIndex(l => l.StartsWith("m=audio", StringComparison.Ordinal));
            if (at >= 0) lines.Insert(lines[at + 1].StartsWith("c=", StringComparison.Ordinal) ? at + 2 : at + 1, "a=ptime:40");
        }
        return _api.TellAsync(_party, _me, who, platform, 1, new JsonObject
        {
            ["from"] = me(),
            ["to"] = new JsonObject { ["account_id"] = who, ["platform"] = platform.ToUpperInvariant() switch { "PS5" => 5, "PS4" => 3, _ => (long)PartyApi.Phone } },
            ["users"] = new JsonArray(me()),
            ["medias"] = new JsonArray(new JsonObject
            {
                ["user"] = me(), ["msids"] = new JsonArray("0"),
                ["media_records"] = new JsonArray(new JsonObject { ["media_identifier"] = "voice_chat", ["mid"] = "0" }),
            }),
            ["global_seq_num"] = Interlocked.Increment(ref _told), ["sdp_sequence_number"] = number, ["type"] = type, ["sdp"] = string.Join("\r\n", lines),
        }, ct);
    }

    private RTCPeerConnection Open(bool asking)
    {
        var line = new RTCPeerConnection(new RTCConfiguration
        {
            X_UseRtpFeedbackProfile = true,
            iceServers = _hosts.Stun.Length == 0 ? [] : [new RTCIceServer { urls = _hosts.Stun }],
        });
        line.addTrack(new MediaStreamTrack([new AudioFormat(AudioCodecsEnum.OPUS, Opus, PartyEncoder.Rate, 2, "minptime=10;stereo=0;useinbandfec=1")], MediaStreamStatusEnum.SendRecv));
        if (!asking) line.ondatachannel += c => Watch(c, false);
        return line;
    }

    /// The apps greet each other on a channel named "control". Without it a PS5 hangs up at once.
    private void Watch(RTCDataChannel channel, bool asked)
    {
        if (channel.label != "control") return;
        void Say() { try { if (channel.readyState == RTCDataChannelState.open) channel.send(Hello); } catch (Exception ex) { Log.Quiet(ex); } }
        if (asked) { channel.onmessage += (_, _, data) => { if (data.AsSpan().SequenceEqual(Hello)) Say(); }; return; }
        var begun = 0;
        async void Greet()
        {
            if (Interlocked.Exchange(ref begun, 1) != 0) return;
            try { while (channel.readyState == RTCDataChannelState.open) { Say(); await Task.Delay(3000, _stop.Token); } }
            catch (Exception ex) { Log.Quiet(ex); }
        }
        channel.onopen += Greet;
        if (channel.readyState == RTCDataChannelState.open) Greet();
    }

    internal static async Task GatherAsync(RTCPeerConnection line, CancellationToken ct)
    {
        for (var i = 0; i < 40 && line.iceGatheringState != RTCIceGatheringState.complete; i++) await Task.Delay(100, ct);
    }

    private async Task ToRelayAsync(CancellationToken ct)
    {
        if (_relay is not null) return;
        Log.Info("party", "a member can't be reached directly: moving to Sony's relay");
        try { _relay = await PartyRelay.JoinAsync(_api, _party, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn("party", $"the relay didn't work: {ex.Message}"); return; }
        foreach (var who in _peers.Keys.ToList()) Drop(who);
    }

    private void Drop(string who)
    {
        if (!_peers.Remove(who, out var peer)) return;
        Refresh();
        try { peer.Line.Close("done"); } catch (Exception ex) { Log.Quiet(ex); }
    }

    private void Refresh() => _sendTo = [.. _peers.Values];

    private static string Line(string sdp, string start) => sdp.Split('\n').FirstOrDefault(l => l.StartsWith(start, StringComparison.Ordinal))?.Trim() ?? "";

    public async ValueTask DisposeAsync()
    {
        _music.Packet -= Send;
        _stop.Cancel();
        foreach (var who in _peers.Keys.ToList()) Drop(who);
        if (_relay is { } relay) await relay.DisposeAsync();
    }
}
