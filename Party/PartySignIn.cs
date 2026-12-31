using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Drop;

/// A message for the person. `SignedOut`: Sony no longer accepts the saved sign-in.
public sealed class PartyException(string message, bool signedOut = false, int status = 0) : Exception(message)
{
    public bool SignedOut => signedOut;
    public int Status => status;
}

/// Where Sony's services are. The tests put a stand-in here.
public sealed record PartyHosts(string Account, string Api, string Push, string Stun)
{
    public static readonly PartyHosts Sony = new("https://ca.account.sony.com/api", "https://m.np.playstation.com/api",
        "https://mobile-pushcl.np.communication.playstation.net", "stun:stn.np.community.playstation.net:3478");
}

/// The bot's PlayStation account: signs in the way the PlayStation App does and keeps the keys, locked by Windows, in party.json.
/// The password is only ever typed on Sony's own page (PartySignInWindow.cs).
/// From CrossParty (https://github.com/npanu420/CrossParty, MIT, see LICENSE.CrossParty.txt), changed for Grim.
public sealed class PartySignIn
{
    // The PlayStation App's own public values, the same in every open source client.
    private const string ClientId = "09515159-7237-4370-9b40-3806e67c0891", ClientSecret = "ucPjka5tntB2KqsP";
    private const string Redirect = "com.scee.psxandroid.scecompcall://redirect", Scope = "psn:mobile.v2.core psn:clientapp";

    private sealed class Saved
    {
        public string Device { get; set; } = "";
        public string Access { get; set; } = "";
        public string Refresh { get; set; } = "";
        public DateTimeOffset AccessEnds { get; set; }
        public DateTimeOffset RefreshEnds { get; set; }
        public string Name { get; set; } = "";
    }

    private readonly HttpClient _http;
    private readonly string _file, _url;
    private readonly Func<byte[], byte[]> _lock, _unlock;
    private readonly SemaphoreSlim _turn = new(1);
    private Saved _saved;

    /// `http` must not follow redirects: the answer is in one.
    public PartySignIn(HttpClient http, PartyHosts hosts, string file, Func<byte[], byte[]> @lock, Func<byte[], byte[]> unlock)
    {
        (_http, _url, _file, _lock, _unlock) = (http, hosts.Account + "/authz/v3/oauth", file, @lock, unlock);
        _saved = Load();
        if (_saved.Device.Length == 0) _saved.Device = NewDevice();
    }

    public bool SignedIn => _saved.Refresh.Length > 0 && _saved.RefreshEnds > DateTimeOffset.UtcNow;
    public string Name => _saved.Name;
    public string Device => _saved.Device;
    public string AccountId => AccountOf(_saved.Access) ?? "";

    /// `npsso`: the cookie Sony's page sets once someone has signed in there.
    public async Task SignInAsync(string npsso, CancellationToken ct = default)
    {
        await _turn.WaitAsync(ct);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{_url}/authorize?access_type=offline&client_id={ClientId}&response_type=code"
                + $"&scope={Uri.EscapeDataString(Scope)}&redirect_uri={Uri.EscapeDataString(Redirect)}&duid={_saved.Device}&device_type=ANDROID_APP");
            req.Headers.TryAddWithoutValidation("Cookie", $"npsso={npsso}");
            using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (res.StatusCode == HttpStatusCode.TooManyRequests) throw new PartyException("Sony says there were too many sign-ins. Wait 15 minutes.", status: 429);
            var code = (res.Headers.Location?.OriginalString ?? "").Split('?', 2).Last().Split('&').FirstOrDefault(p => p.StartsWith("code=", StringComparison.Ordinal));
            if (code is null) throw new PartyException("Sony hasn't finished the sign-in yet.", signedOut: true);
            await AskAsync(new() { ["code"] = Uri.UnescapeDataString(code[5..]), ["redirect_uri"] = Redirect, ["grant_type"] = "authorization_code", ["token_format"] = "jwt" }, ct);
        }
        finally { _turn.Release(); }
    }

    /// A key that works for at least two more minutes.
    public async Task<string> KeyAsync(CancellationToken ct = default)
    {
        await _turn.WaitAsync(ct);
        try
        {
            if (!SignedIn) throw new PartyException("Sign in to the bot's PlayStation account first.", signedOut: true);
            if (_saved.AccessEnds < DateTimeOffset.UtcNow.AddMinutes(2))
                await AskAsync(new() { ["refresh_token"] = _saved.Refresh, ["grant_type"] = "refresh_token", ["token_format"] = "jwt", ["scope"] = Scope }, ct);
            return _saved.Access;
        }
        finally { _turn.Release(); }
    }

    public void SetName(string name) { _saved.Name = name; Save(); }

    /// The made-up device stays, so signing in again isn't one more device for Sony.
    public void SignOut() { _saved = new Saved { Device = _saved.Device }; Save(); }

    private async Task AskAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_url}/token") { Content = new FormUrlEncodedContent(form) };
        req.Headers.TryAddWithoutValidation("Authorization", "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes($"{ClientId}:{ClientSecret}")));
        using var res = await _http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (res.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            if (form["grant_type"] == "refresh_token") SignOut();
            throw new PartyException("Sony didn't accept the sign-in. Sign in again.", signedOut: true, (int)res.StatusCode);
        }
        if (!res.IsSuccessStatusCode) throw new PartyException($"Sony's sign-in isn't answering ({(int)res.StatusCode}).", status: (int)res.StatusCode);
        var r = JsonNode.Parse(text)!;
        _saved.Access = r["access_token"]!.ToString();
        _saved.Refresh = r["refresh_token"]?.ToString() ?? _saved.Refresh;
        _saved.AccessEnds = DateTimeOffset.UtcNow.AddSeconds(r["expires_in"]?.GetValue<double>() ?? 3600);
        if (r["refresh_token_expires_in"]?.GetValue<double>() is { } ends) _saved.RefreshEnds = DateTimeOffset.UtcNow.AddSeconds(ends);
        else if (_saved.RefreshEnds < DateTimeOffset.UtcNow) _saved.RefreshEnds = DateTimeOffset.UtcNow.AddDays(30);
        Save();
    }

    private Saved Load()
    {
        try { return File.Exists(_file) ? JsonSerializer.Deserialize<Saved>(_unlock(File.ReadAllBytes(_file))) ?? new() : new(); }
        catch (Exception ex) { Log.Quiet(ex); return new(); }
    }

    private void Save()
    {
        try { File.WriteAllBytes(_file, _lock(JsonSerializer.SerializeToUtf8Bytes(_saved))); }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    private static string? AccountOf(string key)
    {
        var parts = key.Split('.');
        if (parts.Length != 3) return null;
        try
        {
            var b = parts[1].Replace('-', '+').Replace('_', '/');
            return JsonNode.Parse(Convert.FromBase64String(b.PadRight(b.Length + (4 - b.Length % 4) % 4, '=')))?["account_id"]?.ToString();
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { return null; }
    }

    /// Sony wants a device number of this shape; its own part (8 bytes) is random, never a real phone's.
    private static string NewDevice()
    {
        const string shape = "00000007000801a80000000000000000000000000000003a2020202020486f6e6f723a20204f58462d414e303000000000000000000000000000000000";
        return shape[..30] + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant() + shape[46..];
    }
}
