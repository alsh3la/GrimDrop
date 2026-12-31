using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Drop;

/// The line on which PlayStation tells the app what happens in its party, and passes on members' messages.
/// From CrossParty (https://github.com/npanu420/CrossParty, MIT, see LICENSE.CrossParty.txt), changed for Grim.
public sealed class PartyPush : IAsyncDisposable
{
    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _stop = new();
    private Task _reading = Task.CompletedTask;
    private string _key = "";

    public bool Open => _socket.State == WebSocketState.Open && !_reading.IsCompleted;

    /// What comes in goes to `into`.
    public static async Task<PartyPush> OpenAsync(HttpClient http, PartyHosts hosts, string key, ChannelWriter<JsonNode> into, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{hosts.Push}/np/serveraddr?version=3.0&fields=keepAliveStatus&keepAliveStatusType=3");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        foreach (var (n, v) in App) req.Headers.TryAddWithoutValidation(n, v);
        using var res = await http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new PartyException($"PlayStation's messages can't be reached ({(int)res.StatusCode}).", (int)res.StatusCode == 401, (int)res.StatusCode);
        var info = JsonNode.Parse(text)!;

        var push = new PartyPush { _key = key };
        try
        {
            var o = push._socket.Options;
            o.AddSubProtocol("np-pushpacket");
            o.SetRequestHeader("Authorization", "Bearer " + key);
            o.SetRequestHeader("X-PSN-PROTOCOL-VERSION", "3.0");
            o.SetRequestHeader("X-PSN-RECONNECTION", "false");
            o.SetRequestHeader("X-PSN-KEEP-ALIVE-STATUS-TYPE", "3");
            o.SetRequestHeader("X-PSN-OS-VER", "14");
            foreach (var (n, v) in App) o.SetRequestHeader(n, v);
            o.KeepAliveInterval = TimeSpan.FromMilliseconds(info["keepAliveStatus"]?["clientKeepAliveInterval"]?.GetValue<int>() ?? 10000);
            var scheme = hosts.Push.StartsWith("http:", StringComparison.Ordinal) ? "ws" : "wss";
            await push._socket.ConnectAsync(new Uri($"{scheme}://{info["fqdn"]}/np/pushNotification"), ct);
        }
        catch { push._socket.Dispose(); throw; }
        push._reading = Task.Run(() => push.ReadAsync(into), CancellationToken.None);
        return push;
    }

    private static readonly (string, string)[] App = [("X-PSN-APP-TYPE", "MOBILE_APP.PSAPP"), ("X-PSN-APP-VER", "26.11.1")];

    /// The line was opened with a key that ends within the hour: gives it the new one.
    public async Task RenewAsync(string key, string account, CancellationToken ct)
    {
        if (key == _key) return;
        await _socket.SendAsync(Encoding.UTF8.GetBytes(new JsonObject
        {
            ["version"] = "3.0", ["method"] = 1003, ["tranId"] = Guid.NewGuid().ToString(), ["accountId"] = long.Parse(account), ["status"] = "active",
            ["auth"] = new JsonObject { ["accessToken"] = key },
        }.ToJsonString()), WebSocketMessageType.Text, true, ct);
        _key = key;
    }

    private async Task ReadAsync(ChannelWriter<JsonNode> into)
    {
        var part = new byte[16 * 1024];
        try
        {
            while (true)
            {
                using var all = new MemoryStream();
                WebSocketReceiveResult r;
                do
                {
                    r = await _socket.ReceiveAsync(part, _stop.Token);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    all.Write(part, 0, r.Count);
                } while (!r.EndOfMessage);
                try { if (JsonNode.Parse(all.ToArray()) is { } n) into.TryWrite(n); } catch (JsonException ex) { Log.Quiet(ex); }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException) { Log.Quiet(ex); }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        await _reading;
        _socket.Dispose();
        _stop.Dispose();
    }
}
