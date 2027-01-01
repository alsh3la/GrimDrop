using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;

namespace Drop;

/// PS Music Bot inside Grim (Music › PlayStation party, tray item and notifications).
/// The bot's brain is the Cloudflare Worker (MusicBot\cloud); its audio side is MusicBot\launcher.py, which Grim runs
/// hidden (no console): BlueStacks + PlayStation App + agent, with its output on the page. Grim talks to the Worker
/// with the owner token for state, queue, profiles and friends' start requests ("Start the bot" pressed by the owner in
/// Telegram starts it here without a click). MusicBot's setup writes %LOCALAPPDATA%\Grim\musicbot.json
/// (folder, Worker address, owner token); without it the page explains how to set the bot up.
public sealed class MusicBotLink : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private readonly DispatcherQueue _ui;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly HashSet<string> _notified = [];
    private readonly List<string> _log = [];
    private readonly object _logLock = new();
    private DateTime _startedAt = DateTime.MinValue;
    private Process? _proc;
    private bool _watching;

    /// Title, text, click action.
    public event Action<string, string, Action?>? Notice;
    /// Something on the page changed (state, log, process).
    public event Action? Changed;

    public bool Configured => Load() is not null;
    public bool CloudReady => Load() is { CloudUrl.Length: > 0, Token.Length: > 0 };
    /// The bot's agent is connected to Cloudflare (last poll).
    public bool Online { get; private set; }
    /// Grim started the bot and it's still running.
    public bool Running => _proc is { HasExited: false };
    public bool Busy { get; private set; }
    public string? Error { get; private set; }
    /// /api/state from the Worker (now playing, queue, requests…).
    public JsonNode? State { get; private set; }
    public JsonArray Profiles { get; private set; } = [];
    public string? PanelUrl => Load() is { CloudUrl.Length: > 0 } l ? $"{l.CloudUrl}/?t={l.Token}" : null;
    public string? Folder => Load()?.Folder;
    public IReadOnlyList<string> LogLines { get { lock (_logLock) return _log.ToList(); } }

    /// Start the bot by itself when a friend asks (no click).
    public bool AutoStart
    {
        get => Settings().AutoStart;
        set { var s = Settings(); s.AutoStart = value; SaveSettings(s); Changed?.Invoke(); }
    }

    /// Keep the PC awake while the bot is on (MainWindow applies it through Awake).
    public bool KeepAwake
    {
        get => _keepAwake ??= Settings().KeepAwake;
        set { _keepAwake = value; var s = Settings(); s.KeepAwake = value; SaveSettings(s); Changed?.Invoke(); }
    }
    private bool? _keepAwake;

    /// The checks launcher.py reports ("@health" lines): name → {state, text}. Empty until the bot is started from Grim.
    public JsonObject Health { get { lock (_logLock) return (JsonObject)_health.DeepClone(); } }
    private JsonObject _health = [];

    /// The bot in the party without an emulator (Party\PartyBot.cs). On while launcher.py asks for it ("@party" line).
    public PartyBot Party { get; } = NewParty();

    private static PartyBot NewParty()
    {
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(20) };
        return new PartyBot(http, PartyHosts.Sony, new PartySignIn(http, PartyHosts.Sony, AppPaths.File("party.json"),
            data => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser),
            data => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser)), AppPaths.File("party-options.json"), output => new PartyCable(output));
    }

    /// The page is open: poll every 3 s instead of 20 s.
    public bool Watching
    {
        get => _watching;
        set { _watching = value; Party.Watched = value; if (value) _wake.Release(); }
    }

    public MusicBotLink(DispatcherQueue ui)
    {
        _ui = ui;
        Party.Changed += () => _ui.TryEnqueue(() => Changed?.Invoke());
        Party.Check += (name, state, text) =>
        {
            lock (_logLock) _health[name] = new JsonObject { ["state"] = state, ["text"] = text };
            _ui.TryEnqueue(() => Changed?.Invoke());
        };
        Party.Changed += () => { if (Party.Heard != _told) Refresh(); };
        Party.Watch(() => { LoadDevice(); return CloudReady && Device.Emulator == "none" && !Running && !Online && !Fetching && !Updating; },
            () => _ui.TryEnqueue(() => { if (Running) return; Start(); Notice?.Invoke("PS Music Bot", "There's a party: starting…", null); }));
        _ = Task.Run(PollLoop);
    }

    // ---- files ---------------------------------------------------------------------------------------------

    private sealed record LinkFile(string Folder, string CloudUrl, string Token);

    private static LinkFile? Load()
    {
        try
        {
            var path = AppPaths.File("musicbot.json");
            if (!File.Exists(path)) return null;
            var r = JsonNode.Parse(File.ReadAllText(path))!;
            var folder = r["folder"]?.GetValue<string>() ?? "";
            return Directory.Exists(folder)
                ? new LinkFile(folder, (r["cloud_url"]?.GetValue<string>() ?? "").TrimEnd('/'), r["token"]?.GetValue<string>() ?? "")
                : null;
        }
        catch { return null; }
    }

    private sealed class SettingsFile { public bool AutoStart { get; set; } public bool KeepAwake { get; set; } = true; }

    private static SettingsFile Settings()
    {
        try { return JsonSerializer.Deserialize<SettingsFile>(File.ReadAllText(AppPaths.File("musicbot-settings.json"))) ?? new(); }
        catch { return new(); }
    }

    private static void SaveSettings(SettingsFile s)
    {
        try { File.WriteAllText(AppPaths.File("musicbot-settings.json"), JsonSerializer.Serialize(s)); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    // ---- polling -------------------------------------------------------------------------------------------

    private async Task PollLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { await PollOnce(); }
            catch (Exception ex) when (!_stop.IsCancellationRequested) { Error = ex.Message; _ui.TryEnqueue(() => Changed?.Invoke()); }
            catch { return; }
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(_watching ? 3 : 20), _stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task<JsonNode?> CallAsync(string path, object? body = null)
    {
        if (Load() is not { CloudUrl.Length: > 0, Token.Length: > 0 } link) return null;
        using var req = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, $"{link.CloudUrl}{path}");
        req.Headers.Add("X-Token", link.Token);
        if (body is not null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var res = await Http.SendAsync(req, _stop.Token);
        var text = await res.Content.ReadAsStringAsync(_stop.Token);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Cloudflare {(int)res.StatusCode}: {text}");
        return JsonNode.Parse(text);
    }

    private async Task PollOnce()
    {
        if (!CloudReady) { State = null; _ui.TryEnqueue(() => Changed?.Invoke()); return; }
        var state = await CallAsync("/api/state");
        State = state;
        Error = null;
        Online = state?["agent"]?["online"]?.GetValue<bool>() ?? false;
        if (_watching && Profiles.Count == 0 && await CallAsync("/api/profiles") is { } p) Profiles = p["profiles"]?.AsArray() ?? [];
        _ui.TryEnqueue(() => Changed?.Invoke());
        if (Online) { await TellHeardAsync(state); return; }
        _told = null;

        var req = await CallAsync("/api/requests");
        var recentlyStarted = Running || DateTime.Now - _startedAt < TimeSpan.FromMinutes(3);
        // The owner pressed "Start the bot" in Telegram: start here, no click.
        if (req?["start"]?.GetValue<bool>() == true && !recentlyStarted)
        {
            Log.Info("musicbot", "start requested from Telegram");
            _ui.TryEnqueue(() => { Start(); Notice?.Invoke("PS Music Bot", "Starting (requested from Telegram)…", null); });
            return;
        }
        var fresh = new List<string>();
        foreach (var r in req?["pending"]?.AsArray() ?? [])
            if (r?["id"]?.GetValue<string>() is { } id && _notified.Add(id)) fresh.Add(r["from"]?.GetValue<string>() ?? "someone");
        if (fresh.Count == 0 || recentlyStarted) return;
        var who = string.Join(", ", fresh.Distinct());
        Log.Info("musicbot", $"start requested by {who}");
        if (AutoStart)
            _ui.TryEnqueue(() => { Start(); Notice?.Invoke($"{who} wants music 🎵", "Starting the PS Music Bot…", null); });
        else
            _ui.TryEnqueue(() => Notice?.Invoke($"{who} wants music 🎵", "Click to start the PS Music Bot.", Start));
    }

    private bool? _told;
    private DateTime _heard;

    /// In the party without an emulator: tells the bot whether someone hears it, so its own playlist only plays to people.
    /// A connection that breaks for a moment doesn't count as nobody.
    private async Task TellHeardAsync(JsonNode? state)
    {
        if (!Running || Party.Now.State == "off" || (state?["version"]?.GetValue<int>() ?? 0) < 4) return;
        if (Party.Heard) _heard = DateTime.UtcNow;
        var heard = DateTime.UtcNow - _heard < TimeSpan.FromSeconds(15);
        if (heard == _told) return;
        await CallAsync("/api/party", new { here = heard });
        _told = heard;
    }

    public void Refresh() => _wake.Release();

    // ---- start / stop --------------------------------------------------------------------------------------

    /// BlueStacks + PlayStation App + agent (MusicBot\launcher.py), hidden; its output goes to the page's log.
    public void Start()
    {
        if (Load() is not { } link || Running || Fetching) return;
        _startedAt = DateTime.Now;
        lock (_logLock) { _log.Clear(); _health = []; }
        var pyFile = Path.Combine(link.Folder, "python_path.txt");
        var py = File.Exists(pyFile) ? File.ReadAllText(pyFile).Trim() : "";
        try
        {
            if (!File.Exists(py)) throw new FileNotFoundException("Run MusicBot\\setup.bat first (Python isn't set up).");
            var psi = new ProcessStartInfo(py, "-u launcher.py")
            {
                WorkingDirectory = link.Folder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            psi.Environment["PYTHONUNBUFFERED"] = "1";
            psi.Environment["GRIM_SONGS"] = SongsFile;          // where this PC's songs in the queue are
            psi.Environment["GRIM_LIBRARY"] = LibraryFile;      // /pc in Telegram searches this
            psi.Environment["GRIM_SENT"] = SentFolder;          // songs friends send as files
            psi.Environment["GRIM_SENT_LIST"] = AppPaths.File("musicbot-sent.json");
            WriteLibrary();
            psi.Environment["GRIM_BOT"] = "1";                 // launcher.py then reports its checks
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => AddLog(e.Data);
            proc.ErrorDataReceived += (_, e) => AddLog(e.Data);
            proc.Exited += (_, _) =>
            {
                AddLog($"— bot stopped (exit {SafeExit(proc)}) —");
                _ = Party.StopAsync();
                Refresh();
            };
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _proc = proc;
            Error = null;
            Log.Info("musicbot", "started");
            _ = AckAsync();
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            AddLog($"✖ {ex.Message}");
        }
        Changed?.Invoke();
        Refresh();
    }

    /// Asks the bot to stop (it closes the BlueStacks instance it opened); kills it if it doesn't within 25 s.
    public async void Stop()
    {
        Busy = true;
        Changed?.Invoke();
        try { await CallAsync("/api/agent/stop", new { }); } catch (Exception ex) { AddLog($"stop: {ex.Message}"); }
        var proc = _proc;
        if (proc is { HasExited: false })
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            try { await proc.WaitForExitAsync(wait.Token); }
            catch (OperationCanceledException) { try { proc.Kill(entireProcessTree: true); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); } }
        }
        Online = false;
        Busy = false;
        Changed?.Invoke();
        Refresh();
    }

    private async Task AckAsync()
    {
        try { await CallAsync("/api/requests/ack", new { }); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    private static string SafeExit(Process p) { try { return p.ExitCode.ToString(); } catch { return "?"; } }

    private void AddLog(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        if (line.StartsWith("@party ", StringComparison.Ordinal)) { Party.Start(line[7..].Trim()); return; }
        if (line.StartsWith("@health ", StringComparison.Ordinal))
        {
            try
            {
                var h = JsonNode.Parse(line[8..])!.AsObject();
                lock (_logLock) _health[h["name"]!.GetValue<string>()] = new JsonObject { ["state"] = h["state"]?.DeepClone(), ["text"] = h["text"]?.DeepClone() };
                _ui.TryEnqueue(() => Changed?.Invoke());
            }
            catch (Exception ex) { Log.Quiet(ex); }
            return;
        }
        lock (_logLock)
        {
            _log.Add(line);
            if (_log.Count > 300) _log.RemoveRange(0, _log.Count - 300);
        }
        _ui.TryEnqueue(() => Changed?.Invoke());
        // launcher.py's mic check: a wrong emulator microphone echoes the party, so say it loudly
        var i = line.IndexOf("MIC CHECK:", StringComparison.Ordinal);
        if (i >= 0)
            _ui.TryEnqueue(() => Notice?.Invoke("Music bot: check the microphone", line[(i + 10)..].Trim(), OpenFolder));
    }

    // ---- page actions --------------------------------------------------------------------------------------

    /// A bot command as the owner ("skip", "vol 60", "play …", "remove 2"…). Returns the bot's reply.
    public async Task<string> CommandAsync(string text)
    {
        try
        {
            var r = await CallAsync("/api/command", new { text });
            Refresh();
            return r?["reply"]?.GetValue<string>() ?? "";
        }
        catch (Exception ex) { return $"⚠ {ex.Message}"; }
    }

    /// "" (list), "add" {name}, "delete" {id}, "relink" {id}.
    public async Task ProfilesAsync(string action = "", string id = "", string name = "")
    {
        try
        {
            var r = action == "" ? await CallAsync("/api/profiles") : await CallAsync($"/api/profiles/{action}", new { id, name });
            Profiles = r?["profiles"]?.AsArray() ?? [];
        }
        catch (Exception ex) { Error = ex.Message; }
        Changed?.Invoke();
    }

    private static string SongsFile => AppPaths.File("musicbot-songs.json");

    public sealed record OwnSong(string Path, string Title, int Seconds, string Artist = "", string Album = "");

    private static string LibraryFile => AppPaths.File("musicbot-library.json");
    /// Songs that friends send the bot in Telegram. In Music, so Grim's own list of songs has them too.
    public static string SentFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "From friends");

    /// Every song on this PC, for /pc (MainWindow sets it).
    public Func<List<OwnSong>>? Library { get; init; }
    private List<(string Name, List<OwnSong> Songs)> _lists = [];
    private int _libraryAsked;

    /// The page's playlists of this PC (they're kept there).
    public void SetLists(List<(string Name, List<OwnSong> Songs)> lists) { _lists = lists; WriteLibrary(); }

    private static string IdOf(string path) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..16].ToLowerInvariant();

    /// Writes down what /pc can find, for agent.py. Only while the bot is on, and a few seconds after the last change.
    public async void WriteLibrary()
    {
        var asked = Interlocked.Increment(ref _libraryAsked);
        try
        {
            await Task.Delay(Running ? 5000 : 1000);
            if (asked != _libraryAsked || !Running || Library is not { } library) return;
            var lists = _lists;
            await Task.Run(() =>
            {
                var songs = new Dictionary<string, object>();
                foreach (var s in lists.SelectMany(l => l.Songs).Concat(library()))
                    songs[IdOf(s.Path)] = new { path = s.Path, title = s.Title, by = s.Artist, album = s.Album, seconds = Math.Max(0, s.Seconds) };
                WriteJson(LibraryFile, new { songs, lists = lists.Select(l => new { name = l.Name, songs = l.Songs.Select(s => IdOf(s.Path)) }) });
            });
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    /// Songs on this PC for the party. Cloudflare only gets a made-up name for each and its title; where the file is stays here,
    /// in the list that agent.py looks in. how: "add" (to the end), "next", or "auto" (the playlist that plays by itself, called `name`).
    public async Task<string> AddOwnAsync(IReadOnlyList<OwnSong> songs, string how, string name)
    {
        if ((State?["version"]?.GetValue<int>() ?? 0) < 4) return "⚠ Fetch the bot's files and update the bot on Cloudflare first.";
        var here = songs.Where(s => File.Exists(s.Path)).Take(200).ToList();
        if (here.Count == 0) return "⚠ None of these songs are on this PC.";
        try
        {
            var all = File.Exists(SongsFile) ? JsonNode.Parse(File.ReadAllText(SongsFile)) as JsonObject ?? [] : [];
            foreach (var gone in all.Where(x => !File.Exists(x.Value?.ToString())).Select(x => x.Key).ToList()) all.Remove(gone);
            var list = new List<object>();
            foreach (var s in here)
            {
                var id = IdOf(s.Path);
                all[id] = s.Path;
                list.Add(new { url = $"local:{id}", title = s.Title, duration = Math.Max(0, s.Seconds) });
            }
            WriteJson(SongsFile, all);
            var r = await CallAsync("/api/songs", new { how, name, songs = list });
            Refresh();
            var missing = Math.Min(200, songs.Count) - here.Count;
            return (r?["reply"]?.GetValue<string>() ?? "") + (missing > 0 ? $" {missing} {(missing == 1 ? "isn't" : "aren't")} on this PC." : "");
        }
        catch (Exception ex) { Log.Quiet(ex); return $"⚠ {ex.Message}"; }
    }

    /// Limits, idle-off, radio… (the Worker's /api/settings). `rules` holds only what changed.
    public async Task<string> SetRulesAsync(JsonObject rules)
    {
        try { await CallAsync("/api/settings", rules); Refresh(); return "Saved."; }
        catch (Exception ex) { return $"⚠ {ex.Message}"; }
    }

    /// Makes a new owner token: the old panel link stops working. Grim picks the token, so a lost answer can be checked.
    public async Task<string> NewOwnerLinkAsync()
    {
        if (Load() is not { CloudUrl.Length: > 0, Token.Length: > 0 } link) return "The bot isn't on Cloudflare yet.";
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_');
        try
        {
            try { await CallAsync("/api/owner/rotate", new { token }); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (!await AcceptsAsync(link.CloudUrl, token)) return $"⚠ Nothing changed: {ex.Message}";
            }
            // config.json first: launcher.py rewrites Grim's musicbot.json from it.
            var config = Path.Combine(link.Folder, "config.json");
            var c = JsonNode.Parse(File.ReadAllText(config))!.AsObject();
            var panel = c["panel"] as JsonObject ?? new JsonObject();
            panel["token"] = token;
            c["panel"] = panel;
            WriteJson(config, c);
            var mine = AppPaths.File("musicbot.json");
            var m = JsonNode.Parse(File.ReadAllText(mine))!.AsObject();
            m["token"] = token;
            WriteJson(mine, m);
            Log.Info("musicbot", "new owner link");
            Changed?.Invoke();
            Refresh();
            return "New owner link made. The old one no longer works.";
        }
        catch (Exception ex) { Log.Error("musicbot", "new owner link failed", ex); return $"⚠ {ex.Message}"; }
    }

    private async Task<bool> AcceptsAsync(string url, string token)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{url}/api/state");
            req.Headers.Add("X-Token", token);
            using var res = await Http.SendAsync(req, _stop.Token);
            return res.IsSuccessStatusCode;
        }
        catch (Exception ex) { Log.Quiet(ex); return false; }
    }

    private static void WriteJson(string path, object o)
    {
        var temp = path + ".new";                       // never leave a half-written file behind
        File.WriteAllText(temp, JsonSerializer.Serialize(o, Pretty), new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    private static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // ---- updating the bot on Cloudflare ----------------------------------------------------------------------

    /// The worker.js in the MusicBot folder is newer than the one on Cloudflare.
    public bool CloudOutdated => State is { } s && LocalWorkerVersion() > (s["version"]?.GetValue<int>() ?? 0);
    public bool Updating { get; private set; }

    private (DateTime Stamp, int Version) _worker;
    private int LocalWorkerVersion()
    {
        try
        {
            if (Folder is not { } f) return 0;
            var file = Path.Combine(f, "cloud", "src", "worker.js");
            var stamp = File.GetLastWriteTimeUtc(file);
            if (stamp == _worker.Stamp) return _worker.Version;
            var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(file), @"WORKER_VERSION = (\d+)");
            _worker = (stamp, m.Success ? int.Parse(m.Groups[1].Value) : 0);
            return _worker.Version;
        }
        catch (Exception ex) { Log.Quiet(ex); return 0; }
    }

    /// Runs cloud\update.bat in its own window (Cloudflare may ask to sign in), then refreshes Telegram's command list.
    public async Task<string> UpdateCloudAsync()
    {
        if (Updating) return "";
        if (Folder is not { } f || !File.Exists(Path.Combine(f, "cloud", "update.bat"))) return "cloud\\update.bat not found: fetch the bot files first (Music › PlayStation party › Setup).";
        Updating = true;
        Changed?.Invoke();
        try
        {
            using var proc = Process.Start(new ProcessStartInfo("cmd.exe", "/c update.bat") { WorkingDirectory = Path.Combine(f, "cloud"), UseShellExecute = true });
            if (proc is null) return "⚠ Couldn't start the update.";
            await proc.WaitForExitAsync(_stop.Token);
            if (proc.ExitCode != 0) return "⚠ The update didn't finish. Its window said why.";
            await Task.Delay(3000, _stop.Token);
            var r = await CallAsync("/setup");
            Refresh();
            return r?["ok"]?.GetValue<bool>() == true ? "The bot on Cloudflare is up to date." : $"⚠ Updated, but Telegram said: {r?["error"]}";
        }
        catch (Exception ex) { return $"⚠ {ex.Message}"; }
        finally { Updating = false; Changed?.Invoke(); }
    }

    // ---- the bot's files from GitHub (BotFiles.cs) -----------------------------------------------------------

    public bool Fetching { get; private set; }
    /// Pulls a GrimDrop clone (folder, branch); null when it worked. Set by the window.
    public Func<string, string, Task<string?>>? PullClone { get; init; }
    /// The bot's folder, also before setup.bat has run in a fetched one.
    public string? FilesFolder => Folder ?? (BotFiles.Has(BotFiles.DefaultFolder) ? BotFiles.DefaultFolder : null);

    /// Gets the newest MusicBot folder: into the one in use, or %LOCALAPPDATA%\Grim\MusicBot on a PC without the bot.
    public async Task<string> FetchFilesAsync()
    {
        if (Fetching) return "";
        if (Running || Online || Busy) return "Turn the music bot off first, then fetch its files.";
        if (Updating) return "Wait until the Cloudflare update is done.";
        Fetching = true;
        Changed?.Invoke();
        try
        {
            var folder = Folder ?? BotFiles.DefaultFolder;
            if (BotFiles.CloneRoot(folder) is { } clone && PullClone is not null)
            {
                if (await PullClone(clone, "main") is { } problem) return $"⚠ {problem}";
                Log.Info("musicbot", "files pulled with Git");
                return Then("The bot's files are up to date (pulled with Git).");
            }
            var r = await Task.Run(() => BotFiles.FetchAsync(Http, folder, _stop.Token));
            Log.Info("musicbot", $"files fetched: {r.Added} new, {r.Replaced} replaced");
            return Then(r is { Added: 0, Replaced: 0 } ? "The bot's files are already the newest."
                : r.Replaced == 0 ? $"Fetched {Count(r.Added)}."
                : $"Fetched {Count(r.Added + r.Replaced)}. The old ones are in the folder “previous”.");
        }
        catch (Exception ex)
        {
            Log.Warn("musicbot", $"fetching the files failed: {ex.Message}");
            return $"⚠ Couldn't fetch the bot's files: {BotFiles.Friendly(ex)}";
        }
        finally { Fetching = false; Changed?.Invoke(); }

        static string Count(int n) => n == 1 ? "1 file" : $"{n} files";
        string Then(string text) => !Configured ? $"{text} Now run setup.bat in the folder." : CloudOutdated ? $"{text} Now press Update for Cloudflare." : text;
    }

    // ---- device switcher (config.json in the MusicBot folder; launcher.py reads it on the next start) --------

    public sealed record DeviceChoice(string Emulator, int Index, string Device, string IphoneHost);
    public DeviceChoice Device { get; private set; } = new("bluestacks", 0, "auto", "");
    public IReadOnlyList<(int Index, string Name)> MumuInstances { get; private set; } = [];

    private string? ConfigPath => Folder is { } f ? Path.Combine(f, "config.json") : null;

    public void LoadDevice()
    {
        try
        {
            if (ConfigPath is not { } p || !File.Exists(p)) return;
            var c = JsonNode.Parse(File.ReadAllText(p))!;
            Device = new(c["emulator"]?.GetValue<string>() ?? "bluestacks",
                         c["mumu"]?["index"]?.GetValue<int>() ?? 0,
                         c["device"]?.GetValue<string>() ?? "auto",
                         c["iphone"]?["host"]?.GetValue<string>() ?? "");
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    public string SetDevice(string emulator, int index, string device, string iphoneHost)
    {
        if (ConfigPath is not { } p || !File.Exists(p)) return "config.json not found: run setup.bat first.";
        try
        {
            var c = JsonNode.Parse(File.ReadAllText(p))!.AsObject();
            // an older launcher.py would start BlueStacks instead
            if (emulator is "none" && !File.ReadAllText(Path.Combine(Folder!, "launcher.py")).Contains("@party", StringComparison.Ordinal))
            {
                Changed?.Invoke();
                return "The bot's files are too old for this. Press Fetch files below first.";
            }
            c["emulator"] = emulator is "mumu" or "none" ? emulator : "bluestacks";
            var mm = c["mumu"] as JsonObject ?? new JsonObject();
            mm["index"] = Math.Clamp(index, 0, 64);
            c["mumu"] = mm;
            c["device"] = device is "iphone" or "bluestacks" ? device : "auto";
            var ip = c["iphone"] as JsonObject ?? new JsonObject();
            ip["host"] = iphoneHost.Trim();
            c["iphone"] = ip;
            WriteJson(p, c);
            LoadDevice();
            Changed?.Invoke();
            return Running ? "Saved. It applies the next time the bot starts." : "Saved.";
        }
        catch (Exception ex) { return $"Couldn't save config.json: {ex.Message}"; }
    }

    /// <summary>MuMu's instances (index + name) from `MuMuManager info -v all`, for the picker.</summary>
    public async Task LoadMumuInstancesAsync()
    {
        string[] candidates =
        [
            @"C:\Program Files\Netease\MuMuPlayer\nx_main\MuMuManager.exe",
            @"C:\Program Files\Netease\MuMuPlayer-12.0\shell\MuMuManager.exe",
        ];
        var exe = candidates.FirstOrDefault(File.Exists);
        if (exe is null) return;
        try
        {
            using var proc = Process.Start(new ProcessStartInfo(exe, "info -v all")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
            });
            if (proc is null) return;
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var text = await proc.StandardOutput.ReadToEndAsync(wait.Token);
            var start = text.IndexOf('{');
            if (start < 0) return;
            var root = JsonNode.Parse(text[start..])!.AsObject();
            var list = new List<(int, string)>();
            if (root["index"] is not null)                       // a single instance comes back unwrapped
                list.Add((int.TryParse(root["index"]!.ToString(), out var i0) ? i0 : 0, root["name"]?.ToString() ?? "MuMu"));
            else
                foreach (var (k, v) in root)
                    if (int.TryParse(k, out var i) && v is JsonObject o)
                        list.Add((i, o["name"]?.ToString() ?? $"MuMu {i}"));
            MumuInstances = list.OrderBy(x => x.Item1).ToList();
            _ui.TryEnqueue(() => Changed?.Invoke());
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    public void OpenPanel()
    {
        if (PanelUrl is { } url) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    }

    public void OpenFolder()
    {
        if (FilesFolder is { } f) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{f}\"") { UseShellExecute = true })?.Dispose();
    }

    public void Dispose()
    {
        _stop.Cancel();
        Party.Dispose();
        // Grim is quitting: don't leave a bot running without its controller.
        try { if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }
}
