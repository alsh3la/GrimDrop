using System.Text.Json;
using System.Text.Json.Nodes;

namespace Drop;

/// The setup kept online: which one it is, whose, and what's in it (SetupBackup.Fingerprint).
public sealed record OnlineSetup(string Revision, string Fingerprint, string Pc, DateTimeOffset Made);

/// Another PC saved in the same moment.
public sealed class ChangedOnlineException() : Exception("Another PC just saved its setup. Sync again.");

/// Where the setup is kept online. OwnAccount.cs is the real one.
public interface ISetupStore
{
    Task<OnlineSetup?> LatestAsync(CancellationToken ct);
    Task<string> ReadAsync(CancellationToken ct);
    /// Replaces the revision `over` (null: nothing is there yet). Throws ChangedOnlineException when it's another one by now.
    Task<OnlineSetup> WriteAsync(string setup, string fingerprint, string pc, string? over, CancellationToken ct);
    Task DeleteAsync(CancellationToken ct);
}

/// The account view: keeps Grim's setup (what SetupBackup.cs saves) the same on every PC that's signed in.
/// Changes here go online by themselves. Changes from another PC are only offered, because loading them restarts Grim.
/// When both changed, someone has to choose: nothing is ever replaced without asking.
public sealed class SetupSync
{
    /// What this PC and the online setup last had in common.
    private sealed class Saved
    {
        public string? Revision { get; set; }
        public string? Fingerprint { get; set; }
        /// A setup was just loaded: what it became here (paths, settings only this PC has) counts as the same.
        public bool Loaded { get; set; }
        public string? NotNow { get; set; }
        public DateTimeOffset? At { get; set; }
    }

    /// first: this PC never synced. newer: another PC changed the setup. both: this PC did too.
    public sealed record Choice(OnlineSetup Online, string Why);

    private readonly ISetupStore _store;
    private readonly string _file;
    private readonly Func<Task<JsonObject>> _make;
    private readonly SemaphoreSlim _one = new(1, 1);
    private Saved _saved;

    public SetupSync(ISetupStore store, string file, Func<Task<JsonObject>> make)
    {
        (_store, _file, _make) = (store, file, make);
        try { _saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) ?? new(); }
        catch { _saved = new(); }
    }

    public event Action? Changed;
    public bool Busy { get; private set; }
    public string? Problem { get; private set; }
    public DateTimeOffset? At => _saved.At;
    public Choice? Offer { get; private set; }
    /// The offer was put off; it stays in Settings but shouldn't be asked again.
    public bool PutOff => Offer is not null && _saved.NotNow == Offer.Online.Revision;

    /// Sends this PC's changes, or finds out that another PC has some.
    public Task CheckAsync(CancellationToken ct = default) => RunAsync(async () =>
    {
        var online = await _store.LatestAsync(ct);
        var mine = await _make();
        var print = SetupBackup.Fingerprint(mine);
        if (online is null) { await SendAsync(mine, print, null, ct); return; }
        if (online.Revision == _saved.Revision && _saved.Loaded) { Same(online, print); return; }
        if (online.Fingerprint == print) { Same(online, print); return; }
        var changedHere = _saved.Fingerprint != print;
        if (online.Revision == _saved.Revision)
        {
            if (changedHere) await SendAsync(mine, print, online.Revision, ct); else Same(online, print);
            return;
        }
        Offer = new(online, _saved.Revision is null ? "first" : changedHere ? "both" : "newer");
    }, ct);

    /// This PC's setup replaces the one online that was offered. If another PC saved since, that one is offered instead: nobody has seen it yet.
    public Task KeepMineAsync(CancellationToken ct = default) => RunAsync(async () =>
    {
        if (Offer is not { } seen) return;
        var online = await _store.LatestAsync(ct);
        if (online is not null && online.Revision != seen.Online.Revision) { Offer = new(online, "both"); return; }
        var mine = await _make();
        await SendAsync(mine, SetupBackup.Fingerprint(mine), online?.Revision, ct);
    }, ct);

    /// The online setup, checked, for SetupBackup.Stage(). Call Loaded() once it's staged. null when it failed (Problem says why).
    public async Task<(JsonObject Setup, OnlineSetup Online)?> TakeAsync(CancellationToken ct = default)
    {
        (JsonObject, OnlineSetup)? taken = null;
        await RunAsync(async () =>
        {
            // Another PC may save in between: only a text that belongs to the revision may be remembered as loaded.
            for (var tries = 0; tries < 3; tries++)
            {
                var online = await _store.LatestAsync(ct) ?? throw new InvalidDataException("There's no setup online any more.");
                var setup = SetupBackup.Parse(await _store.ReadAsync(ct));
                if (SetupBackup.Fingerprint(setup) != online.Fingerprint) continue;
                taken = (setup, online);
                return;
            }
            throw new InvalidDataException("The setup online is damaged or was just changing. Try again.");
        }, ct);
        return taken;
    }

    public void Loaded(OnlineSetup online)
    {
        _saved = new() { Revision = online.Revision, Fingerprint = online.Fingerprint, Loaded = true, At = DateTimeOffset.Now };
        Offer = null;
        Save();
    }

    public void NotNow()
    {
        _saved.NotNow = Offer?.Online.Revision;
        Save();
        Changed?.Invoke();
    }

    /// Signed out, or a loaded setup couldn't be put in place: the next check starts from nothing and asks.
    public void Forget()
    {
        _saved = new();
        (Offer, Problem) = (null, null);
        Save();
        Changed?.Invoke();
    }

    public Task DeleteOnlineAsync(CancellationToken ct = default) => RunAsync(async () =>
    {
        await _store.DeleteAsync(ct);
        _saved = new();
        Offer = null;
        Save();
    }, ct);

    private async Task SendAsync(JsonObject mine, string print, string? over, CancellationToken ct) =>
        Same(await _store.WriteAsync(mine.ToJsonString(), print, SetupBackup.Text(mine, "pc") ?? "", over, ct), print);

    private void Same(OnlineSetup online, string print)
    {
        _saved = new() { Revision = online.Revision, Fingerprint = print, At = DateTimeOffset.Now };
        Offer = null;
        Save();
    }

    private async Task RunAsync(Func<Task> work, CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        Busy = true;
        Problem = null;
        Changed?.Invoke();
        try { await work(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Problem = ex is HttpRequestException or TaskCanceledException or IOException ? "Your account can't be reached. Grim tries again by itself." : ex.Message;
            Log.Warn("sync", $"{ex.GetType().Name} 0x{ex.HResult:X8}");
        }
        finally
        {
            Busy = false;
            _one.Release();
            Changed?.Invoke();
        }
    }

    private void Save()
    {
        try { SetupBackup.Write(_file, JsonSerializer.Serialize(_saved)); }
        catch (Exception ex) { Log.Quiet(ex); }
    }
}
