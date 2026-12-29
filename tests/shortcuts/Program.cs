using System.Globalization;
using Drop;

void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
    if (!ok) Environment.Exit(1);
}

CultureInfo.CurrentCulture = new CultureInfo("en-GB");
var file = Path.Combine(Path.GetTempPath(), $"grim-shortcuts-{Guid.NewGuid():N}.json");
var list = new TextShortcuts(file);
Check(list.On && list.Items.Count == 0, "starts on and empty");
Check(list.Put(null, " ;mail ", "rs@example.com") is null, "adds one");
Check(list.Put(null, ";sig", "Best,\r\nRS") is null && list.Items[1].Text == "Best,\nRS", "lines are kept, in one way");
Check(list.Put(null, "؛سلام", "السلام عليكم") is null, "Arabic works");

foreach (var (keys, text, why) in new[]
{
    (";", "x", "only a symbol"), ("mail", "x", "no symbol first"), (";my mail", "x", "a space"), (";😀", "x", "an emoji"),
    (";" + new string('a', 40), "x", "too long"), (";new", "", "no text"), (";new", new string('a', 5001), "too much text"),
    (";MAIL", "x", "taken, in other letters"), (";mailing", "x", "an older one goes off first"), (";ma", "x", "goes off before an older one"),
    ("#;mail2", "x", "an older one inside"),
})
    Check(list.Put(null, keys, text) is { Length: > 10 }, "refuses " + why);
Check(list.Items.Count == 3, "nothing refused got in");
Check(list.Put("#;x", ";;mail", "longer") is null, "one that ends with another is fine");

var typed = new TextShortcuts.Typed();
string? Type(string text)
{
    string? found = null;
    foreach (var c in text) if (c == '\b') typed.Back(); else found = typed.Add(c, list.Items)?.Keys ?? found;
    return found;
}
Check(Type("write to ;mai") is null && Type("l") == ";mail", "goes off with the last letter");
Check(Type("l") is null, "and only once");
Check(Type("a;MaIl") == ";mail", "right after a word, in any case");
Check(Type(";;mail") == ";;mail", "the longest wins");
Check(Type(";ma il") is null, "a space in between breaks it");
Check(Type(";max\bil") == ";mail", "a corrected letter");
typed.Add(';', list.Items); typed.Forget();
Check(Type("mail") is null, "forgotten after a click");
Check(Type(new string('x', 100) + "؛سلام") == "؛سلام", "after a long word");

var now = new DateTime(2026, 12, 30, 14, 5, 0);
Check(TextShortcuts.Expand("{date} at {TIME}", now) == ("30/12/2026 at 14:05", 0), "date and time");
Check(TextShortcuts.Expand("Hi {cursor},\nRS{cursor}", now) == ("Hi ,\nRS", 4), "where the cursor goes");
Check(TextShortcuts.Expand("{cursor}👨‍👩‍👧é", now).Back == 2, "an emoji is one step");
Check(TextShortcuts.Expand("{other}", now) == ("{other}", 0), "other braces stay");

Check(list.Put(";sig", ";bye", "Bye") is null && list.Items.All(i => i.Keys != ";sig") && list.Items.Count == 4, "renames");
list.On = false;
list.Remove(";;mail");
var again = new TextShortcuts(file);
Check(!again.On && again.Items.Select(i => i.Keys).Order().SequenceEqual(list.Items.Select(i => i.Keys).Order()) && again.Items.Count == 3, "read again");
File.WriteAllText(file, """{"On":true,"Items":[null,{"Keys":"word","Text":"x"},{"Keys":";ok","Text":"y"},{"Keys":";ok","Text":"z"},{"Keys":";no"}]}""");
Check(new TextShortcuts(file).Items.Single().Text == "y", "a file edited by hand: only what is allowed");
File.WriteAllText(file, "{broken");
Check(new TextShortcuts(file).Items.Count == 0, "a broken file");
File.Delete(file);
Console.WriteLine("Text shortcuts OK");
