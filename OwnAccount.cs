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

/// Google no longer accepts the key to Drive: the person took it back, or it ran out.
public sealed class DriveOffException() : Exception("Google ended the connection. Connect Google Drive again.");

/// `Refresh` lasts and opens Drive for reading, `Access` works until `Until`.
public sealed record DriveKeys(string Refresh, string Access, DateTimeOffset Until);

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

    /// Makes the one account of the service; `setupCode` is what deploy.bat showed. `recovery` gets the recovery code just before it
    /// counts, so it isn't lost when the answer is. Sign in afterwards.
    public async Task CreateAsync(string address, string name, string password, string setupCode, Action<string> recovery, CancellationToken ct)
    {
        (address, name) = (CleanAddress(address), CleanName(name));
        var ask = await NewKeysAsync(password, RandomNumberGenerator.GetBytes(32), recovery);
        (ask["setup"], ask["name"]) = (setupCode.Trim(), name);
        using var answer = await AskAsync(address, "signup", ask, ct);
    }

    /// A new password with the recovery code, which is then replaced by a new one. What is online stays and can still be opened.
    public async Task RecoverAsync(string address, string name, string code, string password, Action<string> recovery, CancellationToken ct)
    {
        (address, name) = (CleanAddress(address), CleanName(name));
        var old = CodeBytes(code);
        var proof = Convert.ToHexStringLower(Derive(old, "recovery"));
        string spare;
        using (var answer = await AskAsync(address, "recover", new JsonObject { ["name"] = name, ["code"] = proof }, ct)) spare = await TextAsync(answer, "spare", ct);
        var ask = await NewKeysAsync(password, Open(Derive(old, "spare"), Convert.FromBase64String(spare), "spare"), recovery);
        (ask["name"], ask["code"]) = (name, proof);
        using var changed = await AskAsync(address, "password", ask, ct);
    }

    /// The account's key, locked twice: with the password, and with a new recovery code.
    private static async Task<JsonObject> NewKeysAsync(string password, byte[] account, Action<string> recovery)
    {
        if (password.Length < ShortestPassword) throw new AccountException($"The password needs at least {ShortestPassword} characters.");
        var salt = RandomNumberGenerator.GetBytes(16);
        var (sign, seal) = await KeysAsync(password, salt);
        var code = string.Join('-', Enumerable.Range(0, 5).Select(_ => RandomNumberGenerator.GetString(CodeLetters, 5)));
        recovery(code);
        var bytes = CodeBytes(code);
        return new JsonObject
        {
            ["salt"] = Convert.ToBase64String(salt),
            ["key"] = Convert.ToHexStringLower(sign),
            ["vault"] = Convert.ToBase64String(Seal(seal, account, "vault")),
            ["recovery"] = Convert.ToHexStringLower(Derive(bytes, "recovery")),
            ["spare"] = Convert.ToBase64String(Seal(Derive(bytes, "spare"), account, "spare")),
        };
    }

    /// No I, L, O or U, which are easy to misread. 25 of them can't be guessed, so unlike a password they need no slow hashing.
    private const string CodeLetters = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private static byte[] CodeBytes(string code)
    {
        var letters = string.Concat(code.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit)).Replace('O', '0').Replace('I', '1').Replace('L', '1');
        return letters.Length == 25 ? Encoding.ASCII.GetBytes(letters) : throw new AccountException("The recovery code has 25 letters and digits.");
    }

    public async Task SignInAsync(string address, string name, string password, string device, CancellationToken ct) => await EnterAsync(address, name, password, device, ct);

    /// Signs in, and gives what connecting Google needs: the proof of the password, and the account's key.
    private async Task<(string Proof, byte[] Key)> EnterAsync(string address, string name, string password, string device, CancellationToken ct)
    {
        (address, name) = (CleanAddress(address), CleanName(name));
        if (password == "") throw new AccountException("Type your password.");
        string salt;
        using (var answer = await AskAsync(address, "salt", new JsonObject { ["name"] = name }, ct)) salt = await TextAsync(answer, "salt", ct);
        var (sign, seal) = await KeysAsync(password, Convert.FromBase64String(salt));
        var proof = Convert.ToHexStringLower(sign);
        using var login = await AskAsync(address, "login", new JsonObject { ["name"] = name, ["key"] = proof, ["app"] = App, ["device"] = Short(device) }, ct);
        var body = await JsonAsync(login, ct);
        var token = SetupBackup.Text(body, "token") ?? throw NotOurs();
        var key = Open(seal, Convert.FromBase64String(SetupBackup.Text(body, "vault") ?? throw NotOurs()), "vault");
        await SaveAsync(address, name, token, key, ct);
        return (proof, key);
    }

    private static string Short(string device) => device.Length > 100 ? device[..100] : device;

    /// The account's key opens every app's data; Grim keeps only its own.
    private async Task SaveAsync(string address, string name, string token, byte[] account, CancellationToken ct)
    {
        var saved = new Saved(address, name, token, Derive(account, $"app:{App}"));
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        await File.WriteAllBytesAsync(_file, _lock(JsonSerializer.SerializeToUtf8Bytes(saved)), ct);
        _saved = saved;
        Log.Info("sync", "Signed in");
    }

    // MARK: Google

    /// `open` opens the browser, where the person chooses their Google account.
    public async Task SignInWithGoogleAsync(string address, string device, Action<string> open, CancellationToken ct)
    {
        address = CleanAddress(address);
        await GoogleReadyAsync(address, ct);
        await EnterWithGoogleAsync(address, await GoogleTicket.AskAsync(address, open, ct), device, ct);
    }

    private async Task EnterWithGoogleAsync(string address, GoogleTicket google, string device, CancellationToken ct)
    {
        using var login = await AskAsync(address, "google/login", new JsonObject { ["ticket"] = google.Ticket, ["secret"] = google.Secret, ["app"] = App, ["device"] = Short(device) }, ct);
        var body = await JsonAsync(login, ct);
        string Part(string key) => SetupBackup.Text(body, key) ?? throw NotOurs();
        await SaveAsync(address, Part("name"), Part("token"), Convert.FromBase64String(Part("open")), ct);
    }

    /// Makes the account with Google and signs in. The recovery code is for when the Google account is gone; the user ID is its address.
    public async Task CreateWithGoogleAsync(string address, string setupCode, string device, Action<string> open, Action<string> recovery, CancellationToken ct)
    {
        address = CleanAddress(address);
        if (setupCode.Trim() == "") throw new AccountException("Type the setup code deploy.bat showed.");
        await GoogleReadyAsync(address, ct);
        var google = await GoogleTicket.AskAsync(address, open, ct);
        var key = RandomNumberGenerator.GetBytes(32);
        var code = "";
        var ask = await NewKeysAsync(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), key, c => code = c);        // a password nobody knows
        (ask["setup"], ask["ticket"], ask["secret"], ask["open"]) = (setupCode.Trim(), google.Ticket, google.Secret, Convert.ToBase64String(key));
        using (await AskAsync(address, "google/signup", ask, ct)) recovery(code);
        await EnterWithGoogleAsync(address, google, device, ct);
    }

    /// Lets this account sign in with Google too. Needs the password once more, because the service gets the account's key.
    public async Task ConnectGoogleAsync(string password, string device, Action<string> open, CancellationToken ct)
    {
        var was = _saved ?? throw SignedOut();
        await GoogleReadyAsync(was.Address, ct);
        var (proof, key) = await EnterAsync(was.Address, was.Name, password, device, ct);
        await LeaveAsync(was);
        var google = await GoogleTicket.AskAsync(was.Address, open, ct);
        using var answer = await AskAsync(was.Address, "google/connect", new JsonObject
            { ["name"] = was.Name, ["key"] = proof, ["ticket"] = google.Ticket, ["secret"] = google.Secret, ["open"] = Convert.ToBase64String(key) }, ct);
    }

    /// The Google account that can sign in, or null.
    public async Task<string?> GoogleAsync(CancellationToken ct)
    {
        using var answer = await SendAsync(HttpMethod.Get, "google", null, null, ct, HttpStatusCode.NotFound);
        return SetupBackup.Text(await JsonAsync(answer, ct), "email");
    }

    /// The service forgets the key as well.
    public async Task DisconnectGoogleAsync(CancellationToken ct) { using var answer = await SendAsync(HttpMethod.Delete, "google", null, null, ct); }

    /// Asks Google in the browser to let Grim read Drive. The service only passes the key on; the caller keeps it.
    public async Task<DriveKeys> ConnectDriveAsync(Action<string> open, CancellationToken ct)
    {
        var address = (_saved ?? throw SignedOut()).Address;
        await GoogleReadyAsync(address, ct, drive: true);
        var google = await GoogleTicket.AskAsync(address, open, ct, drive: true);
        return await DriveAsync("google/drive", new JsonObject { ["ticket"] = google.Ticket, ["secret"] = google.Secret }, null, ct);
    }

    public Task<DriveKeys> RenewDriveAsync(string refresh, CancellationToken ct) => DriveAsync("google/drive/refresh", new JsonObject { ["refresh"] = refresh }, refresh, ct);

    private async Task<DriveKeys> DriveAsync(string path, JsonObject ask, string? refresh, CancellationToken ct)
    {
        using var answer = await SendAsync(HttpMethod.Post, path, new StringContent(ask.ToJsonString(), Encoding.UTF8, "application/json"), null, ct);
        var body = await JsonAsync(answer, ct);
        var seconds = body["seconds"] is JsonValue v && v.TryGetValue<double>(out var s) ? s : 3000;
        return new(refresh ?? SetupBackup.Text(body, "refresh") ?? throw NotOurs(), SetupBackup.Text(body, "access") ?? throw NotOurs(), DateTimeOffset.Now.AddSeconds(seconds));
    }

    private async Task GoogleReadyAsync(string address, CancellationToken ct, bool drive = false)
    {
        using var answer = await _http.GetAsync($"{address}/v1/google", ct);
        var body = await JsonAsync(answer, ct);
        if (SetupBackup.Flag(body, "ready") == true && (!drive || SetupBackup.Flag(body, "drive") == true)) return;
        if (drive && SetupBackup.Flag(body, "ready") == true) throw new AccountException("Your account service needs an update first. Run .\\deploy.bat in Account\\cloud, then try again.");
        throw body.Count == 0 ? NotOurs() : new AccountException("Google sign-in isn't set up at your account service yet. Run deploy.bat -Google in Account\\cloud.");
    }

    /// Forgets the sign-in here, and at the service when it can be reached.
    public async Task SignOutAsync()
    {
        if (_saved is not { } was) return;
        Forget();
        await LeaveAsync(was);
    }

    private async Task LeaveAsync(Saved was)
    {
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
            DateTimeOffset.TryParse(SetupBackup.Text(about, "made"), out var made) ? made : DateTimeOffset.Now,
            (about["parts"] as JsonObject ?? []).Where(p => p.Value is JsonValue).ToDictionary(p => p.Key, p => p.Value!.ToString()));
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

    public async Task<OnlineSetup> WriteAsync(string setup, string fingerprint, Dictionary<string, string> parts, string pc, string? over, CancellationToken ct)
    {
        var key = _saved?.Key ?? throw SignedOut();
        using var zipped = new MemoryStream();
        await using (var zip = new GZipStream(zipped, CompressionLevel.Optimal, leaveOpen: true)) await zip.WriteAsync(Encoding.UTF8.GetBytes(setup), ct);
        var made = DateTimeOffset.Now;
        var about = new JsonObject { ["print"] = fingerprint, ["pc"] = pc, ["made"] = made.ToString("O"), ["parts"] = JsonSerializer.SerializeToNode(parts) };
        using var answer = await SendAsync(HttpMethod.Put, Data, new ByteArrayContent(Seal(key, zipped.ToArray(), "setup")), ask =>
        {
            ask.Headers.TryAddWithoutValidation("If-Match", over ?? "none");
            ask.Headers.Add("X-About", Convert.ToBase64String(Seal(key, Encoding.UTF8.GetBytes(about.ToJsonString()), "setup:about")));
        }, ct);
        return new(await TextAsync(answer, "revision", ct), fingerprint, pc, made, parts);
    }

    public async Task DeleteAsync(CancellationToken ct) { using var answer = await SendAsync(HttpMethod.Delete, Data, null, null, ct); }

    // MARK: Game details

    /// Asks games/… : `ask` is like "igdb?steam=620". The service has the keys of IGDB and GameBrain.
    public async Task<JsonObject> GamesAsync(string ask, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var answer = await SendAsync(HttpMethod.Get, "games/" + ask, null, null, stop.Token);
            return await JsonAsync(answer, stop.Token);
        }
        catch (AccountException ex) { throw new GameServiceException(false, ex.Message); }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable)       // an older service, or no keys
        { throw new GameServiceException(false, "Your account service has no working key for this yet. Run deploy.bat -Games in Account\\cloud."); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        { throw new GameServiceException(true, "The free allowance is used up for now. Grim tries again later."); }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        { Log.Quiet(ex); throw new GameServiceException(true, "Your account service couldn't be reached. Grim tries again later."); }
    }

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
                case "signed-out": if (ReferenceEquals(saved, _saved)) Forget();        // not a newer sign-in
                    throw SignedOut();
                case "drive-off": throw new DriveOffException();
                case "no-drive": throw new AccountException("Google didn't get your permission. Connect again and tick the box that lets Grim see your Drive files.");
                case "old-ticket": throw new AccountException("The Google sign-in took too long. Try again.");
                case "google": throw new AccountException("Google didn't accept this. Try again in a moment.");
                case "changed": throw new ChangedOnlineException();
                case "too-big": throw new AccountException("Your setup is too big to sync: 50 MB at most. A smaller account picture helps.");
                case "full": throw new AccountException("The online storage is full. It stops at 5 GB so that it stays free.");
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
                "wrong-recovery" => "The user ID or recovery code is wrong.",
                "old-ticket" => "The Google sign-in took too long. Try again.",
                "wrong-google" => "That isn't the Google account you connected. Choose the other one.",
                "not-connected" => "Google isn't connected to your account yet. Sign in with your password, then connect it in the account view.",
                "no-account" => "There's no account yet. Create it first.",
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
