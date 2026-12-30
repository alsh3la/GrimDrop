using System.Text.Json;
using System.Text.Json.Nodes;

namespace Drop;

/// The setup kept online: which one it is, whose, and what's in it (SetupBackup.Fingerprint, and SetupBackup.Parts).
public sealed record OnlineSetup(string Revision, string Fingerprint, string Pc, DateTimeOffset Made, Dictionary<string, string> Parts);

/// Another PC saved in the same moment.
public sealed class ChangedOnlineException() : Exception("Another PC just saved its setup. Sync again.");

/// Where the setup is kept online. OwnAccount.cs is the real one.
public interface ISetupStore
{
    Task<OnlineSetup?> LatestAsync(CancellationToken ct);
    Task<string> ReadAsync(CancellationToken ct);
    /// Replaces the revision `over` (null: nothing is there yet). Throws ChangedOnlineException when it's another one by now.
    Task<OnlineSetup> WriteAsync(string setup, string fingerprint, Dictionary<string, string> parts, string pc, string? over, CancellationToken ct);
    Task DeleteAsync(CancellationToken ct);
}

/// The account view: keeps Grim's setup (what SetupBackup.cs saves) the same on every PC that's signed in.
/// Changes here go online by themselves. Changes from another PC wait until they're accepted here, and are combined part by part
/// (SetupBackup.Parts): what only one PC changed is kept from that one, and for a part both changed someone has to choose.
public sealed class SetupSync
{
    /// What this PC and the online setup last had in common.
    private sealed class Saved
    {
        public string? Revision { get; set; }
        public string? Fingerprint { get; set; }
        /// The parts of both, to say later which ones changed on which PC.
        public Dictionary<string, string> OnlineParts { get; set; } = [];
        public Dictionary<string, string> MyParts { get; set; } = [];
        /// A setup was just loaded: what it became here (paths, settings only this PC has) counts as the same.
        public bool Loaded { get; set; }
        public string? NotNow { get; set; }
        public DateTimeOffset? At { get; set; }
    }

    /// A part that differs, and who changed it: "theirs", "mine" or "both". Combined: both are kept, so there's nothing to choose.
    public sealed record Change(string Part, string Who, bool Combined);

    /// First: this PC never synced, so the parts are the ones that differ.
    public sealed record Choice(OnlineSetup Online, bool First, IReadOnlyList<Change> Changes);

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
    /// What is happening while Busy: "look", "get", "combine", "send" or "load".
    public string Step { get; private set; } = "";
    public string? Problem { get; private set; }
    public DateTimeOffset? At => _saved.At;
    public Choice? Offer { get; private set; }
    /// The offer was declined: it stays in the account view, but isn't asked again. Another change is a new question.
    public bool PutOff => Offer is not null && _saved.NotNow == Offer.Online.Revision;

    /// Sends this PC's changes, or finds out that another PC has some.
    public Task CheckAsync(CancellationToken ct = default) => RunAsync(async () =>
    {
        var mine = await _make();
        var print = SetupBackup.Fingerprint(mine);
        if (_saved.Loaded)          // before asking online, so that a change made while offline isn't taken for a part of what was loaded
        {
            (_saved.Loaded, _saved.Fingerprint, _saved.MyParts) = (false, print, SetupBackup.Parts(mine));
            Save();
        }
        var online = await _store.LatestAsync(ct);
        if (online is null) { await SendAsync(mine, null, ct); return; }
        if (online.Fingerprint == print) { Same(online, mine); return; }
        if (online.Revision == _saved.Revision)
        {
            if (_saved.Fingerprint != print) await SendAsync(mine, online.Revision, ct); else Same(online, mine);
            return;
        }
        var offer = OfferOf(online, mine);
        // Another PC saved, but what it changed is the same here: nothing to ask.
        if (!offer.First && offer.Changes.All(c => c.Who == "mine")) { await SendAsync(mine, online.Revision, ct); return; }
        Offer = offer;
    }, ct);

    private Choice OfferOf(OnlineSetup online, JsonObject mine)
    {
        var (here, there) = (SetupBackup.Parts(mine), online.Parts);
        var first = _saved.Revision is null;
        var changes = new List<Change>();
        foreach (var part in here.Keys.Union(there.Keys).Order(StringComparer.Ordinal))
        {
            if (here.GetValueOrDefault(part) == there.GetValueOrDefault(part)) continue;
            var theirs = first || there.GetValueOrDefault(part) != _saved.OnlineParts.GetValueOrDefault(part);
            var ours = !first && here.GetValueOrDefault(part) != _saved.MyParts.GetValueOrDefault(part);
            if (theirs || ours) changes.Add(new(part, theirs && ours ? "both" : theirs ? "theirs" : "mine", part == SetupBackup.CountdownPart && (first || theirs && ours)));
        }
        return new(online, first, changes);
    }

    /// Combines the two setups: the parts in `take` come from the other PC, the rest stays. The result goes online, and what is new here goes to
    /// `load`, which keeps it for a restart of Grim. True when there is something to load. Only the offer someone saw (`revision`) is ever accepted;
    /// if another PC saved since, that one is offered instead.
    public async Task<bool> AcceptAsync(string revision, IReadOnlyCollection<string> take, Action<JsonObject> load, CancellationToken ct = default)
    {
        var loaded = false;
        await RunAsync(async () =>
        {
            if (Offer is not { } seen || seen.Online.Revision != revision) return;
            var online = await _store.LatestAsync(ct) ?? throw new InvalidDataException("There's no setup online any more.");
            var mine = await _make();
            if (online.Revision != revision) { Offer = OfferOf(online, mine); return; }
            string[] parts = [.. seen.Changes.Where(c => c.Combined || take.Contains(c.Part)).Select(c => c.Part)];
            var next = mine;
            if (parts.Length > 0)
            {
                Now("get");
                var other = SetupBackup.Parse(await _store.ReadAsync(ct));
                // Also when another PC saved between the two.
                if (SetupBackup.Fingerprint(other) != online.Fingerprint) throw new InvalidDataException("The setup online is damaged or was just changing. Try again.");
                Now("combine");
                next = SetupBackup.Combine(mine, other, parts, both: seen.Changes.Any(c => c.Combined));
            }
            // First online, where a newer one stops it, and only then here.
            if (SetupBackup.Fingerprint(next) != online.Fingerprint) online = await WriteAsync(next, online.Revision, ct);
            var (was, now) = (SetupBackup.Parts(mine), SetupBackup.Parts(next));
            string[] fresh = [.. parts.Where(p => was.GetValueOrDefault(p) != now.GetValueOrDefault(p))];
            if (fresh.Length == 0) { Same(online, mine); return; }
            Now("load");
            load(SetupBackup.Only(next, fresh));
            _saved = new() { Revision = online.Revision, Fingerprint = online.Fingerprint, OnlineParts = online.Parts, MyParts = online.Parts, Loaded = true, At = DateTimeOffset.Now };
            Offer = null;
            Save();
            loaded = true;
        }, ct);
        return loaded;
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

    private void Now(string step) { Step = step; Changed?.Invoke(); }

    private async Task SendAsync(JsonObject mine, string? over, CancellationToken ct) => Same(await WriteAsync(mine, over, ct), mine);

    private Task<OnlineSetup> WriteAsync(JsonObject setup, string? over, CancellationToken ct)
    {
        Now("send");
        return _store.WriteAsync(setup.ToJsonString(), SetupBackup.Fingerprint(setup), SetupBackup.Parts(setup), SetupBackup.Text(setup, "pc") ?? "", over, ct);
    }

    private void Same(OnlineSetup online, JsonObject mine)
    {
        _saved = new() { Revision = online.Revision, Fingerprint = SetupBackup.Fingerprint(mine), OnlineParts = online.Parts, MyParts = SetupBackup.Parts(mine), At = DateTimeOffset.Now };
        Offer = null;
        Save();
    }

    private async Task RunAsync(Func<Task> work, CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        Busy = true;
        Step = "look";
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
            Step = "";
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
