using System.IO.Compression;
using Drop;

var top = Directory.CreateTempSubdirectory("grim-changes").FullName;
int passed = 0, failed = 0;
void Check(string what, bool ok, object? got = null) { if (ok) passed++; else { failed++; Console.WriteLine($"FAILED  {what}  (got {got})"); } }

string P(params string[] parts) => Path.Combine([top, .. parts]);
string Put(string text, params string[] parts) { var p = P(parts); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); return p; }
string Read(params string[] parts) => File.Exists(P(parts)) ? File.ReadAllText(P(parts)) : "(none)";
string[] In(params string[] parts) => Directory.GetFileSystemEntries(P(parts)).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

IRecycleBin bin = OperatingSystem.IsWindows() ? RecycleBin.Windows : new TestBin(P("bin"));
string system = P("Windows"), docs = P("Documents");
Directory.CreateDirectory(system); Directory.CreateDirectory(docs);
var moved = new List<(string, string)>();
// "far" stands for another drive.
FileOps Make(string data = "data")
{
    var o = new FileOps(P(data), bin, [system], () => [docs], (a, b) => a.Contains("far") == b.Contains("far"));
    o.Moved += (a, b) => { lock (moved) moved.Add((a, b)); };
    return o;
}
var ops = Make();
List<string> problems = [];
FileJob? last = null;
void Listen(FileOps o) => o.Finished += (j, p) => { problems = p; last = j; };
Listen(ops);
void Wait() { var until = DateTime.UtcNow.AddSeconds(20); while (!ops.Idle && DateTime.UtcNow < until) Thread.Sleep(5); if (!ops.Idle) Check("it ends", false); }
FileAnswer Do(FileRequest r) { problems = []; last = null; var a = ops.Do(r); if (a.Job > 0) Wait(); return a; }
void Undo(long id) { problems = []; last = null; var a = ops.Undo(id); if (a.Problem is { } p) problems = [p]; Wait(); }

// Moving
var a1 = Put("one", "A", "one.txt"); var a2 = Put("two", "A", "sub", "two.txt"); Directory.CreateDirectory(P("B"));
var r = Do(new("move", [a1, P("A", "sub")], P("B")));
Check("move", r.Problem is null && Read("B", "one.txt") == "one" && Read("B", "sub", "two.txt") == "two" && In("A").Length == 0, r.Problem);
Check("others are told", moved.Contains((a1, P("B", "one.txt"))) && last is { State: JobState.Done, CanUndo: true, What: "2 items" }, last);
Undo(r.Job);
Check("undo a move", Read("A", "one.txt") == "one" && Read("A", "sub", "two.txt") == "two" && In("B").Length == 0 && ops.Jobs(r.Job)[0].State == JobState.Undone, string.Join("|", problems));
Check("only once", ops.Undo(r.Job).Problem is not null && ops.Last() is null);

// Names that are taken
Put("old", "B", "one.txt");
r = Do(new("move", [a1], P("B")));
Check("asks first", r.Clashes is ["one.txt"] && Read("B", "one.txt") == "old" && Read("A", "one.txt") == "one");
r = Do(new("copy", [a1], P("B"), Clash: "keep"));
Check("keep both", Read("B", "one.txt") == "old" && Read("B", "one (2).txt") == "one" && Read("A", "one.txt") == "one");
r = Do(new("move", [a1], P("B"), Clash: "replace"));
Check("replace", Read("B", "one.txt") == "one" && !File.Exists(a1), string.Join("|", problems));
Undo(r.Job);
Check("undo a replace: both are back", Read("B", "one.txt") == "old" && Read("A", "one.txt") == "one", string.Join("|", problems));
Check("skip", Do(new("move", [a1], P("B"), Clash: "skip")).Problem == "Everything was skipped." && File.Exists(a1));
r = Do(new("copy", [a1], P("A")));
Check("a copy beside the original", Read("A", "one (2).txt") == "one", string.Join(",", In("A")));
Undo(r.Job);
Check("undo a copy puts it in the bin", !File.Exists(P("A", "one (2).txt")) && bin.Find(P("A", "one (2).txt")) is not null, string.Join("|", problems));
var x1 = Put("1", "X1", "same.txt"); var x2 = Put("2", "X2", "same.txt"); Directory.CreateDirectory(P("Y"));
Do(new("move", [x1, x2], P("Y")));
Check("two files with one name", string.Join(",", In("Y")) == "same (2).txt,same.txt", string.Join(",", In("Y")));

// To another drive
Directory.CreateDirectory(P("far")); Put("deep", "A", "sub", "three", "ملف.txt"); Directory.CreateDirectory(P("A", "sub", "empty"));
var date = new DateTime(2020, 2, 2, 2, 2, 2, DateTimeKind.Utc); File.SetLastWriteTimeUtc(P("A", "sub", "two.txt"), date);
r = Do(new("move", [P("A", "sub")], P("far")));
Check("to another drive", Read("far", "sub", "three", "ملف.txt") == "deep" && Directory.Exists(P("far", "sub", "empty")) && !Directory.Exists(P("A", "sub")) && File.GetLastWriteTimeUtc(P("far", "sub", "two.txt")) == date, string.Join("|", problems));
Undo(r.Job);
Check("and back", Read("A", "sub", "three", "ملف.txt") == "deep" && In("far").Length == 0, string.Join("|", problems));
// The original changes while it's being copied
ops.At = (when, s) => { if (when == "compared") File.WriteAllText(P("A", "sub", "two.txt"), "newer"); };
r = Do(new("move", [P("A", "sub")], P("far")));
ops.At = null;
Check("when a file changed meanwhile, nothing is removed", Read("A", "sub", "two.txt") == "newer" && Read("A", "sub", "three", "ملف.txt") == "deep" && Read("far", "sub", "two.txt") == "two" && problems.Count == 1, string.Join("|", problems));
Undo(r.Job);
Check("undoing that takes only the copy away", Read("A", "sub", "two.txt") == "newer" && Read("A", "sub", "three", "ملف.txt") == "deep" && In("far").Length == 0, string.Join("|", problems));

// A file is added at the last moment
ops.At = (when, s) => { if (when == "aside") File.WriteAllText(Path.Combine(P("A"), $".grim-{s.Id}.part", "late.txt"), "late"); };
r = Do(new("move", [P("A", "sub")], P("far")));
ops.At = null;
Check("what was added last isn't lost", Read("A", "sub", "late.txt") == "late" && Read("A", "sub", "two.txt") == "newer" && In("A").All(n => !n.StartsWith('.')), string.Join("|", problems));
Undo(r.Job); File.Delete(P("A", "sub", "late.txt"));

// Deleting
r = Do(new("bin", [a1, P("A", "sub")]));
Check("delete", In("A").Length == 0 && last is { Do: "bin", Done: 2 }, string.Join("|", problems));
Undo(r.Job);
Check("undelete", Read("A", "one.txt") == "one" && Read("A", "sub", "three", "ملف.txt") == "deep", string.Join("|", problems));
r = Do(new("bin", [a1])); Put("another", "A", "one.txt"); Undo(r.Job);
Check("undo never writes over something new", Read("A", "one.txt") == "another" && problems.Count == 1 && ops.Jobs(r.Job)[0].CanUndo, string.Join("|", problems));
File.Delete(a1); Undo(r.Job);
Check("and can be tried again", Read("A", "one.txt") == "one", string.Join("|", problems));
if (bin is TestBin t)
{
    t.Closed = true;
    Do(new("bin", [a1])); Check("no bin: nothing is deleted", File.Exists(a1) && problems.Count == 1 && last!.State == JobState.Partly);
    Put("old", "B", "one.txt"); Do(new("move", [a1], P("B"), Clash: "replace")); Check("no bin: nothing is replaced", Read("B", "one.txt") == "old" && Read("A", "one.txt") == "one" && problems.Count == 2, string.Join("|", problems));
    t.Closed = false;
}

// What stays as it is
Put("dll", "Windows", "system.dll");
Check("system folders", Do(new("move", [P("Windows", "system.dll")], P("B"))).Problem is not null && Do(new("bin", [system])).Problem is not null && Do(new("copy", [a1], system)).Problem is not null && Do(new("bin", [top])).Problem is not null);
Check("Documents itself, but not what is in it", ops.Guarded(docs) is not null && ops.Guarded(P("Documents", "x")) is null);
Check("a folder into itself", Do(new("move", [P("A", "sub")], P("A", "sub", "three"))).Problem is not null);
Put("inner", "N", "N", "f.txt");
Check("not over the folder it is in", Do(new("move", [P("N", "N")], top, Clash: "replace")).Problem is not null && Read("N", "N", "f.txt") == "inner");
Check("already there", Do(new("move", [a1], P("A"))).Problem is not null);
Check("gone", Do(new("bin", [P("nothing")])).Problem is not null);
if (!OperatingSystem.IsWindows())
{
    Directory.CreateSymbolicLink(P("L", "link").Also(p => Directory.CreateDirectory(P("L"))), P("B"));
    Do(new("copy", [P("L")], P("Y"))); Check("links are said, not followed", problems.Count == 1 && !Directory.Exists(P("Y", "L")) && In("Y").All(n => !n.StartsWith('.')), string.Join("|", problems));
}

Directory.CreateDirectory(P("blocked", "files-changes.db"));                    // a folder where the history should be
using (var closed = Make("blocked")) Check("without a history nothing is changed", closed.Do(new("bin", [a1])).Problem is not null && File.Exists(a1));

// Names
foreach (var bad in new[] { "", " ", "a/b", "a:b", "CON", "nul.txt", "a.", "a ", "\u0001" }) Check($"not a name: “{bad}”", FileOps.NameProblem(bad) is not null);
foreach (var good in new[] { "a", ".gitignore", "تقرير 1.pdf", "console.txt" }) Check($"a name: {good}", FileOps.NameProblem(good) is null);
r = Do(new("make", [], P("Y"), ["New folder"]));
Check("new folder", Directory.Exists(P("Y", "New folder")) && Do(new("make", [], P("Y"), ["New folder"])).Problem is not null);
Put("in", "Y", "New folder", "in.txt"); Undo(r.Job); Check("a folder in use isn't undone", Directory.Exists(P("Y", "New folder")) && problems.Count == 1, string.Join("|", problems));
r = Do(new("rename", [a1], Names: ["ONE.txt"])); Check("only big letters", In("A").Contains("ONE.txt"), string.Join(",", In("A")));
Undo(r.Job); Check("and small again", In("A").Contains("one.txt"), string.Join("|", problems));
Check("a name that is taken", Do(new("rename", [P("Y", "same.txt")], Names: ["same (2).txt"])).Problem is not null);
string[] three = [Put("1", "R", "1.txt"), Put("2", "R", "2.txt"), Put("3", "R", "3.txt")];
r = Do(new("rename", three, Names: ["2.txt", "3.txt", "1.txt"]));
Check("names go around", Read("R", "2.txt") == "1" && Read("R", "3.txt") == "2" && Read("R", "1.txt") == "3" && In("R").Length == 3, string.Join(",", In("R")));
Undo(r.Job); Check("and back", three.Select((p, i) => File.ReadAllText(p) == $"{i + 1}").All(x => x) && In("R").Length == 3, string.Join("|", problems));
r = Do(new("rename", three, Names: ["2.txt", "3.txt", "4.txt"]));
Check("names move up", Read("R", "2.txt") == "1" && Read("R", "4.txt") == "3", string.Join(",", In("R")));
File.WriteAllText(P("R", "4.txt"), "changed since"); Undo(r.Job);
Check("undo leaves what was changed", Read("R", "4.txt") == "changed since" && Read("R", "1.txt") == "1" && Read("R", "2.txt") == "2" && problems.Count >= 1, string.Join("|", problems));

// .zip
r = Do(new("zip", [P("A", "sub"), a1], P("Y"), ["pack.zip"]));
using (var z = ZipFile.OpenRead(P("Y", "pack.zip"))) Check("make a .zip", z.Entries.Any(e => e.FullName == "sub/three/ملف.txt") && z.Entries.Any(e => e.FullName == "one.txt") && z.Entries.Any(e => e.FullName == "sub/empty/"), string.Join("|", z.Entries.Select(e => e.FullName)));
r = Do(new("unzip", [P("Y", "pack.zip")], P("Y")));
Check("open it", Read("Y", "pack", "sub", "three", "ملف.txt") == "deep" && Read("Y", "pack", "one.txt") == "one", string.Join("|", problems));
Undo(r.Job); Check("undo", !Directory.Exists(P("Y", "pack")), string.Join("|", problems));
using (var z = ZipFile.Open(P("Y", "evil.zip"), ZipArchiveMode.Create)) using (var w = z.CreateEntry("../../out.txt").Open()) w.WriteByte(1);
Do(new("unzip", [P("Y", "evil.zip")], P("Y"))); Check("nothing gets out of the folder", problems.Count == 1 && !File.Exists(P("..", "out.txt")) && !File.Exists(P("out.txt")) && !Directory.Exists(P("Y", "evil")) && In("Y").All(n => !n.StartsWith('.')), string.Join("|", problems));
File.WriteAllText(P("Y", "broken.zip"), "no"); Do(new("unzip", [P("Y", "broken.zip")], P("Y"))); Check("a damaged .zip", problems.Count == 1);

// Stopping and pausing
var big = P("big.bin"); using (var f = File.Create(big)) { var junk = new byte[1 << 20]; new Random(1).NextBytes(junk); for (var i = 0; i < 200; i++) f.Write(junk); }
problems = []; last = null;
var seen = new ManualResetEventSlim();
ops.Changed += () => { if (ops.Progress is { Done: > 10_000_000 }) seen.Set(); };
ops.At = (when, _) => { if (when == "started") ops.Pause(true); };                 // paused before the first byte, whatever the speed
r = ops.Do(new("copy", [big], P("far")));
SpinWait.SpinUntil(() => ops.Progress is { Paused: true, Total: > 0 }, 10_000);   // a busy PC takes a while to begin
Thread.Sleep(150);                                                                 // and then nothing goes on
Check("paused", ops.Progress is { Paused: true, Total: 209_715_200 } && !File.Exists(P("far", "big.bin")), ops.Progress);
ops.At = null; ops.Pause(false); seen.Wait(5000); ops.Stop(); Wait();
Check("stopped: no half copy", last is { State: JobState.Stopped } or { State: JobState.Done } && In("far").All(n => n == "big.bin" && new FileInfo(P("far", n)).Length == 209_715_200), string.Join(",", In("far")));
if (File.Exists(P("far", "big.bin"))) File.Delete(P("far", "big.bin"));

// Cut off in the middle, then Grim starts again. The page's rule: every file is somewhere whole, and nothing unfinished is left.
(string When, string Do, bool There, bool Here)[] cuts =
[
    ("started", "move", false, true), ("file", "move", false, true), ("compared", "move", false, true), ("arrived", "move", true, true), ("aside", "move", true, false), ("finished", "move", true, false),
    ("started", "copy", false, true), ("file", "copy", false, true), ("finished", "copy", true, true), ("started", "bin", false, true), ("finished", "bin", false, false),
];
foreach (var c in cuts)
{
    var name = $"cut-{c.Do}-{c.When}";
    var from = P("cuts", name); Put("a", "cuts", name, "a.txt"); Put("b", "cuts", name, "in", "b.txt");
    ops.Dispose();
    ops = Make(name); ops.At = (when, _) => { if (when == c.When) throw new FileOps.CrashedException(); };
    var cut = ops.Do(new(c.Do, [from], c.Do == "bin" ? "" : P("far")));
    var until = DateTime.UtcNow.AddSeconds(5); while (ops.Progress is null && !(ops.Jobs()[0].State == JobState.Running && ops.Steps(cut.Job)[0].State == StepState.Started) && DateTime.UtcNow < until) Thread.Sleep(5);
    Thread.Sleep(80);
    ops.Dispose();
    ops = Make(name); Listen(ops);
    bool there = Read("far", name, "a.txt") == "a" && Read("far", name, "in", "b.txt") == "b", here = Read("cuts", name, "a.txt") == "a" && Read("cuts", name, "in", "b.txt") == "b";
    Check($"cut off: {name}", there == c.There && here == c.Here && In("far").All(n => !n.StartsWith('.')) && ops.Jobs()[0].State == JobState.Interrupted, $"there {there}, here {here}, {string.Join(",", In("far"))}, {ops.Jobs()[0]}");
    if (ops.Jobs()[0].CanUndo)
    {
        Undo(cut.Job);
        Check($"undone after that: {name}", Read("cuts", name, "a.txt") == "a" && Read("cuts", name, "in", "b.txt") == "b" && !Directory.Exists(P("far", name)), string.Join("|", problems));
    }
    else Check($"nothing to undo: {name}", here && !there);
}

ops.Dispose();
Directory.Delete(top, recursive: true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

/// A folder that plays the Recycle Bin.
sealed class TestBin(string folder) : IRecycleBin
{
    private readonly List<(string Was, string Now)> _all = [];
    public bool Closed;
    public string? WhyNot(string path, long size) => Closed ? "There is no Recycle Bin." : null;
    public string? Put(string path)
    {
        Directory.CreateDirectory(folder);
        var now = Path.Combine(folder, $"{_all.Count}");
        if (Directory.Exists(path)) Directory.Move(path, now); else File.Move(path, now);
        _all.Add((path, now));
        return now;
    }
    public string? Find(string path) => _all.LastOrDefault(x => x.Was == path && (File.Exists(x.Now) || Directory.Exists(x.Now))).Now;
    public void Restore(string token, string to) { if (Directory.Exists(token)) Directory.Move(token, to); else File.Move(token, to); }
}

static class Little { public static T Also<T>(this T x, Action<T> then) { then(x); return x; } }
