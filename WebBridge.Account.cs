using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Drop;

/// The account view (Web\js\account.js): signing in, and the setup that follows to every PC (SetupSync.cs, OwnAccount.cs).
///   C# → JS: {type:"account"}, {type:"accountIn", problem, recovery} when signing in ended
///   JS → C#: commands that begin with acc.
public sealed partial class WebBridge
{
    private static readonly TimeSpan SyncEvery = TimeSpan.FromMinutes(5);

    private OwnAccount? _account;
    private SetupSync? _sync;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _syncTimer;
    private bool _signingIn;
    private CancellationTokenSource? _google;      // while the browser is open for it
    private string? _googleAs;                     // the Google account that's connected

    /// Once, when the page is there: what the page remembers is part of the setup.
    private void StartAccount()
    {
        if (_sync is null)
        {
            _account = new OwnAccount(new HttpClient { Timeout = TimeSpan.FromMinutes(5) }, AppPaths.File("account.bin"),
                data => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser),
                data => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser));
            _window.Games.DetailSources.HasService = () => _account.SignedIn;
            _window.Games.DetailSources.Service = _account.GamesAsync;
            StartDrive(_account);
            _sync = new SetupSync(_account, AppPaths.File("sync.json"), MakeForSyncAsync);
            if (SetupBackup.Error is not null) _sync.Forget();        // it was noted as loaded, but couldn't be put in place
            _sync.Changed += PushAccount;
            _sync.Changed += TellOffer;
            _syncTimer = _window.DispatcherQueue.CreateTimer();
            _syncTimer.Interval = TimeSpan.FromSeconds(5);
            _syncTimer.Tick += (timer, _) => { timer.Interval = SyncEvery; if (_account.SignedIn && !_sync.Busy) _ = _sync.CheckAsync(); };
            _syncTimer.Start();
        }
        PushAccount();
        PushDrive();
        PushDriveSongs();
    }

    private void StopAccount()
    {
        StopDrive();
        _syncTimer?.Stop();
        if (_sync is not null) { _sync.Changed -= PushAccount; _sync.Changed -= TellOffer; }
    }

    private string? _told;

    /// With the window hidden, Windows says that another PC's change waits here. Once for each change.
    private void TellOffer()
    {
        if (_sync is not { Busy: false, PutOff: false, Offer: { } offer } || _told == offer.Online.Revision) return;
        _told = offer.Online.Revision;
        _window.Notify("Your setup changed on another PC", $"Click to accept or decline the changes{(offer.Online.Pc == "" ? "" : $" from {offer.Online.Pc}")}.", _window.ShowWindow);
    }

    private async Task<JsonObject> MakeForSyncAsync()
    {
        var page = JsonNode.Parse(await _web.CoreWebView2.ExecuteScriptAsync("pageMemory()")) as JsonObject
            ?? throw new InvalidDataException("Grim's page isn't ready yet.");
        var ask = new JsonObject { ["page"] = page };
        var (pc, withWindows) = (_session.DeviceName, _window.StartWithWindows);
        return await Task.Run(() => MakeBackup(ask, pc, withWindows));                     // pictures can be big
    }

    private void PushAccount()
    {
        if (!_ready) return;
        Post(new
        {
            type = "account",
            name = _account?.Name,
            address = _account?.Address,
            signedIn = _account?.SignedIn == true,
            signingIn = _signingIn,
            google = _account?.SignedIn == true ? _googleAs : null,
            busy = _sync?.Busy == true,
            step = _sync?.Step,
            here = _session.DeviceName,
            problem = _sync?.Problem,
            at = _sync?.At?.LocalDateTime.ToString("g"),
            offer = _sync?.Offer is { } o ? new { pc = o.Online.Pc, made = o.Online.Made.LocalDateTime.ToString("f"), first = o.First, changes = o.Changes.Select(c => new { part = c.Part, who = c.Who, combined = c.Combined }), revision = o.Online.Revision, putOff = _sync.PutOff } : null,
        });
    }

    private async Task OnAccountAsync(string cmd, JsonNode? msg)
    {
        if (_account is not { } account || _sync is not { } sync) return;
        switch (cmd)
        {
            case "accSignIn":
            case "accCreate":
            case "accRecover":
            case "accGoogle":
            case "accGoogleCreate":
            case "accGoogleConnect":
                if (_signingIn || account.SignedIn != (cmd == "accGoogleConnect")) break;
                _signingIn = true;
                PushAccount();
                string? problem = null, recovery = null;
                var made = false;
                try
                {
                    var (address, name, password) = (Str(msg, "address"), Str(msg, "name"), Str(msg, "password"));
                    if (cmd.StartsWith("accGoogle"))
                    {
                        using var stop = _google = new CancellationTokenSource();
                        void Browser(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
                        if (cmd == "accGoogle") await account.SignInWithGoogleAsync(address, _session.DeviceName, Browser, stop.Token);
                        else if (cmd == "accGoogleConnect") await account.ConnectGoogleAsync(password, _session.DeviceName, Browser, stop.Token);
                        else await account.CreateWithGoogleAsync(address, Str(msg, "code"), _session.DeviceName, Browser, code => recovery = code, stop.Token);
                    }
                    else
                    {
                        if (cmd == "accCreate") await account.CreateAsync(address, name, password, Str(msg, "code"), code => recovery = code, CancellationToken.None);
                        if (cmd == "accRecover") await account.RecoverAsync(address, name, Str(msg, "code"), password, code => recovery = code, CancellationToken.None);
                        made = true;
                        await account.SignInAsync(address, name, password, _session.DeviceName, CancellationToken.None);
                    }
                }
                catch (OperationCanceledException) when (_google is { IsCancellationRequested: true }) { problem = ""; }
                catch (Exception ex)
                {
                    Log.Warn("sync", $"Sign-in failed: {ex.GetType().Name}");
                    if (ex is AccountException && !made && cmd is "accCreate" or "accRecover") recovery = null;       // refused, so the new code never counted
                    problem = ex is AccountException ? ex.Message : "The account service can't be reached. Check the address and your internet.";
                }
                _signingIn = false;
                _google = null;
                if (cmd.StartsWith("accGoogle") && problem != "") _window.ShowWindow();              // the browser is in front
                PushAccount();
                Post(new { type = "accountIn", problem, recovery, google = cmd == "accGoogleCreate", connected = cmd == "accGoogleConnect" });
                if (problem is not null) break;
                await LookAtGoogleAsync(account);
                await sync.CheckAsync();
                break;
            case "accGoogleStop": _google?.Cancel(); break;
            case "accLook": await LookAtGoogleAsync(account); break;
            case "accGoogleOff":
                try { await account.DisconnectGoogleAsync(CancellationToken.None); }
                catch (Exception ex) { Post(new { type = "mbReply", text = $"⚠ {(ex is AccountException ? ex.Message : "Your account can't be reached. Try again.")}" }); }
                await LookAtGoogleAsync(account);
                break;
            case "accSignOut": _googleAs = null; sync.Forget(); await account.SignOutAsync(); PushAccount(); break;
            case "accSync": if (account.SignedIn && !sync.Busy) await sync.CheckAsync(); break;
            case "accNotNow": sync.NotNow(); break;
            case "accDelete":
                await sync.DeleteOnlineAsync();
                if (sync.Problem is null) { sync.Forget(); await account.SignOutAsync(); }        // signed in, it would save again
                PushAccount();
                break;
            case "accAccept":
                if (WhyNotRestore() is { } why) { Post(new { type = "accountBusy", text = why }); break; }
                var before = await MakeForSyncAsync();
                JsonObject? fresh = null;
                string[] take = [.. (msg?["take"] as JsonArray ?? []).Select(p => p!.GetValue<string>())];
                if (await sync.AcceptAsync(Str(msg, "revision"), take, setup => StageRestore(fresh = setup, before))) RestartWith(fresh!);
                break;
        }
    }

    private async Task LookAtGoogleAsync(OwnAccount account)
    {
        if (account.SignedIn)
            try { _googleAs = await account.GoogleAsync(CancellationToken.None); }
            catch (Exception ex) { Log.Quiet(ex); }
        PushAccount();
    }

    private string? WhyNotRestore() =>
        _session.Transfers.Any(t => t.IsActive) ? "⚠ Files are being sent. Restore when they're done, because Grim restarts." : null;

    /// Puts a setup in place by restarting Grim. `before` is kept as a file.
    private void Restore(JsonObject setup, JsonObject before)
    {
        StageRestore(setup, before);
        RestartWith(setup);
    }

    private static void StageRestore(JsonObject setup, JsonObject before)
    {
        SetupBackup.Write(AppPaths.File("before-restore" + SetupBackup.Extension), before.ToJsonString());
        SetupBackup.Stage(setup, AppPaths.Data);
    }

    private void RestartWith(JsonObject setup)
    {
        if (SetupBackup.Flag(setup, "startWithWindows") is { } withWindows && withWindows != _window.StartWithWindows) _window.StartWithWindows = withWindows;
        _window.RestartInto(Environment.ProcessPath!);
    }
}
