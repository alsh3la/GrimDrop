using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Drop;

/// Settings › Account (Web\js\account.js): signing in, and the setup that follows to every PC (SetupSync.cs, OwnAccount.cs).
///   C# → JS: {type:"account"}, {type:"accountIn", problem, recovery} when signing in ended
///   JS → C#: commands that begin with acc.
public sealed partial class WebBridge
{
    private static readonly TimeSpan SyncEvery = TimeSpan.FromMinutes(5);

    private OwnAccount? _account;
    private SetupSync? _sync;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _syncTimer;
    private bool _signingIn;

    /// Once, when the page is there: what the page remembers is part of the setup.
    private void StartAccount()
    {
        if (_sync is null)
        {
            _account = new OwnAccount(new HttpClient { Timeout = TimeSpan.FromMinutes(5) }, AppPaths.File("account.bin"),
                data => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser),
                data => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser));
            _sync = new SetupSync(_account, AppPaths.File("sync.json"), MakeForSyncAsync);
            if (SetupBackup.Error is not null) _sync.Forget();        // it was noted as loaded, but couldn't be put in place
            _sync.Changed += PushAccount;
            _syncTimer = _window.DispatcherQueue.CreateTimer();
            _syncTimer.Interval = TimeSpan.FromSeconds(5);
            _syncTimer.Tick += (timer, _) => { timer.Interval = SyncEvery; if (_account.SignedIn && !_sync.Busy) _ = _sync.CheckAsync(); };
            _syncTimer.Start();
        }
        PushAccount();
    }

    private void StopAccount()
    {
        _syncTimer?.Stop();
        if (_sync is not null) _sync.Changed -= PushAccount;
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
            busy = _sync?.Busy == true,
            problem = _sync?.Problem,
            at = _sync?.At?.LocalDateTime.ToString("g"),
            offer = _sync?.Offer is { } o ? new { pc = o.Online.Pc, made = o.Online.Made.LocalDateTime.ToString("f"), why = o.Why, revision = o.Online.Revision, putOff = _sync.PutOff } : null,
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
                if (_signingIn || account.SignedIn) break;
                _signingIn = true;
                PushAccount();
                string? problem = null, recovery = null;
                var made = false;
                try
                {
                    var (address, name, password) = (Str(msg, "address"), Str(msg, "name"), Str(msg, "password"));
                    if (cmd == "accCreate") await account.CreateAsync(address, name, password, Str(msg, "code"), code => recovery = code, CancellationToken.None);
                    if (cmd == "accRecover") await account.RecoverAsync(address, name, Str(msg, "code"), password, code => recovery = code, CancellationToken.None);
                    made = true;
                    await account.SignInAsync(address, name, password, _session.DeviceName, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    Log.Warn("sync", $"Sign-in failed: {ex.GetType().Name}");
                    if (ex is AccountException && !made) recovery = null;       // refused, so the new code never counted
                    problem = ex is AccountException ? ex.Message : "The account service can't be reached. Check the address and your internet.";
                }
                _signingIn = false;
                PushAccount();
                Post(new { type = "accountIn", problem, recovery });
                if (problem is null) await sync.CheckAsync();
                break;
            case "accSignOut": sync.Forget(); await account.SignOutAsync(); PushAccount(); break;
            case "accSync": if (account.SignedIn && !sync.Busy) await sync.CheckAsync(); break;
            case "accKeep": await sync.KeepMineAsync(); break;
            case "accNotNow": sync.NotNow(); break;
            case "accDelete":
                await sync.DeleteOnlineAsync();
                if (sync.Problem is null) { sync.Forget(); await account.SignOutAsync(); }        // signed in, it would save again
                PushAccount();
                break;
            case "accLoad":
                if (WhyNotRestore() is { } why) { Post(new { type = "mbReply", text = why }); break; }
                if (await sync.TakeAsync() is not { } taken) break;
                var before = await MakeForSyncAsync();
                Restore(taken.Setup, before, () => sync.Loaded(taken.Online));
                break;
        }
    }

    private string? WhyNotRestore() =>
        _session.Transfers.Any(t => t.IsActive) ? "⚠ Files are being sent. Restore when they're done, because Grim restarts." : null;

    /// Puts a setup in place by restarting Grim. `before` is kept as a file.
    private void Restore(JsonObject setup, JsonObject before, Action? staged = null)
    {
        SetupBackup.Write(AppPaths.File("before-restore" + SetupBackup.Extension), before.ToJsonString());
        SetupBackup.Stage(setup, AppPaths.Data);
        staged?.Invoke();
        if (SetupBackup.Flag(setup, "startWithWindows") is { } withWindows && withWindows != _window.StartWithWindows) _window.StartWithWindows = withWindows;
        _window.RestartInto(Environment.ProcessPath!);
    }
}
