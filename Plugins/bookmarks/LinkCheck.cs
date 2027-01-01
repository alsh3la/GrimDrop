using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json.Nodes;

namespace Drop;

/// Asks every site whether its page is still there. A link is only called dead when the site says so, or is gone, twice. Everything else that isn't an answer is "not sure":
/// many sites turn away programs, or are down for a day.
public sealed class LinkCheck : IDisposable
{
    public sealed record Result(string State, string? Why = null, string? Moved = null);

    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _sites = new();

    /// For tests: shorter waits, and another place for what is asked besides the sites.
    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(4);
    public string Online { get; init; } = "http://www.msftconnecttest.com/connecttest.txt";
    public string Archive { get; init; } = "https://archive.org/wayback/available?url=";

    public LinkCheck(HttpMessageHandler? handler = null)
    {
        _http = new(handler ?? Internet.Handler(redirects: 0)) { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/150.0.0.0 Safari/537.36");
        _http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,*/*;q=0.8");
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en,ar;q=0.8");
    }

    public async Task<bool> OnlineAsync(CancellationToken ct)
    {
        try { using var a = await _http.GetAsync(Online, HttpCompletionOption.ResponseHeadersRead, ct); return true; }
        catch (Exception) when (!ct.IsCancellationRequested) { return false; }
    }

    public async Task<Result> LookAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return new("skipped", "Not a web page");
        if (Local(u)) return new("skipped", "In your own network");
        // Two at a time from one site, so it isn't bothered.
        var site = _sites.GetOrAdd(u.Host, _ => new(2));
        await site.WaitAsync(ct);
        try
        {
            var first = await OnceAsync(u, ct);
            if (first.State is "ok" or "moved" or "skipped") return first;
            await Task.Delay(Pause, ct);
            var second = await OnceAsync(u, ct);
            if (second.State is "ok" or "moved") return second;
            return first.State == "dead" && second.State == "dead" ? second : first.State == "dead" ? second : first;
        }
        finally { site.Release(); }
    }

    private async Task<Result> OnceAsync(Uri start, CancellationToken ct)
    {
        var (at, lasting) = (start, true);
        try
        {
            for (var hop = 0; hop < 10; hop++)
            {
                using var a = await _http.GetAsync(at, HttpCompletionOption.ResponseHeadersRead, ct);
                var code = (int)a.StatusCode;
                if (code is 301 or 302 or 303 or 307 or 308 && a.Headers.Location is { } to)
                {
                    var next = to.IsAbsoluteUri ? to : new Uri(at, to);
                    if (next.Scheme is not ("http" or "https")) return new("unsure", "Leads to an app");
                    if (next.Fragment.Length == 0 && at.Fragment.Length > 0) next = new Uri(next, next.PathAndQuery + at.Fragment);
                    lasting &= code is 301 or 308;
                    at = next;
                    continue;
                }
                return code switch
                {
                    >= 200 and < 300 => Arrived(start, at, lasting),
                    404 or 410 => new("dead", at.Host == start.Host || Tidy.Same(at.AbsoluteUri) == Tidy.Same(start.AbsoluteUri) ? "The page is gone" : $"Leads to {at.Host}, where the page is gone"),
                    401 or 403 or 405 or 406 or 418 or 429 or 451 or 999 => new("unsure", "The site doesn't let programs look"),
                    >= 500 => new("unsure", "The site has a problem now"),
                    _ => new("unsure", $"The site answered {code}"),
                };
            }
            return new("unsure", "Leads around in a circle");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new("unsure", "No answer in time"); }
        catch (HttpRequestException ex)
        {
            if (ex.InnerException is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData } || ex.HttpRequestError == HttpRequestError.NameResolutionError && ex.InnerException is not SocketException { SocketErrorCode: SocketError.TryAgain })
                return new("dead", $"{at.Host} doesn't exist any more");
            if (ex.Message == Internet.NotOutside) return new("skipped", "In your own network");
            if (ex.InnerException is AuthenticationException) return new("unsure", "Its security certificate is broken");
            return new("unsure", "The site couldn't be reached");
        }
        catch (Exception ex) when (ex is IOException or UriFormatException or InvalidOperationException) { return new("unsure", "The site couldn't be reached"); }
    }

    private static Result Arrived(Uri start, Uri at, bool lasting)
    {
        if (Tidy.Same(start.AbsoluteUri) == Tidy.Same(at.AbsoluteUri)) return new("ok", Moved: start.Scheme == "http" && at.Scheme == "https" && lasting ? at.AbsoluteUri : null);
        // A page that now leads to the front of the site, or to signing in, is most often gone or private.
        if (at.AbsolutePath == "/" && at.Query.Length == 0 && start.AbsolutePath != "/") return new("unsure", $"Leads to the front page of {at.Host} now");
        if (at.AbsolutePath.Contains("login", StringComparison.OrdinalIgnoreCase) || at.AbsolutePath.Contains("signin", StringComparison.OrdinalIgnoreCase) || at.Host.StartsWith("accounts.")) return new("ok", "Needs you to sign in");
        return lasting ? new("moved", $"Has a new address at {at.Host}", at.AbsoluteUri) : new("ok");
    }

    /// The newest copy the Internet Archive has. Free, and without an account.
    public async Task<string?> SavedAsync(string url, CancellationToken ct)
    {
        try
        {
            using var a = await _http.GetAsync(Archive + Uri.EscapeDataString(url), ct);
            if (!a.IsSuccessStatusCode) return null;
            var near = JsonNode.Parse(await a.Content.ReadAsStringAsync(ct))?["archived_snapshots"]?["closest"];
            return near?["available"]?.GetValue<bool>() == true && near["status"]?.ToString() == "200" && near["url"]?.ToString() is { } at && Uri.TryCreate(at, UriKind.Absolute, out var u) && u.Host == "web.archive.org"
                ? "https" + at[at.IndexOf(':')..] : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { Log.Quiet(ex); return null; }
    }

    private static bool Local(Uri u) => u.IsLoopback || (!u.Host.Contains('.') && u.HostNameType == UriHostNameType.Dns) || u.Host.EndsWith(".local") || u.Host.EndsWith(".lan") || u.Host.EndsWith(".home.arpa")
        || (IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip) && !Internet.IsPublic(ip));

    public void Dispose() => _http.Dispose();
}
