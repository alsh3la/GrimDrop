using System.Text.Json.Nodes;
using Drop;

int passed = 0, failed = 0;
void Check(string what, bool ok, object? got = null)
{
    if (ok) { passed++; return; }
    failed++;
    Console.WriteLine($"FAILED  {what}{(got is null ? "" : $"  (got {got})")}");
}

const double Day = 86_400;
var riyadh = TimeZoneInfo.CreateCustomTimeZone("t+3", TimeSpan.FromHours(3), "t+3", "t+3");
var now = CountdownMerge.ToStamp(DateTimeOffset.UtcNow);
string A = "AAAAAAAA-0000-0000-0000-000000000001", B = "AAAAAAAA-0000-0000-0000-000000000002", C = "AAAAAAAA-0000-0000-0000-000000000003";
double At(string iso) => CountdownMerge.ToStamp(DateTimeOffset.Parse(iso));
string Show(double stamp) => CountdownMerge.FromStamp(stamp).ToOffset(TimeSpan.FromHours(3)).ToString("yyyy-MM-dd HH:mm");

JsonObject Event(string id, string title, double target, double? edited = null, Action<JsonObject>? more = null)
{
    var e = new JsonObject { ["id"] = id, ["title"] = title, ["emoji"] = "🎉", ["targetDate"] = target, ["accentHex"] = "theme", ["createdAt"] = 100.0 };
    if (edited is { } m) e["modifiedAt"] = m;
    more?.Invoke(e);
    return e;
}
CountdownMerge.List List(IEnumerable<JsonObject> events, params (string, double)[] deleted) =>
    CountdownMerge.List.Parse(new CountdownMerge.List { Events = [.. events], Deleted = deleted.ToDictionary(d => d.Item1, d => d.Item2) }.ToJson().ToJsonString());
string Titles(CountdownMerge.List l) => string.Join(",", l.Events.Select(e => CountdownMerge.Text(e, "title")).Order(StringComparer.Ordinal));

// Merging gives the same list whichever side runs it.
void Both(string what, CountdownMerge.List x, CountdownMerge.List y, string titles)
{
    var xy = CountdownMerge.Merge(x, y);
    var yx = CountdownMerge.Merge(y, x);
    Check(what, Titles(xy) == titles, Titles(xy));
    string Key(CountdownMerge.List l) => string.Join("\n", l.Events.Select(e => e.ToJsonString()).Order()) + string.Join(",", l.Deleted.OrderBy(d => d.Key));
    Check(what + " (other way round)", Key(xy) == Key(yx), Key(yx));
    Check(what + " (again changes nothing)", Key(CountdownMerge.Merge(xy, y)) == Key(xy));
}
Both("new on each side", List([Event(A, "phone", 9e8, 200)]), List([Event(B, "pc", 9e8, 200)]), "pc,phone");
Both("last edit wins", List([Event(A, "old", 9e8, 200)]), List([Event(A, "new", 8e8, 300)]), "new");
Both("never edited loses to an edit", List([Event(A, "old", 9e8)]), List([Event(A, "new", 8e8, 300)]), "new");
Both("deleted later", List([Event(A, "gone", 9e8, 200)]), List([], (A, 300)), "");
Both("edited after the deletion", List([Event(A, "back", 9e8, 400)]), List([], (A, 300)), "back");
Both("later round wins a tie", List([Event(A, "r1", 7e8, 200)]), List([Event(A, "r2", 8e8, 200)]), "r2");
Both("milestones are joined",
    List([Event(A, "x", 9e8, 200, e => e["celebratedMilestones"] = new JsonArray("half"))]),
    List([Event(A, "x", 9e8, 200, e => e["celebratedMilestones"] = new JsonArray("100d", "half"))]), "x");

var kept = CountdownMerge.Merge(List([]), CountdownMerge.List.Parse($$$"""{"v":1,"events":[{"id":"{{{A.ToLowerInvariant()}}}","title":"a","emoji":"🎂","targetDate":820000000.25,"later":{"x":[1,2]}},{"id":"nope","title":"b","emoji":"","targetDate":1},{"id":"{{{B}}}","emoji":"","targetDate":1},5],"deleted":{"bad":1,"{{{C}}}":"x"}}"""));
Check("broken entries are skipped", kept.Events.Count == 1 && kept.Deleted.Count == 0, kept.Events.Count);
Check("unknown fields stay", kept.Events[0]["later"]?.ToJsonString() == """{"x":[1,2]}""");
Check("dates stay exact", kept.Events[0].ToJsonString().Contains("820000000.25"));
Check("nothing or rubbish is an empty list", CountdownMerge.List.Parse(null).Events.Count == 0 && CountdownMerge.List.Parse("[]").Events.Count == 0);

// Repeating
JsonObject Repeat(string iso, Action<JsonObject> how) => Event(A, "r", At(iso), 200, how);
var weekly = CountdownMerge.NextRound(Repeat("2026-12-01T09:00+03:00", e => e["repeatDays"] = 7), At("2026-12-29T12:00+03:00"), riyadh)!;
Check("weekly", Show(CountdownMerge.Target(weekly)) == "2027-01-05 09:00", Show(CountdownMerge.Target(weekly)));
Check("weekly: the round starts at the last one", Show(CountdownMerge.Number(weekly, "createdAt")!.Value) == "2026-12-29 09:00");
Check("a new round isn't an edit", CountdownMerge.Edited(weekly) == 200);
// 1 Ramadan 1447 = 18 Feb 2026, 1 Ramadan 1448 = 8 Feb 2027 (Umm al-Qura)
var ramadan = CountdownMerge.NextRound(Repeat("2026-02-18T00:00+03:00", e => e["hijriYearly"] = true), At("2026-12-29T12:00+03:00"), riyadh)!;
Check("every Hijri year", Show(CountdownMerge.Target(ramadan)) == "2027-02-08 00:00", Show(CountdownMerge.Target(ramadan)));
Check("one-off stays", CountdownMerge.NextRound(Repeat("2026-12-01T09:00+03:00", _ => { }), At("2026-12-29T12:00+03:00"), riyadh) is null);
Check("not over yet", CountdownMerge.NextRound(Repeat("2027-12-01T09:00+03:00", e => e["repeatDays"] = 1), At("2026-12-29T12:00+03:00"), riyadh) is null);

// Alerts
var alerts = CountdownMerge.Alerts(Event(A, "Trip", now + 200 * Day, 1, e =>
{
    e["createdAt"] = now - 200 * Day; e["milestoneAlerts"] = true; e["reminderOffsets"] = new JsonArray(1440, 60); e["emoji"] = "sf:airplane";
}), riyadh).ToList();
Check("reminders, 3 milestones and the end", alerts.Count == 6, alerts.Count);
Check("halfway is now", Math.Abs(alerts.Single(a => a.Body.StartsWith("Halfway")).At - now) < 1);
Check("symbols become an hourglass in a notification", alerts[0].Title == "⏳  Trip", alerts[0].Title);

// The store
var file = Path.Combine(Path.GetTempPath(), $"countdowns-{Guid.NewGuid():N}.json");
var shown = new List<string>();
var edits = 0;
using (var store = new Countdowns(run => run(), file))
{
    store.Edited += () => edits++;
    store.Put(new JsonObject { ["title"] = "سفر", ["emoji"] = "✈️", ["targetDate"] = now + 10 * Day, ["accentHex"] = "theme" });
    var id = CountdownMerge.Id(store.Events[0])!;
    store.Put(new JsonObject { ["id"] = id, ["title"] = "سفر 2", ["category"] = "Fun" });
    Check("an edit keeps the other fields", store.Events.Count == 1 && CountdownMerge.Text(store.Events[0], "emoji") == "✈️" && CountdownMerge.Text(store.Events[0], "title") == "سفر 2");
    store.Put(new JsonObject { ["id"] = id, ["category"] = null });
    Check("null removes a field", !store.Events[0].ContainsKey("category"));
    try { store.Put(new JsonObject { ["title"] = "no date" }); Check("needs a date", false); } catch (InvalidDataException) { Check("needs a date", store.Events.Count == 1); }
    var changed = store.MergeFrom(List([Event(B, "from phone", now + 5 * Day, 200)]).ToJson().ToJsonString());
    Check("a merge counts what changed and isn't an edit", changed == 1 && edits == 3 && store.Events.Count == 2, $"{changed} {edits}");
    store.Delete([id.ToLowerInvariant()]);
    Check("delete remembers", store.Events.Count == 1 && store.List.Deleted.ContainsKey(id));
    store.Shared("FP", "RS iPhone");
    store.SetAlerts(false);
}
using (var store = new Countdowns(run => run(), file))
{
    Check("saved and read again", store.Events.Count == 1 && store.List.Deleted.Count == 1 && !store.Alerts && store.Peers["FP"].Name == "RS iPhone");
    store.SetAlerts(true);
    store.Put(new JsonObject { ["title"] = "soon", ["emoji"] = "⏰", ["targetDate"] = CountdownMerge.ToStamp(DateTimeOffset.UtcNow) + 2 });
    store.Notice += (title, body) => { lock (shown) shown.Add(title + "|" + body); };
    Thread.Sleep(6500);
    Check("the end is announced once", shown.Count == 1 && shown[0] == "⏰  soon|Your countdown has reached zero!", string.Join(";", shown));
}
File.WriteAllText(file, "{ broken");
using (var store = new Countdowns(run => run(), file)) Check("a broken file is kept aside", store.Events.Count == 0 && File.Exists(Path.ChangeExtension(file, ".bad.json")));

// Parts for the wire
var many = new CountdownMerge.List { Events = [.. Enumerable.Range(0, 1500).Select(i => Event(Guid.NewGuid().ToString().ToUpperInvariant(), $"عد تنازلي رقم {i}", 9e8, 200))], Deleted = { [A] = 5 } };
var parts = Countdowns.Parts(many);
var joined = parts.Select(CountdownMerge.List.Parse).Aggregate(new CountdownMerge.List(), CountdownMerge.Merge);
Check("1,500 countdowns arrive in parts", parts.Count > 3 && joined.Events.Count == 1500 && joined.Deleted.Count == 1, $"{parts.Count} parts, {joined.Events.Count}");
Check("every part fits in a record", parts.All(p => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(p).Length < 256 * 1024), parts.Max(p => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(p).Length));
Check("an empty list is one part", Countdowns.Parts(new()).Count == 1);

foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileNameWithoutExtension(file) + "*")) File.Delete(f);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
