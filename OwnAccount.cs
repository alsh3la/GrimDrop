using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Drop;

/// A message for the person, from signing in or making an account.
public sealed class AccountException(string message) : Exception(message);

/// RS's own account service (Account\cloud), one login for all of RS's apps. Grim keeps its setup there.
/// The password never leaves this PC and the service can't read the setup: Account\README.md says how, for the other apps.
public sealed class OwnAccount : ISetupStore
{
    private const string App = "grim", Data = "data/setup";
    public const int ShortestPassword = 10;
    private const int Rounds = 600_000;

    private readonly HttpClient _http;
    private readonly string _file;
    private readonly Func<byte[], byte[]> _lock;
    private Saved? _saved;

    private sealed record Saved(string Address, string Name, string Token, byte[] Key);

    /// `locks` and `unlocks` protect the sign-in on disk (Windows' DPAPI in the app).
    public OwnAccount(HttpClient http, string file, Func<byte[], byte[]> locks, Func<byte[], byte[]> unlocks)
    {
        (_http, _file, _lock) = (http, file, locks);
        try { if (File.Exists(file)) _saved = JsonSerializer.Deserialize<Saved>(unlocks(File.ReadAllBytes(file))); }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    public string? Name => _saved?.Name;
    public string? Address => _saved?.Address;
    public bool SignedIn => _saved is not null;

    // MARK: The account

    /// Makes the one account of the service. `code` is the setup code deploy.bat showed.
    public async Task CreateAsync(string address, string name, string password, string code, string device, CancellationToken ct)
    {
        (address, name) = (CleanAddress(address), CleanName(name));
        if (password.Length < ShortestPassword) throw new AccountException($"The password needs at least {ShortestPassword} characters.");
        var salt = RandomNumberGenerator.GetBytes(16);
        var (sign, seal) = await KeysAsync(password, salt);
        var vault = Seal(seal, RandomNumberGenerator.GetBytes(32), "vault");
        using (await AskAsync(address, "signup", new JsonObject
        {
            ["setup"] = code.Trim(), ["name"] = name, ["salt"] = Convert.ToBase64String(salt), ["key"] = Convert.ToHexStringLower(sign), ["vault"] = Convert.ToBase64String(vault),
        }, ct)) { }
        await SignInAsync(address, name, password, device, ct);
    }

    public async Task SignInAsync(string address, string name, string password, string device, CancellationToken ct)
    {
        (address, name) = (CleanAddress(address), CleanName(name));
        if (password == "") throw new AccountException("Type your password.");
        string salt;
        using (var answer = await AskAsync(address, "salt", new JsonObject { ["name"] = name }, ct)) salt = await TextAsync(answer, "salt", ct);
        var (sign, seal) = await KeysAsync(password, Convert.FromBase64String(salt));
        using var login = await AskAsync(address, "login",
            new JsonObject { ["name"] = name, ["key"] = Convert.ToHexStringLower(sign), ["app"] = App, ["device"] = device.Length > 100 ? device[..100] : device }, ct);
        var body = await JsonAsync(login, ct);
        var token = SetupBackup.Text(body, "token") ?? throw NotOurs();
        // The account's key opens every app's data; Grim keeps only its own.
        var key = Derive(Open(seal, Convert.FromBase64String(SetupBackup.Text(body, "vault") ?? throw NotOurs()), "vault"), $"app:{App}");
        var saved = new Saved(address, name, token, key);
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        await File.WriteAllBytesAsync(_file, _lock(JsonSerializer.SerializeToUtf8Bytes(saved)), ct);
        _saved = saved;
        Log.Info("sync", "Signed in");
    }

    /// Forgets the sign-in here, and at the service when it can be reached.
    public async Task SignOutAsync()
    {
        if (_saved is not { } was) return;
        Forget();
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var ask = new HttpRequestMessage(HttpMethod.Post, $"{was.Address}/v1/logout");
            ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", was.Token);
            using var answer = await _http.SendAsync(ask, stop.Token);
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    private void Forget()
    {
        _saved = null;
        try { File.Delete(_file); } catch (Exception ex) { Log.Quiet(ex); }
    }

    private static string CleanName(string name) =>
        name.Trim().Normalize(NormalizationForm.FormKC).ToLowerInvariant() is { Length: > 0 and <= 64 } clean ? clean : throw new AccountException("Type your user ID.");

    /// Only https, because the sign-in goes there. Plain http is for tests on the same PC.
    private static string CleanAddress(string address)
    {
        address = address.Trim();
        if (address != "" && !address.Contains("://")) address = "https://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !(uri.Scheme == "https" || uri is { Scheme: "http", IsLoopback: true }))
            throw new AccountException("Type the address deploy.bat showed, such as https://rs-account.name.workers.dev.");
        return uri.GetLeftPart(UriPartial.Authority);
    }

    // MARK: Keys

    /// One key to sign in with, which the service sees, and one to lock with, which it never does.
    private static async Task<(byte[] Sign, byte[] Seal)> KeysAsync(string password, byte[] salt)
    {
        var text = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormKC));
        var master = await Task.Run(() => Rfc2898DeriveBytes.Pbkdf2(text, salt, Rounds, HashAlgorithmName.SHA256, 32));     // slow on purpose
        return (Derive(master, "sign-in"), Derive(master, "vault"));
    }

    private static byte[] Derive(byte[] key, string purpose) => HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, info: Encoding.UTF8.GetBytes($"rs-account:{purpose}"));

    /// AES-256-GCM: nonce, then the locked data, then the tag. `what` keeps one thing from passing for another.
    private static byte[] Seal(byte[] key, byte[] data, string what)
    {
        var sealedData = new byte[12 + data.Length + 16];
        RandomNumberGenerator.Fill(sealedData.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(sealedData.AsSpan(0, 12), data, sealedData.AsSpan(12, data.Length), sealedData.AsSpan(12 + data.Length), Encoding.UTF8.GetBytes(what));
        return sealedData;
    }

    private static byte[] Open(byte[] key, byte[] sealedData, string what)
    {
        if (sealedData.Length < 28) throw new InvalidDataException("The setup online is damaged.");
        var data = new byte[sealedData.Length - 28];
        using var aes = new AesGcm(key, 16);
        try { aes.Decrypt(sealedData.AsSpan(0, 12), sealedData.AsSpan(12, data.Length), sealedData.AsSpan(12 + data.Length), data, Encoding.UTF8.GetBytes(what)); }
        catch (AuthenticationTagMismatchException) { throw new InvalidDataException("The setup online is damaged."); }
        return data;
    }

    // MARK: The setup

    public async Task<OnlineSetup?> LatestAsync(CancellationToken ct)
    {
        using var answer = await SendAsync(HttpMethod.Get, Data, null, null, ct, HttpStatusCode.NotFound);
        if (answer.StatusCode == HttpStatusCode.NotFound) return null;
        var body = await JsonAsync(answer, ct);
        var about = JsonNode.Parse(Open(_saved!.Key, Convert.FromBase64String(SetupBackup.Text(body, "about") ?? ""), "setup:about")) as JsonObject ?? [];
        return new(SetupBackup.Text(body, "revision") ?? "", SetupBackup.Text(about, "print") ?? "", SetupBackup.Text(about, "pc") ?? "",
            DateTimeOffset.TryParse(SetupBackup.Text(about, "made"), out var made) ? made : DateTimeOffset.Now);
    }

    public async Task<string> ReadAsync(CancellationToken ct)
    {
        using var answer = await SendAsync(HttpMethod.Get, Data + "/content", null, null, ct);
        var zipped = Open(_saved!.Key, await answer.Content.ReadAsByteArrayAsync(ct), "setup");
        await using var unzip = new GZipStream(new MemoryStream(zipped), CompressionMode.Decompress);
        using var text = new MemoryStream();
        var buffer = new byte[81920];
        for (int read; (read = await unzip.ReadAsync(buffer, ct)) > 0;)
        {
            if (text.Length + read > SetupBackup.MaxBytes) throw new InvalidDataException("The setup online is too big.");
            text.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(text.ToArray());
    }

    public async Task<OnlineSetup> WriteAsync(string setup, string fingerprint, string pc, string? over, CancellationToken ct)
    {
        var key = _saved?.Key ?? throw SignedOut();
        using var zipped = new MemoryStream();
        await using (var zip = new GZipStream(zipped, CompressionLevel.Optimal, leaveOpen: true)) await zip.WriteAsync(Encoding.UTF8.GetBytes(setup), ct);
        var made = DateTimeOffset.Now;
        var about = new JsonObject { ["print"] = fingerprint, ["pc"] = pc, ["made"] = made.ToString("O") };
        using var answer = await SendAsync(HttpMethod.Put, Data, new ByteArrayContent(Seal(key, zipped.ToArray(), "setup")), ask =>
        {
            ask.Headers.TryAddWithoutValidation("If-Match", over ?? "none");
            ask.Headers.Add("X-About", Convert.ToBase64String(Seal(key, Encoding.UTF8.GetBytes(about.ToJsonString()), "setup:about")));
        }, ct);
        return new(await TextAsync(answer, "revision", ct), fingerprint, pc, made);
    }

    public async Task DeleteAsync(CancellationToken ct) { using var answer = await SendAsync(HttpMethod.Delete, Data, null, null, ct); }

    // MARK: Asking the service

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, Action<HttpRequestMessage>? with, CancellationToken ct, HttpStatusCode? fine = null)
    {
        var saved = _saved ?? throw SignedOut();
        using var ask = new HttpRequestMessage(method, $"{saved.Address}/v1/{path}") { Content = content };
        ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", saved.Token);
        with?.Invoke(ask);
        var answer = await _http.SendAsync(ask, ct);
        if (answer.IsSuccessStatusCode || answer.StatusCode == fine) return answer;
        using (answer)
            switch (SetupBackup.Text(await JsonAsync(answer, ct), "error"))
            {
                case "signed-out": Forget(); throw SignedOut();
                case "changed": throw new ChangedOnlineException();
                case "too-big": throw new AccountException("Your setup is too big to sync: 50 MB at most. A smaller account picture helps.");
                default: throw new HttpRequestException($"The account service answered {(int)answer.StatusCode}", null, answer.StatusCode);
            }
    }

    private async Task<HttpResponseMessage> AskAsync(string address, string path, JsonObject body, CancellationToken ct)
    {
        var answer = await _http.PostAsync($"{address}/v1/{path}", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        if (answer.IsSuccessStatusCode) return answer;
        using (answer)
            throw new AccountException(SetupBackup.Text(await JsonAsync(answer, ct), "error") switch
            {
                "wrong-login" => "The user ID or password is wrong.",
                "wrong-code" => "The setup code is wrong. It's the one deploy.bat showed.",
                "exists" => "There is an account already. Sign in with it instead.",
                "too-many" => "Too many wrong tries. Wait 15 minutes, then try again.",
                "not-set-up" => "The service has no setup code yet. Run deploy.bat again.",
                _ => NotOurs().Message,
            });
    }

    private static AccountException SignedOut() => new("You were signed out. Sign in again.");
    private static AccountException NotOurs() => new("There's no account service at this address.");

    private static async Task<JsonObject> JsonAsync(HttpResponseMessage answer, CancellationToken ct)
    {
        try { return JsonNode.Parse(await answer.Content.ReadAsStringAsync(ct)) as JsonObject ?? []; }
        catch (JsonException) { return []; }
    }

    private static async Task<string> TextAsync(HttpResponseMessage answer, string key, CancellationToken ct) => SetupBackup.Text(await JsonAsync(answer, ct), key) ?? throw NotOurs();
}
