using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Drop;

/// Countdown rules shared with Grim on iPhone (CountdownEvent.swift, CountdownSync.swift in alsh3la/WZ), without any storage or UI:
/// how two lists are merged, when a repeating countdown starts again and when its alerts are due. Tested in tests/countdowns.
/// An event stays the JSON object the iPhone wrote, so fields a newer iPhone version adds are kept. Dates are seconds since 2001-01-01 UTC.
public static class CountdownMerge
{
    public const int MaxEvents = 5000;
    /// How long a deletion is remembered, so a device that was away doesn't bring the countdown back.
    public const double KeepDeletions = 365 * 86_400.0;

    private static readonly DateTimeOffset Epoch = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public static double ToStamp(DateTimeOffset date) => (date - Epoch).TotalSeconds;
    public static DateTimeOffset FromStamp(double seconds) => Epoch.AddSeconds(seconds);

    // MARK: Fields

    public static double? Number(JsonObject e, string key) =>
        e[key] is JsonValue v ? Number(v) : null;

    /// Any JSON number, also one that was set from code as an int.
    private static double? Number(JsonValue v) =>
        v.GetValueKind() == JsonValueKind.Number && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;

    public static string? Text(JsonObject e, string key) => e[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    public static bool Flag(JsonObject e, string key) => e[key] is JsonValue v && v.TryGetValue(out bool b) && b;

    /// The id in the form Swift writes (upper case), or null when it isn't a UUID.
    public static string? Id(JsonObject e) => Guid.TryParse(Text(e, "id"), out var id) ? id.ToString().ToUpperInvariant() : null;

    public static double Target(JsonObject e) => Number(e, "targetDate") ?? 0;

    /// When the event was last edited. Countdowns from before this field existed count from their creation.
    public static double Edited(JsonObject e) => Number(e, "modifiedAt") ?? Number(e, "createdAt") ?? 0;

    /// Usable: a UUID, a name and a date this side can show.
    public static bool IsValid(JsonObject e) =>
        Id(e) is not null && Text(e, "title") is not null && Text(e, "emoji") is not null
        && Number(e, "targetDate") is > -3e9 and < 1e10;             // years 1905–2317

    // MARK: Merge

    public sealed class List
    {
        public List<JsonObject> Events { get; init; } = [];
        /// Deleted countdowns: id → when.
        public Dictionary<string, double> Deleted { get; init; } = [];

        public JsonObject ToJson(IEnumerable<JsonObject>? part = null, bool withDeleted = true)
        {
            var events = new JsonArray();
            foreach (var e in part ?? Events) events.Add(e.DeepClone());
            var deleted = new JsonObject();
            if (withDeleted) foreach (var (id, when) in Deleted) deleted[id] = when;
            return new JsonObject { ["v"] = 1, ["events"] = events, ["deleted"] = deleted };
        }

        public static List Parse(string? json)
        {
            var list = new List();
            if (string.IsNullOrWhiteSpace(json) || JsonNode.Parse(json) is not JsonObject root) return list;
            foreach (var node in root["events"] as JsonArray ?? [])
            {
                if (node is not JsonObject e || !IsValid(e) || list.Events.Count >= MaxEvents) continue;
                e = (JsonObject)e.DeepClone();
                if (Text(e, "accentHex") is null) e["accentHex"] = "theme";       // the iPhone can't read one without it
                // From here on the edit time is explicit: a repeating countdown moves createdAt with every round.
                if (Number(e, "modifiedAt") is null) e["modifiedAt"] = Edited(e);
                list.Events.Add(e);
            }
            foreach (var (id, when) in root["deleted"] as JsonObject ?? [])
                if (Guid.TryParse(id, out var guid) && when is JsonValue v && Number(v) is { } at)
                    list.Deleted[guid.ToString().ToUpperInvariant()] = at;
            return list;
        }
    }

    /// Both lists in one. The same result whichever side runs it: the last edit wins, a deletion wins over older edits,
    /// and copies with the same edit time differ only by rounds and milestones, so the later round and all milestones stay.
    public static List Merge(List mine, List other)
    {
        var events = new List<JsonObject>();
        var at = new Dictionary<string, int>();
        foreach (var e in mine.Events.Concat(other.Events))
        {
            if (Id(e) is not { } id) continue;
            if (at.TryGetValue(id, out var i)) events[i] = Newer(events[i], e);
            else { at[id] = events.Count; events.Add(e); }
        }

        var deleted = new Dictionary<string, double>(mine.Deleted);
        foreach (var (id, when) in other.Deleted)
            if (!deleted.TryGetValue(id, out var known) || when > known) deleted[id] = when;

        var kept = new List<JsonObject>();
        foreach (var e in events)
        {
            var id = Id(e)!;
            if (!deleted.TryGetValue(id, out var when)) kept.Add(e);
            else if (Edited(e) > when) { deleted.Remove(id); kept.Add(e); }        // edited after it was deleted elsewhere
        }
        return new List { Events = kept, Deleted = deleted };
    }

    private static JsonObject Newer(JsonObject a, JsonObject b)
    {
        double ea = Edited(a), eb = Edited(b);
        if (ea != eb) return ea > eb ? a : b;
        double ta = Target(a), tb = Target(b);
        if (ta != tb) return ta > tb ? a : b;
        var all = Strings(a, "celebratedMilestones").Union(Strings(b, "celebratedMilestones")).Order(StringComparer.Ordinal).ToList();
        if (all.Count == Strings(a, "celebratedMilestones").Count) return a;
        var merged = (JsonObject)a.DeepClone();
        merged["celebratedMilestones"] = new JsonArray([.. all.Select(s => (JsonNode)s!)]);
        return merged;
    }

    private static List<string> Strings(JsonObject e, string key) =>
        [.. (e[key] as JsonArray ?? []).Select(n => n is JsonValue v && v.TryGetValue(out string? s) ? s : null).OfType<string>().Distinct()];

    // MARK: Repeating

    private static readonly UmAlQuraCalendar Hijri = new();

    private static DateTime Local(double stamp, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(FromStamp(stamp), zone).DateTime;

    private static double Stamp(DateTime local, TimeZoneInfo zone)
    {
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);              // the hour that summer time skips
        return ToStamp(new DateTimeOffset(local, zone.GetUtcOffset(local)));
    }

    private static double AddDays(double stamp, int days, TimeZoneInfo zone) => Stamp(Local(stamp, zone).AddDays(days), zone);

    private static double AddHijriYears(double stamp, int years, TimeZoneInfo zone)
    {
        var local = Local(stamp, zone);
        if (local < Hijri.MinSupportedDateTime || local.AddYears(years) > Hijri.MaxSupportedDateTime.AddYears(-1)) return Stamp(local.AddDays(354 * years), zone);
        return Stamp(Hijri.AddYears(local, years), zone);
    }

    /// A repeating countdown that has ended, moved to its next round after `now`; null when there's nothing to move.
    public static JsonObject? NextRound(JsonObject e, double now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var target = Target(e);
        if (target > now) return null;
        double next, started;
        if (Flag(e, "hijriYearly"))
        {
            var years = 1;
            while ((next = AddHijriYears(target, years, zone)) <= now && years < 500) years++;
            started = AddHijriYears(target, years - 1, zone);
        }
        else if (Number(e, "repeatDays") is { } days and >= 1 and < 40_000)
        {
            var n = (int)days;
            var steps = Math.Max(1, (int)((now - target) / 86_400 / n));
            while ((next = AddDays(target, steps * n, zone)) <= now) steps++;
            started = AddDays(next, -n, zone);
        }
        else return null;
        var moved = (JsonObject)e.DeepClone();
        moved["targetDate"] = next;
        moved["createdAt"] = started;
        moved.Remove("celebratedMilestones");
        return moved;                                                         // modifiedAt stays: a new round isn't an edit
    }

    // MARK: Alerts

    public readonly record struct Alert(double At, string Title, string Body);

    /// The reminders, milestones and the end of this round, like NotificationManager.planned on the iPhone.
    public static IEnumerable<Alert> Alerts(JsonObject e, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var target = Target(e);
        var title = $"{Glyph(Text(e, "emoji"))}  {Text(e, "title")}".Trim();
        foreach (var node in (e["reminderOffsets"] as JsonArray ?? []).Select(n => n is JsonValue v && Number(v) is > 0 and < 5_256_000 and { } m ? (int)m : 0).Distinct())
            if (node > 0) yield return new Alert(target - node * 60.0, title, $"Coming up in {ReminderLabel(node)}.");
        if (Flag(e, "milestoneAlerts"))
        {
            var created = Number(e, "createdAt");
            if (created is { } c && target - c >= 2 * 86_400) yield return new Alert(c + (target - c) / 2, title, "Halfway there. The wait is 50% done.");
            var hundred = AddDays(target, -100, zone);
            if (hundred > (created ?? double.MinValue)) yield return new Alert(hundred, title, "100 days to go.");
            var week = AddDays(target, -7, zone);
            if (week > (created ?? double.MinValue)) yield return new Alert(week, title, "Final week. 7 days to go.");
        }
        yield return new Alert(target, title, "Your countdown has reached zero!"
            + (Flag(e, "hijriYearly") || Number(e, "repeatDays") > 0 ? " The next round starts now." : ""));
    }

    private static string Glyph(string? icon) =>
        icon is null ? "" : icon.StartsWith("num:", StringComparison.Ordinal) ? icon[4..] : icon.StartsWith("sf:", StringComparison.Ordinal) ? "⏳" : icon;

    public static string ReminderLabel(int minutes) => minutes switch
    {
        < 60 => $"{minutes} min",
        60 => "1 hour",
        < 1_440 => $"{minutes / 60} hours",
        1_440 => "1 day",
        10_080 => "1 week",
        _ => minutes % 10_080 == 0 ? $"{minutes / 10_080} weeks" : $"{minutes / 1_440} days",
    };
}
