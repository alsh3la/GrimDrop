using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Drop;

/// Signing in at Google in the browser. The account service talks to Google (Account\cloud\src\worker.js); the browser then brings a ticket
/// back to this PC. It's only good together with `Secret`, which never leaves Grim until then.
public sealed record GoogleTicket(string Ticket, string Secret)
{
    /// `open` opens the browser. Waits until the person is done there, or 5 minutes. `drive` asks to read Google Drive instead of who it is.
    public static async Task<GoogleTicket> AskAsync(string address, Action<string> open, CancellationToken ct, bool drive = false)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(TimeSpan.FromMinutes(5));
        var secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var check = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            open($"{address}/v1/google/start?port={((IPEndPoint)listener.LocalEndpoint).Port}&check={check}{(drive ? "&for=drive" : "")}");
            while (true)
            {
                using var browser = await listener.AcceptTcpClientAsync(stop.Token);
                Dictionary<string, string> said;
                try { said = await AnswerAsync(browser, stop.Token); }
                catch (Exception ex) when (ex is IOException or TimeoutException) { Log.Quiet(ex); continue; }
                if (said.GetValueOrDefault("ticket") is { Length: > 0 } ticket) return new(ticket, secret);
                if (said.GetValueOrDefault("error") is { } error)
                    throw new AccountException(error == "cancelled" ? "Google sign-in was cancelled." : "Google didn't accept the sign-in. Check the client ID and secret with deploy.bat -Google.");
                // Anything else a browser asks for, such as an icon.
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AccountException("Google sign-in took too long. Try again."); }
        finally { listener.Stop(); }
    }

    /// Reads what the browser brings, and tells the person to go back.
    private static async Task<Dictionary<string, string>> AnswerAsync(TcpClient browser, CancellationToken ct)
    {
        await using var stream = browser.GetStream();
        var buffer = new byte[16384];
        var length = 0;
        while (length < buffer.Length && !Encoding.ASCII.GetString(buffer, 0, length).Contains("\r\n\r\n"))
        {
            // A browser may open a connection and never use it.
            var read = await stream.ReadAsync(buffer.AsMemory(length), ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), ct);
            if (read == 0) break;
            length += read;
        }
        var said = new Dictionary<string, string>();
        var line = Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n")[0].Split(' ');
        if (line is ["GET", var target, ..] && target.StartsWith("/?"))
            foreach (var pair in target[2..].Split('&'))
                if (pair.Split('=', 2) is [var key, var value]) said[key] = Uri.UnescapeDataString(value);
        var (status, title) = said.ContainsKey("ticket") ? ("200 OK", "Go back to Grim") : said.ContainsKey("error") ? ("200 OK", "Google sign-in didn't work") : ("404 Not Found", "Nothing here");
        var page = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=utf-8><title>Grim</title><body style=\"background:#121118;color:#eee;font:18px system-ui;display:grid;place-items:center;height:90vh;text-align:center\"><div><h1>{title}</h1><p>You can close this tab.</p></div>");
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {page.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n"), ct);
        await stream.WriteAsync(page, ct);
        await stream.FlushAsync(ct);
        return said;
    }
}
