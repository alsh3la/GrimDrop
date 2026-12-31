using System.Reflection;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using SIPSorcery.Net;
using SIPSorcery.Net.SharpSRTP.DTLSSRTP;
using SIPSorceryMedia.Abstractions;

namespace Drop;

/// Sony's relay (it behaves like a Jitsi bridge): the music goes there once and Sony passes it on.
/// From CrossParty (https://github.com/npanu420/CrossParty, MIT, see LICENSE.CrossParty.txt), changed for Grim.
public sealed class PartyRelay : IAsyncDisposable
{
    private const int Opus = 111;
    private readonly PartyApi _api;
    private readonly string _party;
    private readonly (string Id, string Token) _where;
    private readonly RelayPeer _me;
    private readonly RTCPeerConnection _line;
    private readonly DateTime _since = DateTime.UtcNow;
    private DateTime _looked = DateTime.UtcNow;
    private bool _mixed;
    private int _count = 1;

    private PartyRelay(PartyApi api, string party, (string, string) where, RelayPeer me)
    {
        (_api, _party, _where, _me) = (api, party, where, me);
        // The relay wants an ECDSA certificate from us but has an RSA one itself; see Certificates below.
        _line = new RTCPeerConnection(new RTCConfiguration { X_UseRsaForDtlsCertificate = true, X_UseRtpFeedbackProfile = true });
        if (!Certificates.UseEcdsa(_line)) Log.Warn("party", "the relay's certificate couldn't be set");
        _line.addTrack(new MediaStreamTrack([Format], MediaStreamStatusEnum.SendOnly));
    }

    private static AudioFormat Format => new(AudioCodecsEnum.OPUS, Opus, PartyEncoder.Rate, 2, "minptime=10;stereo=0;useinbandfec=1");

    public bool Over => _line.IsClosed || _line.connectionState is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed
        || _line.connectionState != RTCPeerConnectionState.connected && DateTime.UtcNow - _since > TimeSpan.FromSeconds(30);
    public int Others => _line.connectionState == RTCPeerConnectionState.connected ? Math.Max(0, _count - 1) : 0;

    public static async Task<PartyRelay> JoinAsync(PartyApi api, string party, CancellationToken ct)
    {
        var where = await api.RelayAsync(party, ct);
        var relay = new PartyRelay(api, party, where, await api.RelayJoinAsync(where, ct));
        try
        {
            await relay._line.createDataChannel("bridge");
            await relay.AgreeAsync(relay._me.Sdp, ct);
            // tells the members which of the relay's voices is the bot
            await api.ChangeMeAsync(party, "customData4", PartyApi.Data4($"{where.Id}\n{relay._me.Id}"), ct);
            return relay;
        }
        catch { await relay.DisposeAsync(); throw; }
    }

    public void Send(byte[] packet)
    {
        if (_line.connectionState != RTCPeerConnectionState.connected) return;
        try { _line.SendAudio(PartyEncoder.Samples, packet); } catch (Exception ex) { Log.Quiet(ex); }
    }

    /// Someone came to the relay or left it: agrees again.
    public async Task UpdateAsync(CancellationToken ct)
    {
        if (DateTime.UtcNow - _looked < TimeSpan.FromSeconds(4)) return;
        _looked = DateTime.UtcNow;
        try
        {
            var n = await _api.RelayCountAsync(_where, ct);
            if (n == _count) return;
            await AgreeAsync((await _api.RelayOfferAsync(_where, _me.Id, ct)).Sdp, ct);
            _count = n;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Quiet(ex); }
    }

    private async Task AgreeAsync(string sdp, CancellationToken ct)
    {
        var lines = sdp.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Straight).ToList();
        for (var have = _line.AudioStreamList.Count; have < lines.Count(l => l.StartsWith("m=audio", StringComparison.Ordinal)); have++)
            _line.addTrack(new MediaStreamTrack([Format], MediaStreamStatusEnum.RecvOnly));
        var ok = _line.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = string.Join("\r\n", lines) + "\r\n" });
        if (ok != SetDescriptionResultEnum.OK) throw new PartyException($"Sony's relay couldn't be used ({ok}).");
        if (!_mixed && !(_mixed = Certificates.OfferBoth(_line))) Log.Warn("party", "the relay's ciphers couldn't be set");
        var answer = _line.createAnswer(null);
        await _line.setLocalDescription(answer);
        await _api.RelayAnswerAsync(_where, _me.Id, answer.sdp, ct);
    }

    /// The relay writes "c=IN 1.2.3.4 IP4", the wrong way round.
    internal static string Straight(string line) =>
        line.StartsWith("c=IN ", StringComparison.Ordinal) && line.Split(' ') is [_, var address, "IP4" or "IP6"] and var p ? $"c=IN {p[2]} {address}" : line;

    public async ValueTask DisposeAsync()
    {
        try { _line.Close("done"); } catch (Exception ex) { Log.Quiet(ex); }
        using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            await _api.ChangeMeAsync(_party, "customData4", PartyApi.Data4(), soon.Token);
            await _api.RelayLeaveAsync(_where, _me.Id, soon.Token);
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    /// SIPSorcery has no settings for what the relay needs, so this reaches into it. The version in Drop.csproj is fixed for that reason.
    internal static class Certificates
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic, Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        public static bool UseEcdsa(RTCPeerConnection line)
        {
            var t = typeof(RTCPeerConnection);
            var crypto = t.GetField("_crypto", Hidden)?.GetValue(line);
            var utils = t.Assembly.GetType("SIPSorcery.Net.DtlsUtils")?.GetMethods(Static);
            var create = utils?.FirstOrDefault(m => m.Name == "CreateSelfSignedTlsCert" && m.GetParameters().Length == 2);
            var print = utils?.FirstOrDefault(m => m.Name == "Fingerprint" && m.GetParameters() is [{ ParameterType.Name: "Certificate" }]);
            if (crypto is null || create is null || print is null) return false;
            var pair = create.Invoke(null, [crypto, false])!;
            var cert = pair.GetType().GetField("Item1")!.GetValue(pair);
            t.GetField("_dtlsCertificate", Hidden)!.SetValue(line, cert);
            t.GetField("_dtlsPrivateKey", Hidden)!.SetValue(line, pair.GetType().GetField("Item2")!.GetValue(pair));
            t.GetProperty("DtlsCertificateFingerprint")!.SetValue(line, print.Invoke(null, [cert]));
            return true;
        }

        /// After setRemoteDescription, before the connection is made.
        public static bool OfferBoth(RTCPeerConnection line)
        {
            var t = typeof(RTCPeerConnection);
            var handle = t.GetField("_dtlsHandle", Hidden)?.GetValue(line);
            var field = handle?.GetType().GetField("_connection", Hidden);
            if (handle is null || field?.GetValue(handle) is not DtlsSrtpClient || t.GetField("_crypto", Hidden)?.GetValue(line) is not TlsCrypto crypto
                || t.GetField("_dtlsCertificate", Hidden)?.GetValue(line) is not Certificate cert
                || t.GetField("_dtlsPrivateKey", Hidden)?.GetValue(line) is not AsymmetricKeyParameter key) return false;
            var client = new Client(crypto, cert, key) { ForceUseExtendedMasterSecret = true };
            field.SetValue(handle, client);
            foreach (var (what, by) in new[] { ("OnSessionStarted", "DtlsSrtpTransport_OnSessionStarted"), ("OnAlert", "DtlsSrtpTransport_OnAlert") })
            {
                var e = client.GetType().GetEvent(what, BindingFlags.Instance | BindingFlags.Public);
                var handler = handle.GetType().GetMethod(by, Hidden);
                if (e is null || handler is null) return false;
                e.AddEventHandler(client, Delegate.CreateDelegate(e.EventHandlerType!, handle, handler));
            }
            return true;
        }

        private sealed class Client(TlsCrypto crypto, Certificate cert, AsymmetricKeyParameter key) : DtlsSrtpClient(crypto, cert, key, 3 /* ECDSA */, 4 /* SHA-256 */)
        {
            protected override int[] GetSupportedCipherSuites() =>
            [
                CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256, CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,
                CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384, CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
                CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA256, CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA256,
                CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA, CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA,
            ];
        }
    }
}
