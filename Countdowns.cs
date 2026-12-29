using System.Text.Json;
using System.Text.Json.Nodes;

namespace Drop;

/// The Countdowns page: the list on this PC, its alerts, and the merge with Grim on iPhone (DropSession.Countdowns.cs).
/// Kept in %LOCALAPPDATA%\Grim\countdowns.json. Used on one thread (`run` brings the timer there).
public sealed class Countdowns : IDisposable
{
    private readonly Action<Action> _run;
    private readonly string _file;
    private readonly Timer _timer;
    private CountdownMerge.List _list = new();
    private double _checked;                                // alerts up to here were shown

    public Countdowns(Action<Action> run, string? file = null)
    {
        _run = run;
        _file = file ?? AppPaths.File("countdowns.json");
        Load();
        _timer = new Timer(_ => _run(Tick), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20));
    }

    public event Action? Changed;
    /// An edit made on this PC, to send to the iPhones that share their list.
    public event Action? Edited;
    public event Action<string, string>? Notice;

    public IReadOnlyList<JsonObject> Events => _list.Events;
    public CountdownMerge.List List => _list;
    /// iPhones that transferred their list: key fingerprint → name and last merge. Only these get later changes.
    public Dictionary<string, Peer> Peers { get; private set; } = [];
    public sealed record Peer(string Name, DateTime At);

    public bool Alerts { get; private set; } = true;
    public void SetAlerts(bool on) { Alerts = on; Save(); Changed?.Invoke(); }

    private static double Now => CountdownMerge.ToStamp(DateTimeOffset.UtcNow);

    // MARK: Edits from the page

    /// Adds or replaces one countdown. Fields the page doesn't know stay as they were.
    public void Put(JsonObject edited)
    {
        var id = CountdownMerge.Id(edited) ?? Guid.NewGuid().ToString().ToUpperInvariant();
        var index = _list.Events.FindIndex(e => CountdownMerge.Id(e) == id);
        var next = index >= 0 ? (JsonObject)_list.Events[index].DeepClone() : new JsonObject { ["createdAt"] = Now, ["accentHex"] = "theme" };
        var before = CountdownMerge.Number(next, "targetDate");
        foreach (var (key, value) in edited)
            if (value is null) next.Remove(key); else next[key] = value.DeepClone();
        next["id"] = id;
        next["modifiedAt"] = Now;
        if (!CountdownMerge.IsValid(next)) throw new InvalidDataException("This countdown needs a name and a date.");
        if (before is not null && before != CountdownMerge.Target(next)) next.Remove("celebratedMilestones");
        if (index >= 0) _list.Events[index] = next; else _list.Events.Insert(0, next);
        _list.Deleted.Remove(id);
        Roll();
        Commit(edited: true);
    }

    public void Delete(IEnumerable<string> ids)
    {
        var gone = ids.Select(i => i.ToUpperInvariant()).ToHashSet();
        var removed = _list.Events.RemoveAll(e => CountdownMerge.Id(e) is { } id && gone.Contains(id) && Bury(id));
        if (removed > 0) Commit(edited: true);
        bool Bury(string id) { _list.Deleted[id] = Now; return true; }
    }

    // MARK: Merge

    /// Takes in a list (or a part of one) from an iPhone. Returns how many countdowns were added or changed here.
    public int MergeFrom(string json)
    {
        var before = _list.Events.ToDictionary(e => CountdownMerge.Id(e)!, e => e.ToJsonString());
        _list = CountdownMerge.Merge(_list, CountdownMerge.List.Parse(json));
        Roll();
        var changed = _list.Events.Count(e => !before.TryGetValue(CountdownMerge.Id(e)!, out var old) || old != e.ToJsonString())
            + before.Keys.Except(_list.Events.Select(e => CountdownMerge.Id(e)!)).Count();
        Commit(edited: false);
        return changed;
    }

    /// The list cut into parts that each fit in one record. Deletions go with the first.
    public static List<string> Parts(CountdownMerge.List list, int maxBytes = 60_000)
    {
        var parts = new List<string>();
        var batch = new List<JsonObject>();
        var size = 0;
        foreach (var e in list.Events)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(e).Length;
            if (batch.Count > 0 && size + bytes > maxBytes) Flush();
            batch.Add(e);
            size += bytes;
        }
        Flush();
        return parts;

        void Flush()
        {
            parts.Add(list.ToJson(batch, withDeleted: parts.Count == 0).ToJsonString());
            batch.Clear();
            size = 0;
        }
    }

    public void Shared(string fingerprint, string name)
    {
        Peers[fingerprint] = new Peer(name, DateTime.Now);
        Save();
        Changed?.Invoke();
    }

    // MARK: Time

    private void Tick()
    {
        var now = Now;
        if (Alerts)
            foreach (var alert in _list.Events.SelectMany(e => CountdownMerge.Alerts(e)).Where(a => a.At > _checked && a.At <= now).OrderBy(a => a.At).TakeLast(5))
                Notice?.Invoke(alert.Title, alert.Body);
        var rolled = Roll();
        var save = rolled || now - _checked > 600;
        _checked = now;
        if (save) Save();
        if (rolled) Changed?.Invoke();
    }

    private bool Roll()
    {
        var moved = false;
        for (var i = 0; i < _list.Events.Count; i++)
            if (CountdownMerge.NextRound(_list.Events[i], Now) is { } next) { _list.Events[i] = next; moved = true; }
        return moved;
    }

    // MARK: Storage

    private void Commit(bool edited)
    {
        foreach (var old in _list.Deleted.Where(d => Now - d.Value > CountdownMerge.KeepDeletions).Select(d => d.Key).ToList()) _list.Deleted.Remove(old);
        Save();
        Changed?.Invoke();
        if (edited) Edited?.Invoke();
    }

    private void Load()
    {
        // Alerts missed while the PC was off still show for half a day.
        _checked = Now - 12 * 3600;
        if (!File.Exists(_file)) { _checked = Now; return; }
        try
        {
            var text = File.ReadAllText(_file);
            _list = CountdownMerge.List.Parse(text);
            var root = JsonNode.Parse(text)!.AsObject();
            Alerts = root["alerts"]?.GetValue<bool>() ?? true;
            Peers = root["peers"]?.Deserialize<Dictionary<string, Peer>>() ?? [];
            _checked = Math.Max(_checked, Math.Min(Now, root["checked"]?.GetValue<double>() ?? 0));
        }
        catch (Exception ex)
        {
            Log.Error("countdowns", "countdowns.json couldn't be read; it was kept as countdowns.bad.json", ex);
            try { File.Copy(_file, Path.ChangeExtension(_file, ".bad.json"), overwrite: true); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        }
    }

    private void Save()
    {
        try
        {
            var root = _list.ToJson();
            root["alerts"] = Alerts;
            root["checked"] = _checked;
            root["peers"] = JsonSerializer.SerializeToNode(Peers);
            // Written next to it and swapped in, so a crash can't leave half a list.
            File.WriteAllText(_file + ".tmp", root.ToJsonString());
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch (Exception ex) { Log.Error("countdowns", "Couldn't save", ex); }
    }

    public void Dispose() => _timer.Dispose();
}
