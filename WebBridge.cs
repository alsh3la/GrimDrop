using System.Diagnostics;
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Drop;

/// Connects the web UI (Web\index.html) to DropSession.
///   C# → JS: {type:"state", ...} on every change (coalesced), {type:"invite", id, name, code}.
///   JS → C#: {cmd:"...", ...}; dropped files arrive as WebView2 additional objects (CoreWebView2File).
public sealed partial class WebBridge : IDisposable
{
    public const string Host = "drop.app";
    /// Where the page finds game pictures: %LOCALAPPDATA%\Grim\Artwork. A name that can never be a real site.
    private const string ArtHost = "grim-art.example";

    private readonly MainWindow _window;
    private readonly WebView2 _web;
    private readonly DropSession _session;
    private readonly GameBoost _boost;
    private readonly DispatcherQueueTimer _flush;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<InviteAnswer>> _invites = new();
    private readonly HashSet<INotifyPropertyChanged> _watched = new();
    private bool _ready;
    private readonly DispatcherQueueTimer _statsTimer;
    private bool _statsBusy;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public WebBridge(MainWindow window, WebView2 web, DropSession session)
    {
        _window = window;
        _web = web;
        _session = session;

        // Many changes (progress ticks) → at most one state push every 60 ms.
        _flush = window.DispatcherQueue.CreateTimer();
        _flush.Interval = TimeSpan.FromMilliseconds(60);
        _flush.IsRepeating = false;
        _flush.Tick += (_, _) => PushState();

        // Home page: live PC status every 2 s while the page is open.
        _statsTimer = window.DispatcherQueue.CreateTimer();
        _statsTimer.Interval = TimeSpan.FromSeconds(2);
        _statsTimer.IsRepeating = true;
        _statsTimer.Tick += (_, _) => _ = PushStatsAsync();

        _boost = session.Boost;
        _boost.Changed += PushBoost;
        _window.Games.Changed += PushGames;
        _window.Games.Details.Changed += PushGameInfo;
        _window.Games.Wishlist.Changed += PushWishlist;
        _window.Maintenance.Changed += PushMaintenance;
        _window.NetBlock.Changed += PushNetBlock;
        _window.Git.Changed += PushGit;
        _window.Files.Changed += PushFiles;
        _window.Files.Folder.Changed += PushFolder;
        ListenToChanges(true);
        ListenToTools(true);
        _window.Converter.Changed += PushConverter;
        ListenToCapture(true);
        _window.Remote.Changed += PushRemote;
        _window.Translate.Changed += PushTranslate;
        _window.Ask.Changed += PushAsk;
        _window.Ask.PageDo = (id, args) => Post(new { type = "askDo", id, args });
        ListenToVault(true);
        _window.Updater.Changed += PushUpdate;
        _window.Spotlight.Changed += PushSpotlight;
        _window.Shelf.Changed += PushSpotlight;
        _window.Speaker.Changed += PushSpeaker;
        _window.MusicBot.Changed += PushMusicBot;
        _window.MusicBot.Party.Talking += PushTalking;
        _window.MusicBot.Party.Picture += PushPicture;
        _window.DiscordMusic.Changed += PushDiscordMusic;
        _window.DiscordMusic.Said += Say;
        _window.Mic.Changed += PushMic;
        _window.Grab.Changed += PushGrab;
        _window.Awake.Changed += PushAwake;
        _window.PowerTimer.Changed += PushPowerTimer;
        _window.Displays.Changed += PushDisplays;
        _session.Countdowns.Changed += PushCountdowns;
        _session.PropertyChanged += OnChanged;
        _session.StatusChanged += Schedule;
        _session.Devices.CollectionChanged += OnCollectionChanged;
        _session.Transfers.CollectionChanged += OnCollectionChanged;
        _session.ClipHistory.CollectionChanged += OnCollectionChanged;
        foreach (var p in _session.Devices) Watch(p);
        foreach (var t in _session.Transfers) Watch(t);
    }

    public async Task StartAsync()
    {
        var dataDir = AppPaths.File("WebView2");
        var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, dataDir, new CoreWebView2EnvironmentOptions());
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;

        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsStatusBarEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
#if DEBUG
        s.AreDevToolsEnabled = true;
#else
        s.AreDevToolsEnabled = false;
#endif

        core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "Web"),
                                               CoreWebView2HostResourceAccessKind.DenyCors);
        // Game pictures, straight from their folder: they'd be too big to send as text.
        core.SetVirtualHostNameToFolderMapping(ArtHost, _window.Games.Art.Folder, CoreWebView2HostResourceAccessKind.DenyCors);
        core.WebMessageReceived += OnMessage;
        ServeThumbs(core);
        // Never leave the app page (links open in the default browser).
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        // The page of the version before could still be in the web cache after an update.
        var seen = AppPaths.File("page-version.txt");
        try
        {
            if (!File.Exists(seen) || File.ReadAllText(seen) != Log.Version)
            {
                await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage);
                File.WriteAllText(seen, Log.Version);
            }
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        core.Navigate($"https://{Host}/index.html");
    }

    // MARK: Pairing prompt

    public Task<InviteAnswer> AskAsync(string name, string code)
    {
        var id = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<InviteAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        _invites[id] = tcs;
        Post(new { type = "invite", id, name, code });
        // Unanswered after 2 minutes → decline.
        _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ =>
        {
            if (_invites.TryRemove(id, out var t)) t.TrySetResult(InviteAnswer.Decline);
        });
        return tcs.Task;
    }

    // MARK: JS → C#

    private async void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(e.WebMessageAsJson); } catch { return; }
        var cmd = msg?["cmd"]?.GetValue<string>();
        try
        {
            switch (cmd)
            {
                case "ready":
                    // After a restore the page remembers its part first and loads again, so nothing shows the old setup.
                    if (SetupBackup.TakePage(AppPaths.Data) is { } page) { Post(new { type = "restored", page }); break; }
                    _ready = true;
                    PushState();
                    foreach (var (who, picture) in _window.MusicBot.Party.Pictures) if (picture.Length > 0) Post(new { type = "partyPicture", id = who, picture });
                    PushBoost();
                    PushGames();
                    PushWishlist();
                    PushMaintenance();
                    PushNetBlock();
                    PushShortcuts();
                    PushApps();
                    PushCategories();
                    PushInternet();
                    PushConverter();
                    PushGit();
                    PushUpdate();
                    PushCountdowns();
                    PushSpotlight();
                    PushSpeaker();
                    PushMusicBot();
                    PushDiscordMusic();
                    PushMic();
                    PushGrab();
                    PushCapture();
                    PushRemote();
                    PushTranslate();
                    PushAsk();
                    PushVault();
                    PushAwake();
                    PushPowerTimer();
                    _ = _window.Displays.RefreshAsync();
                    await PushProfileAsync();
                    StartAccount();
                    foreach (var t in _session.Transfers) PushThumb(t);
                    break;
                case "invite":
                    var name = msg?["name"]?.GetValue<string>();
                    var peer = _session.Devices.FirstOrDefault(p => p.Name == name);
                    if (peer is not null) _session.Invite(peer);
                    break;
                case "answer":
                    var id = msg?["id"]?.GetValue<string>() ?? "";
                    var answer = msg?["answer"]?.GetValue<string>() switch
                    {
                        "always" => InviteAnswer.AlwaysAllow,
                        "once" => InviteAnswer.AllowOnce,
                        _ => InviteAnswer.Decline,
                    };
                    if (_invites.TryRemove(id, out var tcs)) tcs.TrySetResult(answer);
                    break;
                case "drop":
                    var paths = e.AdditionalObjects?
                        .OfType<CoreWebView2File>()
                        .Select(f => f.Path)
                        .Where(p => !string.IsNullOrEmpty(p))
                        .ToList() ?? [];
                    _window.SendDropped(paths);
                    break;
                case "watchStats":
                    if (msg?["on"]?.GetValue<bool>() == true)
                    {
                        if (!_statsTimer.IsRunning) _statsTimer.Start();
                        await PushStatsAsync();
                    }
                    else _statsTimer.Stop();
                    break;
                case "bkSave":
                    if (await _window.PickBackupTargetAsync() is { } target)
                    {
                        SetupBackup.Write(target, MakeBackup(msg).ToJsonString());
                        Log.Info("backup", "Setup backed up");
                        Post(new { type = "mbReply", text = $"Your setup is saved in {Path.GetFileName(target)}." });
                    }
                    break;
                case "bkPick":
                    if (await _window.PickBackupAsync() is not { } source) break;
                    try { _restore = SetupBackup.Read(source); }
                    catch (InvalidDataException ex) { Post(new { type = "mbReply", text = $"⚠ {ex.Message}" }); break; }
                    Post(new
                    {
                        type = "backupPicked",
                        pc = SetupBackup.Text(_restore, "pc"),
                        made = DateTimeOffset.TryParse(SetupBackup.Text(_restore, "made"), out var made) ? made.LocalDateTime.ToString("f") : null,
                    });
                    break;
                case "bkRestore":
                    if (_restore is not { } restore) break;
                    if (WhyNotRestore() is { } busy) { Post(new { type = "mbReply", text = busy }); break; }
                    Restore(restore, MakeBackup(msg));
                    break;
                case "profilePick": if (await _window.PickProfilePictureAsync()) await PushProfileAsync(); break;
                case "profileName":
                    var typed = string.Join(' ', Str(msg, "name").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    if (typed.Length > 40) typed = typed[..40].TrimEnd();
                    if (typed != "" || _session.ProfileName is not null) _session.ProfileName = typed;
                    await PushProfileAsync();
                    break;
                case "profileReset": Profile.ClearCustomPicture(); await PushProfileAsync(); break;
                case "awake":
                    switch (Str(msg, "mode"))
                    {
                        case "off": _window.Awake.Stop(); break;
                        case "timer": _window.Awake.ForMinutes(msg?["minutes"]?.GetValue<int>() ?? 60); break;
                        case "transfers": _window.Awake.UntilTransfersFinish(); break;
                        case "app": _window.Awake.WhileAppRuns(Str(msg, "app")); break;
                        case "always": _window.Awake.Always(); break;
                    }
                    break;
                case { } timer when timer.StartsWith("pt"): OnPowerTimer(timer, msg); break;
                case "awakeScreen": _window.Awake.SetKeepScreenOn(msg?["on"]?.GetValue<bool>() ?? false); break;
                case "awakeApps": Post(new { type = "awakeApps", apps = await Task.Run(Awake.RunningApps) }); break;
                case "dispRefresh": await _window.Displays.RefreshAsync(); break;
                case "dispSet": await _window.Displays.SetAsync(Str(msg, "id"), Str(msg, "what"), msg?["value"]?.GetValue<int>() ?? 0); break;
                case "dispPreset": await _window.Displays.ApplyPresetAsync(Str(msg, "name")); break;
                case "dispSavePreset": _window.Displays.SavePreset(Str(msg, "name")); break;
                case "gbGamePreset": _boost.GamePreset = Str(msg, "name") is { Length: > 0 } gp ? gp : null; break;
                case "grabNow": await _window.Grab.GrabAsync(fromButton: true); break;
                case "grabRecording": _window.Grab.Pause(msg?["on"]?.GetValue<bool>() ?? false); break;
                case "grabHotkey":
                    _window.Grab.Pause(false);
                    _window.Grab.SetHotkey(msg?["mods"]?.GetValue<uint>() ?? 0, msg?["vk"]?.GetValue<uint>() ?? 0, Str(msg, "label"));
                    break;
                case "grabClearHotkey": _window.Grab.ClearHotkey(); break;
                case "spotRecording": _window.Spotlight.Pause(msg?["on"]?.GetValue<bool>() ?? false); break;
                case "spotHotkey":
                    _window.Spotlight.Pause(false);
                    _window.Spotlight.SetHotkey(msg?["mods"]?.GetValue<uint>() ?? 0, msg?["vk"]?.GetValue<uint>() ?? 0, Str(msg, "label"));
                    break;
                case "spotClearHotkey": _window.Spotlight.ClearHotkey(); break;
                case "spotFiles": _window.Spotlight.SearchFiles = msg?["on"]?.GetValue<bool>() ?? true; break;
                case "spotOpen": await _window.Spotlight.ShowAsync(); break;
                case "shelfOpen": _window.Shelf.Show(); break;
                case "spkConnect": await _window.Speaker.ConnectAsync(Str(msg, "id")); break;
                case "spkStop": _window.Speaker.Disconnect(); break;
                case "dmShow":
                    PushDiscordMusic();
                    _window.DiscordMusic.Tell(new JsonObject { ["do"] = "look" });
                    break;
                case "dmCmd":
                    if (msg?["ask"] is JsonObject ask && !_window.DiscordMusic.Tell(ask)) Say("Turn the Discord bot on first.");
                    break;
                case "dmOn":
                    if (msg?["on"]?.GetValue<bool>() ?? false) _window.DiscordMusic.Start(); else await _window.DiscordMusic.StopAsync();
                    break;
                case "dmAwake": _window.DiscordMusic.KeepAwake = msg?["on"]?.GetValue<bool>() ?? false; break;
                case "dmToken": Post(new { type = "mbReply", text = _window.DiscordMusic.SetToken(Str(msg, "token")) }); break;
                case "dmImport":
                    if (await _window.PickAnyFolderAsync() is { } oldBot) Post(new { type = "mbReply", text = _window.DiscordMusic.Import(oldBot) });
                    break;
                case "dmHelper": Post(new { type = "mbReply", text = _window.DiscordMusic.SetHelper(Str(msg, "link")) }); break;
                case "dmForget": await _window.DiscordMusic.ForgetTokenAsync(); break;
                case "mbWatch":
                    _window.MusicBot.Watching = msg?["on"]?.GetValue<bool>() ?? false;
                    if (_window.MusicBot.Watching)
                    {
                        _window.MusicBot.LoadDevice();
                        _ = _window.MusicBot.LoadMumuInstancesAsync();
                        await _window.MusicBot.ProfilesAsync();
                    }
                    break;
                case "mbDevice":
                    Post(new
                    {
                        type = "mbReply",
                        text = _window.MusicBot.SetDevice(Str(msg, "emulator"), msg?["index"]?.GetValue<int>() ?? 0,
                                                          Str(msg, "device"), Str(msg, "iphone")),
                    });
                    break;
                case "pySignIn":
                    try { await PartySignInWindow.ShowAsync(_window.MusicBot.Party); }
                    catch (Exception ex) { Log.Quiet(ex); Say("The sign-in page couldn't be opened."); }
                    break;
                case "pySignOut": await _window.MusicBot.Party.SignOutAsync(); break;
                case "pyAuto": _window.MusicBot.Party.Auto = msg?["on"]?.GetValue<bool>() ?? true; break;
                case "pyFollow": _window.MusicBot.Party.Follow = Str(msg, "name"); break;
                case "pyWake": _window.MusicBot.Party.Wake = msg?["on"]?.GetValue<bool>() ?? false; break;
                case "pyJoin": _window.MusicBot.Party.Join(Str(msg, "id")); break;
                case "pyLeave": _window.MusicBot.Party.Leave(); break;
                case "mbStart": _window.MusicBot.Start(); break;
                case "mbStop": _window.MusicBot.Stop(); break;
                case "mbAuto": _window.MusicBot.AutoStart = msg?["on"]?.GetValue<bool>() ?? false; break;
                case "mbAwake": _window.MusicBot.KeepAwake = msg?["on"]?.GetValue<bool>() ?? true; break;
                case "mbRules":
                    if (msg?["rules"]?.DeepClone() is JsonObject rules)
                        Post(new { type = "mbReply", text = await _window.MusicBot.SetRulesAsync(rules) });
                    break;
                case "mbNewLink": Post(new { type = "mbReply", text = await _window.MusicBot.NewOwnerLinkAsync() }); break;
                case "mbUpdate": Post(new { type = "mbReply", text = await _window.MusicBot.UpdateCloudAsync() }); break;
                case "mbFetch": Post(new { type = "mbReply", text = await _window.MusicBot.FetchFilesAsync() }); break;
                case "mbSongs":                                          // songs on this PC, or in Google Drive and already here
                    var partySongs = (msg?["songs"] as JsonArray ?? []).OfType<JsonObject>().Take(500).Select(s => new MusicBotLink.OwnSong(
                        s["drive"] is { } d ? _drive?.FileOf(d.ToString()) ?? "" : s["path"]?.ToString() ?? "", s["title"]?.ToString() ?? "", (int)(s["seconds"]?.GetValue<double>() ?? 0)))
                        .Where(s => FileKinds.Of(s.Path) == FileKind.Audio).ToList();
                    Post(new { type = "mbReply", text = await _window.MusicBot.AddOwnAsync(partySongs, Str(msg, "how"), Str(msg, "name")) });
                    break;
                case "mbLists":                                          // the page's playlists of this PC, for /pc in Telegram
                    _window.MusicBot.SetLists((msg?["lists"] as JsonArray ?? []).OfType<JsonObject>().Take(20).Select(l => (l["name"]?.ToString() ?? "",
                        (l["songs"] as JsonArray ?? []).OfType<JsonObject>().Take(500).Select(s => new MusicBotLink.OwnSong(
                            s["drive"] is { } d ? _drive?.FileOf(d.ToString()) ?? "" : s["path"]?.ToString() ?? "", s["title"]?.ToString() ?? "", 0))
                        .Where(s => FileKinds.Of(s.Path) == FileKind.Audio).ToList())).ToList());
                    break;
                case "mbCmd": Post(new { type = "mbReply", text = await _window.MusicBot.CommandAsync(Str(msg, "text")) }); break;
                case "mbProfiles": await _window.MusicBot.ProfilesAsync(Str(msg, "action"), Str(msg, "id"), Str(msg, "name")); break;
                case "mbPanel": _window.MusicBot.OpenPanel(); break;
                case "mbFolder": _window.MusicBot.OpenFolder(); break;
                case "mbCopy":
                    _session.CopyLocal(Str(msg, "text"));
                    Post(new { type = "mbReply", text = $"Copied {Str(msg, "label")}" });
                    break;
                case "spkAuto": _window.Speaker.AutoConnect = msg?["on"]?.GetValue<bool>() ?? false; break;
                case "spkPair": Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true })?.Dispose(); break;
                case "shelfEdge": _window.Shelf.EdgeZone = msg?["on"]?.GetValue<bool>() ?? true; break;
                case "shelfClear": _window.Shelf.Clear(); break;
                case "spotUnpin": _window.Spotlight.Unpin(Str(msg, "id")); break;
                case "spotMovePin": _window.Spotlight.MovePin(Str(msg, "id"), msg?["by"]?.GetValue<int>() ?? 0); break;
                case "spotClearRecent": _window.Spotlight.ClearRecent(); break;
                case "grabCopy": _window.Grab.CopyText(Str(msg, "id")); break;
                case "grabCopyImage": await _window.Grab.CopyImageAsync(Str(msg, "id")); break;
                case "grabSave": if (_window.Grab.SaveImage(Str(msg, "id")) is { } saved) MainWindow.ShowInFolder(saved); break;
                case "grabDelete": _window.Grab.Delete(Str(msg, "id")); break;
                case "grabClear": _window.Grab.Clear(); break;
                case "grabArabic": await _window.Grab.AddArabicAsync(); break;
                case "copyDiagnostics":
                    var gpu = await Task.Run(() => SystemMonitor.Read().GpuName);
                    _session.CopyLocal(Log.Diagnostics(_web.CoreWebView2?.Environment.BrowserVersionString, gpu));
                    break;
                case "openLogs":
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Log.FolderPath}\"") { UseShellExecute = true });
                    break;
                case "micToggle": _window.Mic.Toggle(); break;
                case "micRecording": _window.Mic.Pause(msg?["on"]?.GetValue<bool>() ?? false); break;
                case "micHotkey":
                    _window.Mic.Pause(false);
                    _window.Mic.SetHotkey(msg?["mods"]?.GetValue<uint>() ?? 0, msg?["vk"]?.GetValue<uint>() ?? 0, Str(msg, "label"));
                    break;
                case "micClearHotkey": _window.Mic.ClearHotkey(); break;
                case "micSet":
                    var micValue = msg?["value"];
                    _window.Mic.Set(Str(msg, "key"), new JsonElementLike(
                        micValue is JsonValue v && v.TryGetValue<bool>(out var b) && b, micValue?.ToString() ?? ""));
                    break;
                case { } fl when fl.StartsWith("fl", StringComparison.Ordinal): await OnFilesAsync(fl, msg); break;
                case { } lyrics when lyrics.StartsWith("ly", StringComparison.Ordinal): await OnLyricsAsync(lyrics, msg); break;
                case { } sort when sort.StartsWith("dl", StringComparison.Ordinal): await OnSorterAsync(sort, msg); break;
                case "gitRefresh": await _window.Git.RefreshAsync(); break;
                case "gitFetchAll": await _window.Git.RefreshAsync(fetch: true); break;
                case "gitPullAll": await _window.Git.PullAllAsync(); break;
                case "gitFetch": await _window.Git.FetchAsync(Str(msg, "path")); break;
                case "gitPull": await _window.Git.PullAsync(Str(msg, "path")); break;
                case "gitPush": await _window.Git.PushAsync(Str(msg, "path")); break;
                case "gitStashPull": await _window.Git.StashPullAsync(Str(msg, "path")); break;
                case "gitFiles":
                    var gitPath = Str(msg, "path");
                    var files = await _window.Git.FilesAsync(gitPath);
                    Post(new { type = "gitFiles", path = gitPath, files = files.Select(f => new { code = f.Code, path = f.Path }) });
                    break;
                case "gbCandidate": _boost.AnswerCandidate(msg?["game"]?.GetValue<bool>() ?? false); break;
                case "gitOpen": _window.Git.Open(Str(msg, "path"), Str(msg, "how")); break;
                case "gitHide": _window.Git.Hide(Str(msg, "path")); break;
                case "gitUnhide": await _window.Git.UnhideAllAsync(); break;
                case "gitAuto": _window.Git.SetAutoFetch(msg?["on"]?.GetValue<bool>() ?? false); break;
                case "gitRemoveRoot": await _window.Git.RemoveRootAsync(Str(msg, "path")); break;
                case "gitAddRoot":
                    if (await _window.PickAnyFolderAsync() is { } gitRoot) await _window.Git.AddRootAsync(gitRoot);
                    break;
                case "mtScan": await _window.Maintenance.ScanAsync(); break;
                case "mtClean":
                    var cleanIds = msg?["ids"]?.AsArray().Select(n => n?.GetValue<string>()).OfType<string>().ToList() ?? [];
                    _window.Maintenance.SetSelected(cleanIds);
                    await _window.Maintenance.CleanAsync(cleanIds);
                    break;
                case "mtSelect":
                    _window.Maintenance.SetSelected(msg?["ids"]?.AsArray().Select(n => n?.GetValue<string>()).OfType<string>().ToList() ?? []);
                    break;
                case "mtAuto": _window.Maintenance.SetAutoDays(msg?["days"]?.GetValue<int>() ?? 0); break;
                case "mtRestorePoint": await _window.Maintenance.CreateRestorePointAsync(); break;
                case "mtTool": Maintenance.OpenTool(Str(msg, "name")); break;
                case { } tool when tool.StartsWith("ts") || tool.StartsWith("ap") || tool.StartsWith("in"): await OnToolsAsync(tool, msg); break;
                case { } capture when capture.StartsWith("cp"): await OnCaptureAsync(capture, msg); break;
                case { } translate when translate.StartsWith("tr"): await OnTranslateAsync(translate, msg); break;
                case { } question when question.StartsWith("ak"): await OnAskAsync(question, msg); break;
                case { } remote when remote.StartsWith("rc"): await OnRemoteAsync(remote, msg); break;
                case { } vault when vault.StartsWith("vt"): await OnVaultAsync(vault, msg); break;
                case { } info when info is "giOpen" or "giClose" or "giFind" or "giStop" or "giChoose" or "giSkip" or "giAuto" or "giShot" or "giLink": await OnGameInfoAsync(info, msg); break;
                case { } convert when convert.StartsWith("cv"): await OnConvertAsync(convert, msg); break;
                case { } wish when wish.StartsWith("wl"): await OnWishlistAsync(wish, msg); break;
                case { } drive when drive.StartsWith("dr") && drive != "drop": await OnDriveAsync(drive, msg); break;
                case { } account when account.StartsWith("acc"): await OnAccountAsync(account, msg); break;
                case "nbShow": PushNetBlock(); break;
                case "nbProgram":
                    if (await _window.PickProgramAsync() is { } program) await _window.NetBlock.BlockAsync(program);
                    break;
                case "nbFolder":
                    if (await _window.PickAnyFolderAsync() is { } programs) await _window.NetBlock.BlockAsync(programs);
                    break;
                case "nbAllow": await _window.NetBlock.AllowAsync(Str(msg, "path")); break;
                case "lfScan": await _window.Maintenance.ScanLeftoversAsync(); break;
                case "lfRecycle":
                    var lfPaths = msg?["paths"]?.AsArray().Select(n => n?.GetValue<string>()).OfType<string>().ToList() ?? [];
                    await _window.Maintenance.RecycleLeftoversAsync(lfPaths);
                    break;
                case "lfOpen": MainWindow.ShowInFolder(Str(msg, "path")); break;
                case "gamesScan": await _window.Games.ScanAsync(msg?["again"]?.GetValue<bool>() ?? false); break;
                case "gamesAdd":
                    if (await _window.PickProgramAsync() is { } gameExe) _boost.AddGame(gameExe);
                    break;
                case "gamesHide": _window.Games.Hide(Str(msg, "key"), msg?["on"]?.GetValue<bool>() ?? false); break;
                case "gamesOpen": _window.Games.OpenFolder(Str(msg, "key")); break;
                case "gamesPlay":
                    if (Game(msg) is { } play && _window.Games.Play(play) is { } notStarted) Post(new { type = "gameError", text = notStarted });
                    break;
                case "gamesMaxList":
                    if (Game(msg) is { } wantsMax)
                    {
                        var background = await _boost.BackgroundAppsAsync(wantsMax);
                        Post(new { type = "gameMax", key = wantsMax.Key, apps = background.Select(b => new { id = b.App.Id, name = b.App.Name, category = b.App.Category, icon = b.App.Icon, memory = b.App.Memory, keep = b.Keep }) });
                    }
                    break;
                case "gamesMax":
                    if (Game(msg) is { } max)
                    {
                        List<string> Ids(string name) => msg?[name]?.AsArray().Select(n => n?.GetValue<string>()).OfType<string>().ToList() ?? [];
                        var (quit, maxError) = await _boost.PlayMaxAsync(_window.Games.Start(max)?.Target is { } opens && InstalledGames.IsProgram(opens) ? max with { Exe = opens } : max, Ids("close"), Ids("keep"), () => _window.Games.Play(max));
                        if (quit) { _window.Quit(); return; }
                        Post(new { type = "gameMaxEnded", text = maxError });
                    }
                    break;
                case "gamesPickExe":
                    if (Game(msg) is { } mine && await _window.PickProgramAsync() is { } playExe) _window.Games.SetProgram(mine.Key, playExe);
                    break;
                case "gamesForgetExe": _window.Games.SetProgram(Str(msg, "key"), null); break;
                case "artFind":
                    if (Game(msg) is { } wanted) _ = FindArtAsync(wanted, Str(msg, "kind"), Str(msg, "text"));
                    break;
                case "artStop": _window.Games.Art.StopFinding(); break;
                case "artPick":
                    if (Game(msg) is { } picked)
                        Post(new { type = "artPicked", key = picked.Key, error = await _window.Games.Art.PickAsync(picked.Key, msg?["id"]?.GetValue<int>() ?? -1) });
                    break;
                case "artFile":
                    if (Game(msg) is { } own && await _window.PickArtworkAsync() is { } ownFile)
                        Post(new { type = "artPicked", key = own.Key, error = await _window.Games.Art.UseFileAsync(own.Key, Str(msg, "kind"), ownFile) });
                    break;
                case "artAuto":
                    if (Game(msg) is { } auto)
                    {
                        _window.Games.Art.Unpick(auto.Key, Str(msg, "kind"));
                        _ = _window.Games.ScanAsync();
                    }
                    break;
                case "artOnline": await _window.Games.SetArtOnlineAsync(msg?["on"]?.GetValue<bool>() ?? true); break;
                case "artKey": Post(new { type = "artKey", error = await _window.Games.SetKeyAsync(Str(msg, "value")) }); break;
                case "artKeyPage": Process.Start(new ProcessStartInfo("https://www.steamgriddb.com/profile/preferences") { UseShellExecute = true }); break;
                case "gbScan": await _boost.ScanAsync(); break;
                case "gbClose":
                    var ids = msg?["ids"]?.AsArray().Select(n => n?.GetValue<string>()).OfType<string>().ToList() ?? [];
                    await _boost.CloseAsync(ids, force: msg?["force"]?.GetValue<bool>() ?? false);
                    break;
                case "gbReopen": await _boost.ReopenAsync(); break;
                case "gbBoostNow": await _boost.BoostNowAsync(); break;
                case "gbRestorePlan": await _boost.RestorePowerPlanAsync(); break;
                case "gbAddGame": _boost.AddGameFromScan(Str(msg, "id")); break;
                case "gbRemoveGame": _boost.RemoveGame(Str(msg, "path")); break;
                case "gbGameApps":
                    var gameIds = msg?["ids"] is JsonArray arr
                        ? arr.Select(n => n?.GetValue<string>()).OfType<string>().ToList()
                        : null;
                    _boost.SetGameApps(Str(msg, "path"), gameIds);
                    break;
                case "gbSet":
                    var flag = msg?["value"]?.GetValue<bool>() ?? false;
                    switch (Str(msg, "key"))
                    {
                        case "auto": _boost.AutoBoost = flag; break;
                        case "autoReopen": _boost.AutoReopen = flag; break;
                        case "highPerf": _boost.HighPerformance = flag; break;
                        case "highPriority": _boost.HighPriority = flag; break;
                        case "keepCores": _boost.KeepCoresAwake = flag; break;
                    }
                    break;
                case "gbForget": _boost.ForgetClosed(); break;
                case "pickFiles": await _window.PickFilesAsync(); break;
                case "pickFolder": await _window.PickFolderAsync(); break;
                case "openFolder": _window.OpenReceiveFolder(); break;
                case "clear": _session.ClearFinished(); break;
                case "cancelTransfer": if (FindTransfer(msg) is { } tc) _session.CancelTransfer(tc); break;
                case "openTransfer": if (FindTransfer(msg)?.FilePath is { } po) MainWindow.OpenFile(po); break;
                case "showTransfer": if (FindTransfer(msg)?.FilePath is { } ps) MainWindow.ShowInFolder(ps); break;
                case "clipCopy": _session.CopyClip(Str(msg, "id")); break;
                case "clipPin": _session.PinClip(Str(msg, "id")); break;
                case "clipDelete": _session.DeleteClip(Str(msg, "id")); break;
                case "clipClear": _session.ClearClips(); break;
                case "deviceForget": _session.ForgetDevice(Str(msg, "name")); _session.ForgetStatus(Str(msg, "name")); break;
                case "statusForget": _session.ForgetStatus(Str(msg, "name")); break;
                case "deviceDisconnect": _session.Disconnect(Str(msg, "name")); break;
                case "cdSave": if (msg?["event"] is JsonObject countdown) _session.Countdowns.Put(countdown); break;
                case "cdDelete": _session.Countdowns.Delete((msg?["ids"] as JsonArray ?? []).Select(i => i?.GetValue<string>() ?? "")); break;
                case "cdAlerts": _session.Countdowns.SetAlerts(msg?["on"]?.GetValue<bool>() ?? true); break;
                case "upCheck": await _window.Updater.CheckAsync(); break;
                case "upInstall": await _window.Updater.UpdateAsync(_window.RestartInto); break;
                case "upSkip": _window.Updater.Skip(); break;
                case "upPage": _window.Updater.OpenPage(); break;
                case "upAuto": _window.Updater.Auto = msg?["on"]?.GetValue<bool>() ?? true; break;
                case "rfList":
                {
                    var rfPeer = Str(msg, "name");
                    var rfPath = Str(msg, "path");
                    try
                    {
                        var (shown, entries, note) = await _session.ListRemoteAsync(rfPeer, rfPath);
                        Post(new { type = "remoteFiles", peer = rfPeer, path = shown, entries, note });
                    }
                    catch (Exception ex) { Post(new { type = "remoteFiles", peer = rfPeer, path = rfPath, error = ex.Message }); }
                    break;
                }
                case "rfFetch":
                {
                    var rfPeer = Str(msg, "name");
                    var rfPath = Str(msg, "path");
                    try
                    {
                        await _session.FetchRemoteAsync(rfPeer, rfPath);
                        Post(new { type = "remoteFetch", peer = rfPeer, path = rfPath, ok = true });
                    }
                    catch (Exception ex) { Post(new { type = "remoteFetch", peer = rfPeer, path = rfPath, error = ex.Message }); }
                    break;
                }
                case "pickReceiveFolder": await _window.PickReceiveFolderAsync(); break;
                case "resetReceiveFolder": _session.SetReceiveDirectory(null); break;
                case "copyClip": _session.CopyLastClip(); break;
                case "dismissError": _session.LastError = null; break;
                case "forgetPaired": _session.ForgetPairedDevices(); break;
                case "set":
                    var key = msg?["key"]?.GetValue<string>();
                    var value = msg?["value"];
                    if (key == "theme")
                    {
                        _session.Theme = value?.ToString() == "black" ? "black" : "dark";
                        Schedule();
                        break;
                    }
                    if (key == "accent")
                    {
                        _session.Accent = Accents.Known(value?.ToString());
                        Schedule();
                        break;
                    }
                    if (key == "sidebar")
                    {
                        _session.Sidebar = SidebarLayout.Known(value?.ToString());
                        Schedule();
                        break;
                    }
                    if (key == "home")
                    {
                        _session.Home = SidebarLayout.Known(value?.ToString());
                        Schedule();
                        break;
                    }
                    if (key == "tempAlert")
                    {
                        _session.TempAlert = int.TryParse(value?.ToString(), out var limit) ? Math.Clamp(limit, 0, 100) : 0;
                        Schedule();
                        break;
                    }
                    var on = value?.GetValue<bool>() ?? false;
                    switch (key)
                    {
                        case "clipboardSync": _session.ClipboardSync = on; break;
                        case "allowPower": _session.AllowPowerControl = on; break;
                        case "allowShots": _session.AllowScreenshots = on; break;
                        case "startWithWindows": _window.StartWithWindows = on; break;
                        case "notifications": _session.Notifications = on; break;
                        case "allowFiles": _session.AllowFiles = on; break;
                        case "onboarded": _session.Onboarded = on; break;
                        case "filesEverywhere": _session.FilesEverywhere = on; break;
                    }
                    Schedule();
                    break;
            }
        }
        catch (Exception ex) { _session.LastError = ex.Message; }
    }

    /// The backup picked in Settings › Backup, until it's confirmed.
    private JsonObject? _restore;

    private JsonObject MakeBackup(JsonNode? msg) => MakeBackup(msg, _session.DeviceName, _window.StartWithWindows);

    private static JsonObject MakeBackup(JsonNode? msg, string pc, bool startWithWindows) =>
        SetupBackup.Make(AppPaths.Data, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), pc, startWithWindows, msg?["page"] as JsonObject);

    private static string Str(JsonNode? msg, string key) => msg?[key]?.GetValue<string>() ?? "";

    private DropTransfer? FindTransfer(JsonNode? msg)
    {
        var id = msg?["id"]?.GetValue<int>();
        return _session.Transfers.FirstOrDefault(t => RuntimeHelpers.GetHashCode(t) == id);
    }

    // MARK: C# → JS

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Thumbnails go once, in their own message, so the frequent state pushes stay small.
        if (sender is DropTransfer t && e.PropertyName == nameof(DropTransfer.Thumbnail)) { PushThumb(t); return; }
        Schedule();
    }

    private void PushThumb(DropTransfer t)
    {
        if (_ready && t.Thumbnail is { } src) Post(new { type = "thumb", id = RuntimeHelpers.GetHashCode(t), src });
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var item in e.NewItems?.OfType<INotifyPropertyChanged>() ?? []) Watch(item);
        foreach (var item in e.OldItems?.OfType<INotifyPropertyChanged>() ?? [])
            if (_watched.Remove(item)) item.PropertyChanged -= OnChanged;
        Schedule();
    }

    private void Watch(INotifyPropertyChanged item)
    {
        if (_watched.Add(item)) item.PropertyChanged += OnChanged;
    }

    private void Schedule()
    {
        if (!_window.DispatcherQueue.HasThreadAccess)
        {
            _window.DispatcherQueue.TryEnqueue(Schedule);
            return;
        }
        if (!_flush.IsRunning) _flush.Start();
    }

    private void PushState()
    {
        if (!_ready) return;
        var s = _session;
        var paired = s.PairedNames;
        Post(new
        {
            type = "state",
            receiveDefault = s.ReceiveDirectory == DropSession.DefaultReceiveDirectory,
            notifications = s.Notifications,
            theme = s.Theme,
            accent = s.Accent,
            sidebar = s.Sidebar,
            home = s.Home,
            version = Log.Version,
            onboarded = s.Onboarded,
            clips = s.ClipHistory.Select(c => new { id = c.Id, text = c.Text.Length > 2000 ? c.Text[..2000] : c.Text, from = c.From, time = c.Time.ToString("t"), pinned = c.Pinned }),
            device = s.DeviceName,
            receiveDir = s.ReceiveDirectory,
            ready = s.IsReady,
            error = s.LastError,
            devices = s.Devices.Select(p => new { name = p.Name, connected = p.IsConnected, connecting = p.IsConnecting, paired = paired.Contains(p.Name), files = s.CanBrowse(p.Name) }),
            // Last status from each iPhone (kept after it leaves): battery, storage, model…
            phones = s.PhoneStatuses.Select(kv => new
            {
                name = kv.Key,
                online = s.Devices.Any(d => d.Name == kv.Key && d.IsConnected),
                model = kv.Value.Model, os = kv.Value.Os, app = kv.Value.App,
                battery = kv.Value.Battery, charging = kv.Value.Charging, lowPower = kv.Value.LowPower, thermal = kv.Value.Thermal,
                storageFree = kv.Value.StorageFree, storageTotal = kv.Value.StorageTotal, library = kv.Value.Library,
                uptime = kv.Value.Uptime, call = kv.Value.Call, seen = new DateTimeOffset(kv.Value.Seen).ToUnixTimeMilliseconds(),
            }),
            transfers = s.Transfers.Select(t => new
            {
                id = RuntimeHelpers.GetHashCode(t),
                name = t.Name,
                peer = t.Peer,
                sending = t.IsSending,
                fraction = t.Fraction,
                size = t.Size,
                done = t.Done,
                speed = t.Speed,
                eta = t.Eta,
                hasFile = t.FilePath is not null,
                state = t.State.ToString().ToLowerInvariant(),
                status = t.StatusText,
            }),
            clipboardSync = s.ClipboardSync,
            lastClip = s.HasLastClip ? new { text = s.LastClipText, caption = s.LastClipCaption } : null,
            allowPower = s.AllowPowerControl,
            allowShots = s.AllowScreenshots,
            allowFiles = s.AllowFiles,
            filesEverywhere = s.FilesEverywhere,
            tempAlert = s.TempAlert,
            lastPower = s.LastPowerCommand,
            startWithWindows = _window.StartWithWindows,
        });
    }

    private async Task PushStatsAsync()
    {
        if (!_ready || _statsBusy) return;
        _statsBusy = true;
        try
        {
            var stats = await Task.Run(SystemMonitor.Read);
            Post(new { type = "stats", stats });
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        finally { _statsBusy = false; }
    }

    /// Name and picture for the account card; sent on start and when the picture changes.
    private async Task PushProfileAsync()
    {
        if (!_ready) return;
        var windows = await Profile.DisplayNameAsync();
        var name = _session.ProfileName is { Length: > 0 } chosen ? chosen : windows;
        var picture = await Profile.PictureAsync();
        Post(new { type = "profile", name, windows, picture, custom = Profile.HasCustomPicture });
    }

    /// Shows or hides the page's "drop to send" overlay for drags the window sees.
    public void ShowDrag(bool on)
    {
        if (!_ready || on == _dragShown) return;
        _dragShown = on;
        Post(new { type = "drag", on });
    }

    private bool _dragShown;

    private void PushAwake()
    {
        if (!_ready) return;
        var a = _window.Awake;
        Post(new { type = "awake", on = a.IsOn, mode = a.Mode, text = a.Description, screen = a.KeepScreenOn, hold = a.Hold is not null });
    }

    private void PushDisplays()
    {
        if (!_ready) return;
        var d = _window.Displays;
        Post(new
        {
            type = "displays",
            status = d.Status,
            list = d.List.Select(x => new { id = x.Id, name = x.Name, brightness = x.Brightness, contrast = x.Contrast, input = x.Input, primary = x.Primary, software = x.Software }),
            presets = d.PresetValuesByName.ToDictionary(p => p.Key, p => new { brightness = p.Value.Brightness, contrast = p.Value.Contrast }),
            inputs = Displays.Inputs.Select(i => new { code = i.Code, name = i.Name }),
        });
    }

    /// The page plays something out loud: the player in Files, or a video.
    public bool PlaysSound => _web.CoreWebView2?.IsDocumentPlayingAudio == true;

    /// Switches the page (Spotlight's "Open Grim › …" actions).
    public void Navigate(string page) => Post(new { type = "go", page });

    private void PushTalking(IReadOnlyList<string>? who) => _window.DispatcherQueue.TryEnqueue(() => { if (_ready) Post(new { type = "partyTalk", ids = who }); });
    private void PushPicture(string id, string picture) => _window.DispatcherQueue.TryEnqueue(() => { if (_ready) Post(new { type = "partyPicture", id, picture }); });

    private void PushMusicBot()
    {
        if (!_ready) return;
        var m = _window.MusicBot;
        Post(new
        {
            type = "musicbot", configured = m.Configured, cloud = m.CloudReady, online = m.Online, running = m.Running,
            busy = m.Busy, error = m.Error, auto = m.AutoStart, panel = m.PanelUrl, folder = m.FilesFolder, fetching = m.Fetching,
            awake = m.KeepAwake, health = m.Health, outdated = m.CloudOutdated, updating = m.Updating,
            state = m.State, profiles = m.Profiles, log = m.LogLines.TakeLast(80),
            dev = new
            {
                emulator = m.Device.Emulator, index = m.Device.Index, device = m.Device.Device, iphone = m.Device.IphoneHost,
                instances = m.MumuInstances.Select(x => new { index = x.Index, name = x.Name }),
            },
            party = new
            {
                signedIn = m.Party.SignedIn, name = m.Party.Name, auto = m.Party.Auto, follow = m.Party.Follow, wake = m.Party.Wake, state = m.Party.Now.State, text = m.Party.Now.Text,
                people = m.Party.People.Select(p => new { id = p.Id, name = p.Name, platform = p.Platform, hears = p.Hears, me = p.Me }),
                rooms = m.Party.Now.Rooms.Select(r => new { id = r.Id, title = r.Title, members = r.Members }),
            },
        });
    }

    private void PushDiscordMusic()
    {
        if (!_ready) return;
        var d = _window.DiscordMusic;
        Post(new
        {
            type = "discordmusic", token = d.HasToken, on = d.IsOn, phase = d.Phase, detail = d.Detail, failed = d.Failed,
            awake = d.KeepAwake, helper = d.HasHelper, memory = d.Memory, state = d.State, log = d.LogLines.TakeLast(80),
        });
    }

    private void PushSpeaker()
    {
        if (!_ready) return;
        var s = _window.Speaker;
        Post(new
        {
            type = "speaker", supported = s.Supported, busy = s.Busy, status = s.Status, connected = s.ConnectedId,
            auto = s.AutoConnect, last = s.LastDevice,
            devices = s.Devices.Select(d => new { id = d.Key, name = d.Value }),
        });
    }

    private void PushSpotlight()
    {
        if (!_ready) return;
        var s = _window.Spotlight;
        Post(new { type = "spot", hotkey = s.Hotkey, error = s.HotkeyError, files = s.SearchFiles, filesAvailable = s.FileSearchAvailable,
                   shelfEdge = _window.Shelf.EdgeZone, shelfCount = _window.Shelf.Count,
                   pins = s.Pins.Select(p => new
                   {
                       id = p.Id, title = p.Title, exists = s.PinExists(p),
                       kind = p.Id.Split(':')[0] switch { "app" => "App", "cmd" => "Action", "url" => "Link", "run" => "Command", _ => "File or folder" },
                   }) });
    }

    private void PushGrab()
    {
        if (!_ready) return;
        var g = _window.Grab;
        Post(new
        {
            type = "grab",
            hotkey = g.Settings.Key == 0 ? null : g.Settings.Label,
            error = g.HotkeyError,
            status = g.Status,
            languages = TextGrab.Languages,
            hasArabic = TextGrab.HasArabic,
            history = g.History.Select(h => new { id = h.Id, text = h.Text, language = h.Language, thumb = h.Thumbnail, time = h.Time.ToString("t") }),
        });
    }

    private void PushMic()
    {
        if (!_ready) return;
        var m = _window.Mic;
        var c = m.Settings;
        Post(new
        {
            type = "mic", muted = m.IsMuted, count = m.Count, hotkey = c.Key == 0 ? null : c.Label, error = m.HotkeyError,
            allMics = c.AllMics, badge = c.Badge, badgePosition = c.BadgePosition, sound = c.Sound,
        });
    }

    private void PushCountdowns()
    {
        if (!_ready) return;
        var c = _session.Countdowns;
        Post(new
        {
            type = "countdowns",
            events = c.Events,
            alerts = c.Alerts,
            peers = c.Peers.Values.OrderByDescending(p => p.At).Select(p => new { name = p.Name, at = new DateTimeOffset(p.At).ToUnixTimeMilliseconds() }),
        });
    }

    private void PushUpdate()
    {
        if (!_ready) return;
        var u = _window.Updater;
        Post(new
        {
            type = "update",
            current = Updater.CurrentVersion,
            auto = u.Auto,
            busy = u.Busy,
            status = u.Status,
            progress = u.Progress,
            checkedAt = u.CheckedAt?.ToString("t"),
            selfUpdate = Updater.CanSelfUpdate,
            autoInstall = Updater.CanAutoInstall,
            ready = u.Ready,
            waiting = u.Waiting,
            installed = AppInstall.IsInstalled ? AppInstall.Folder : null,
            available = u.Available is { } r ? new { version = r.Version, title = r.Title, notes = r.Notes, page = r.Page } : null,
        });
    }

    private void PushGit()
    {
        if (!_ready) return;
        var g = _window.Git;
        Post(new
        {
            type = "git",
            busy = g.Busy,
            result = g.Result,
            gitVersion = g.GitVersion,
            gitMissing = g.GitMissing,
            checkedAt = g.CheckedAt?.ToString("t"),
            autoFetch = g.AutoFetch,
            hidden = g.HiddenCount,
            roots = g.Roots,
            repos = g.Repos.Select(r => new
            {
                path = r.Path, name = r.Name, branch = r.Branch, upstream = r.Upstream,
                ahead = r.Ahead, behind = r.Behind, changed = r.Changed, untracked = r.Untracked, conflicts = r.Conflicts,
                lastCommit = r.LastCommit, lastWhen = r.LastWhen, web = r.WebUrl is not null, sln = r.Solution is not null,
                error = r.Error, busy = r.Busy, note = r.Note,
            }),
        });
    }

    private void PushNetBlock()
    {
        if (!_ready) return;
        var n = _window.NetBlock;
        Post(new
        {
            type = "netblock", busy = n.Busy, result = n.Result, failed = n.Failed, firewallOff = NetBlock.FirewallOff(),
            items = NetBlock.List().Select(b => new { path = b.Path, name = b.Name, programs = b.Programs, folder = b.Folder, grim = b.Grim }),
        });
    }

    private void PushMaintenance()
    {
        if (!_ready) return;
        var m = _window.Maintenance;
        Post(new
        {
            type = "maint",
            busy = m.Busy,
            result = m.Result,
            scanned = m.ScannedAt?.ToString("t"),
            autoDays = m.AutoDays,
            lastRun = m.LastRun?.ToString("d MMM, t"),
            lastRestorePoint = m.LastRestorePoint?.ToString("d MMM yyyy, t"),
            restoreAgeDays = m.LastRestorePoint is { } lr ? (int)(DateTime.Now - lr).TotalDays : (int?)null,
            freedTotal = m.FreedTotal,
            selected = m.Selected,
            leftovers = m.LeftoverList.Select(l => new
            {
                path = l.Path, name = l.Name, where = l.Where, size = l.Size, admin = l.NeedsAdmin,
                lastUsed = l.LastUsed.ToString("d MMM yyyy"),
            }),
            leftoverStatus = m.LeftoverStatus,
            leftoversScanned = m.LeftoversScanned,
            items = m.Items.Select(i => new
            {
                id = i.Id, name = i.Name, description = i.Description, note = i.Note, safe = i.Safe,
                size = i.Size, files = i.Files, blocked = i.Blocked, hasSize = i.HasSize,
            }),
        });
    }

    /// Game Boost has its own message (with icons), sent only when it changes.
    private void PushBoost()
    {
        if (!_ready) return;
        Post(new
        {
            type = "boost",
            busy = _boost.Busy,
            scanned = _boost.ScannedAt?.ToString("t"),
            result = _boost.Result,
            ramUsed = _boost.RamUsed,
            ramTotal = _boost.RamTotal,
            system = _boost.SystemCount,
            stillOpen = _boost.StillOpen,
            apps = _boost.Apps.Select(a => new
            {
                id = a.Id, name = a.Name, category = a.Category, note = a.Note,
                kind = a.Kind.ToString().ToLowerInvariant(),
                memory = a.Memory, cpu = a.Cpu, processes = a.Processes, window = a.HasWindow, icon = a.Icon,
            }),
            closed = _boost.Closed.Select(c => new { name = c.Name, canReopen = c.CanReopen, memory = c.Memory }),
            auto = _boost.AutoBoost,
            autoReopen = _boost.AutoReopen,
            highPerf = _boost.HighPerformance,
            highPriority = _boost.HighPriority,
            keepCores = _boost.KeepCoresAwake,
            gamePreset = _boost.GamePreset,
            candidate = _boost.Candidate?.Name,
            planSwitched = _boost.PowerPlanSwitched,
            powerNote = _boost.PowerNote,
            activeGame = _boost.ActiveGame,
            games = _boost.Games.Select(g => new
            {
                path = g.Path,
                name = g.Name,
                close = g.Close?.Count,
                ids = g.Close,
                playing = string.Equals(g.Path, _boost.ActiveGamePath, StringComparison.OrdinalIgnoreCase),
            }),
        });
    }

    private LibraryGame? Game(JsonNode? msg) => _window.Games.Games.FirstOrDefault(g => g.Key == Str(msg, "key"));

    private static string ArtUrl(string file) => $"https://{ArtHost}/{file}";

    private Task FindArtAsync(LibraryGame game, string kind, string text) => !ArtKind.All.Contains(kind) ? Task.CompletedTask
        : _window.Games.Art.FindAsync(_window.Games.Details.As(game), kind, text, (items, busy, note) => Post(new
        {
            type = "artFound", key = game.Key, kind, busy, note,
            items = items.Select(c => new { id = c.Id, url = ArtUrl(c.File), title = c.Image.Title, source = c.Image.Source, author = c.Image.Author }),
        }));

    private void PushGames()
    {
        if (!_ready) return;
        var games = _window.Games;
        Post(new
        {
            type = "games",
            busy = games.Busy,
            waiting = games.Waiting,
            scanned = games.ScannedAt is not null,
            artwork = new { busy = games.Art.Busy, problem = games.Art.Problem, online = games.Art.Online, key = games.HasKey },
            games = games.Games.Select(g => new
            {
                key = g.Key, source = g.Source, name = g.Name, icon = games.Icon(g), boost = g.BoostPath,
                art = ArtKind.All.Select(kind => (kind, art: games.Art.Get(g.Key, kind))).Where(a => a.art is not null)
                             .ToDictionary(a => a.kind, a => new { url = ArtUrl(a.art!.File), source = a.art.Source, author = a.art.Author, picked = games.Art.IsPicked(g.Key, a.kind) }),
                played = g.Played?.ToUnixTimeMilliseconds(), playing = games.IsPlaying(g), hidden = g.Hidden,
                start = games.Start(g)?.Label, exePicked = games.HasProgram(g.Key),
            }),
        });
    }

    private void Post(object message)
    {
        void Send()
        {
            try { _web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json)); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        }
        if (_window.DispatcherQueue.HasThreadAccess) Send();
        else _window.DispatcherQueue.TryEnqueue(Send);
    }

    public void Dispose()
    {
        _flush.Stop();
        _statsTimer.Stop();
        StopAccount();
        _boost.Changed -= PushBoost;
        _window.Games.Changed -= PushGames;
        _window.Games.Details.Changed -= PushGameInfo;
        _window.Games.Wishlist.Changed -= PushWishlist;
        _window.Maintenance.Changed -= PushMaintenance;
        _window.NetBlock.Changed -= PushNetBlock;
        _window.Git.Changed -= PushGit;
        _window.Files.Changed -= PushFiles;
        _window.Files.Folder.Changed -= PushFolder;
        ListenToChanges(false);
        ListenToTools(false);
        _window.Converter.Changed -= PushConverter;
        ListenToCapture(false);
        _window.Remote.Changed -= PushRemote;
        _window.Translate.Changed -= PushTranslate;
        _window.Ask.Changed -= PushAsk;
        ListenToVault(false);
        _window.Updater.Changed -= PushUpdate;
        _window.Spotlight.Changed -= PushSpotlight;
        _window.Shelf.Changed -= PushSpotlight;
        _window.Speaker.Changed -= PushSpeaker;
        _window.MusicBot.Changed -= PushMusicBot;
        _window.MusicBot.Party.Talking -= PushTalking;
        _window.MusicBot.Party.Picture -= PushPicture;
        _window.DiscordMusic.Changed -= PushDiscordMusic;
        _window.Mic.Changed -= PushMic;
        _window.Grab.Changed -= PushGrab;
        _window.Awake.Changed -= PushAwake;
        _window.PowerTimer.Changed -= PushPowerTimer;
        _window.Displays.Changed -= PushDisplays;
        _session.Countdowns.Changed -= PushCountdowns;
        _session.PropertyChanged -= OnChanged;
        _session.StatusChanged -= Schedule;
        _session.Devices.CollectionChanged -= OnCollectionChanged;
        _session.Transfers.CollectionChanged -= OnCollectionChanged;
        _session.ClipHistory.CollectionChanged -= OnCollectionChanged;
        foreach (var item in _watched) item.PropertyChanged -= OnChanged;
        _watched.Clear();
        foreach (var t in _invites.Values) t.TrySetResult(InviteAnswer.Decline);
    }
}
