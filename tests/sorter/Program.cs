using Drop;

var top = Directory.CreateTempSubdirectory("grim-sorter").FullName;
int passed = 0, failed = 0;
void Check(string what, bool ok, object? got = null) { if (ok) passed++; else { failed++; Console.WriteLine($"FAILED  {what}  (got {got})"); } }

string downloads = Path.Combine(top, "Downloads"), system = Path.Combine(top, "Windows"), elsewhere = Path.Combine(top, "far", "Bills"), config = Path.Combine(top, "data", "downloads.json");
foreach (var d in new[] { downloads, system, elsewhere }) Directory.CreateDirectory(d);
string D(params string[] parts) => Path.Combine([downloads, .. parts]);
// Everything happens around "now", which the test moves on by itself. The disk's dates are set to match.
var now = DateTime.UtcNow;
string Put(string name, string text = "x", DateTime? date = null)
{
    var p = D(name); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text + name);
    File.SetCreationTimeUtc(p, date ?? now); File.SetLastWriteTimeUtc(p, date ?? now);
    return p;
}
bool There(params string[] parts) => File.Exists(D(parts));

var game = false;
using var ops = new FileOps(Path.Combine(top, "data"), new NoBin(), [system], () => [downloads], (a, b) => a.Contains("far") == b.Contains("far"));
FileSorter Make() => new(config, () => downloads, ops.Do, () => game, [system], () => now);
var sorter = Make();
ops.Finished += (j, _) => { if (j.Do == "sort") sorter.Finished(j, ops.Steps(j.Id)); };
var told = new List<(string From, string To)>();
sorter.Moved += told.AddRange;
void Wait() { var until = DateTime.UtcNow.AddSeconds(20); while (!ops.Idle && DateTime.UtcNow < until) Thread.Sleep(5); Check("it ends", ops.Idle); }
void Tick() { sorter.Tick(); Wait(); }
FileSorter.Found? See(string name) => sorter.Look().FirstOrDefault(f => f.Name == name);

// Off to begin with
Put("old.pdf", date: now.AddDays(-3)); Put("photo.jpg");
now = now.AddHours(5); Tick();
Check("off: nothing moves", !sorter.On && There("old.pdf") && There("photo.jpg") && ops.Jobs().Count == 0);
Check("but it says where to", See("old.pdf") is { To: { } t0, Due: null, Why: "" } && t0 == D("Documents"), See("old.pdf"));

// On: only what arrives from now on, after a while
sorter.On = true; Tick(); now = now.AddMinutes(1);
var report = Put("report.pdf"); Put("song.mp3"); Put("strange.xyz"); Directory.CreateDirectory(D("Folder.pdf"));
Tick(); now = now.AddMinutes(9); Tick();
Check("not before the time is up", There("report.pdf") && See("report.pdf") is { Due: not null });
now = now.AddMinutes(2); Tick();
Check("new files move", There("Documents", "report.pdf") && There("Music", "song.mp3") && !There("report.pdf"), string.Join(",", Directory.GetFileSystemEntries(downloads)));
Check("the rest stays", There("strange.xyz") && There("old.pdf") && There("photo.jpg") && Directory.Exists(D("Folder.pdf")) && See("strange.xyz")!.Why == "stays");
Check("it is said", told.Count == 2 && told.Contains((report, D("Documents", "report.pdf"))), told.Count);
Check("one job for both, in Downloads", ops.Jobs() is [{ Do: "sort", What: "2 items", Done: 2, CanUndo: true } j0] && j0.Where == downloads, ops.Jobs()[0]);
Check("Ctrl+Z leaves it alone", ops.Last() is null);

// Undo: back, and it stays there, also after a restart
ops.Undo(ops.Jobs()[0].Id); Wait();
Check("undone", There("report.pdf") && There("song.mp3") && File.ReadAllText(report) == "xreport.pdf");
now = now.AddHours(1); Tick();
sorter.Dispose(); sorter = Make(); sorter.Moved += told.AddRange;
now = now.AddHours(1); Tick();
Check("what was undone isn't sorted again", There("report.pdf") && See("report.pdf") is { Why: "back", Due: null }, See("report.pdf"));
Check("unless it's asked for", sorter.Move(["report.pdf", "nothing.pdf", "strange.xyz"]) is null); Wait();
Check("then it goes", There("Documents", "report.pdf") && There("strange.xyz"));
File.Move(D("Documents", "report.pdf"), report); now = now.AddHours(1); Tick();
Check("moved back by hand: it stays too", There("report.pdf"));
Put("report.pdf", "newer"); now = now.AddMinutes(11); Tick();
Check("downloaded again: sorted, and nothing is written over", There("Documents", "report.pdf") && !There("report.pdf"));
Put("report.pdf", "newest"); now = now.AddMinutes(11); Tick();
Check("a taken name gets a number", File.ReadAllText(D("Documents", "report.pdf")) == "newerreport.pdf" && File.ReadAllText(D("Documents", "report (2).pdf")) == "newestreport.pdf");

// Not finished yet
Put("film.mp4"); Put("film.x1.mp4.part"); Put("disk.iso.crdownload"); File.WriteAllText(D("empty.zip"), "");
File.SetLastWriteTimeUtc(D("empty.zip"), now); File.SetCreationTimeUtc(D("empty.zip"), now);
now = now.AddMinutes(11); Tick();
Check("unfinished downloads stay", There("film.mp4") && There("film.x1.mp4.part") && There("disk.iso.crdownload") && There("empty.zip") && See("disk.iso.crdownload") is null);
File.Delete(D("film.x1.mp4.part")); Tick();
Check("and go when they are done", There("Videos", "film.mp4"));
Put("growing.zip"); now = now.AddMinutes(8); Put("growing.zip", "more"); now = now.AddMinutes(5); Tick();
Check("a file that still changes waits", There("growing.zip")); now = now.AddMinutes(6); Tick(); Check("until it stops", There("Archives", "growing.zip"));
Put("dragged.png", date: now.AddYears(-1)); Tick(); Check("moved here with an old date: just arrived", There("dragged.png") && See("dragged.png") is { Due: not null });
now = now.AddMinutes(11); Tick(); Check("and sorted", There("Pictures", "dragged.png"));
Put("future.png", date: now.AddYears(5)); Tick(); now = now.AddMinutes(11); Tick(); Check("a date in the future", There("Pictures", "future.png"));
Put("future old.png", date: now.AddYears(5)); sorter.On = false; sorter.On = true; Tick(); now = now.AddMinutes(11); Tick();
if (OperatingSystem.IsWindows()) Check("one that was there before stays", There("future old.png"));       // elsewhere the date a file was made can't be set

using (var open = new FileStream(Put("open.pdf"), FileMode.Open, FileAccess.Read, FileShare.None))
{
    now = now.AddMinutes(11); Tick(); Check("a file that is open stays", There("open.pdf"));
}
Tick(); Check("and isn't tried again right away", There("open.pdf")); now = now.AddMinutes(3); Tick(); Check("later it goes", There("Documents", "open.pdf"));
Put("ingame.pdf"); game = true; now = now.AddMinutes(11); Tick(); Check("not while a game runs", There("ingame.pdf")); game = false; Tick(); Check("but after it", There("Documents", "ingame.pdf"));

// Rules
Check("nothing to look for", sorter.Put("", " , ", "", "Bills") is not null);
Check("not to Windows", sorter.Put("", "a", "", Path.Combine(system, "x")) is not null && sorter.SetFolder("picture", system) is not null);
Check("not out of Downloads by a trick", sorter.Put("", "a", "", "../x") is not null && sorter.Put("", "a", "", "..") is not null);
Check("a rule", sorter.Put("", "Invoice, فاتورة", "", elsewhere) is null && sorter.Put("", "", "*.psd .ai", D("Design")) is null && sorter.Put("", "keep", "pdf", downloads) is null);
Check("in Downloads only the rest of the path is kept", sorter.Rules.Select(r => r.To).Take(3).SequenceEqual([elsewhere, "Design", ""]), string.Join("|", sorter.Rules.Select(r => r.To)));
Put("My INVOICE 3.pdf"); Put("فاتورة ديسمبر.pdf"); Put("logo.psd"); Put("keep this.pdf"); Put("keep that.jpg");
now = now.AddMinutes(11); Tick();
Check("own rules come first, also to another drive", File.Exists(Path.Combine(elsewhere, "My INVOICE 3.pdf")) && File.Exists(Path.Combine(elsewhere, "فاتورة ديسمبر.pdf")) && There("Design", "logo.psd"));
Check("a rule can keep a file; both parts count", There("keep this.pdf") && There("Pictures", "keep that.jpg"));
var own = sorter.Rules[0].Id;
Directory.Delete(elsewhere, true); Put("invoice 4.pdf"); now = now.AddMinutes(11); Tick();
Check("a folder that is gone isn't made again", There("invoice 4.pdf") && !Directory.Exists(elsewhere) && See("invoice 4.pdf")!.Why == "closed");
sorter.SetRule(own, false); Tick(); Check("a rule that is off: the next one counts", There("Documents", "invoice 4.pdf"));
sorter.RemoveRule(own); sorter.RemoveRule("picture"); Check("only own rules can be removed", sorter.Rules.Count == 8 && sorter.Rules.All(r => r.Id != own));
sorter.SetFolder("picture", ""); Put("stay.png"); now = now.AddMinutes(11); Tick(); Check("a kind that stays", There("stay.png"));

// A failed move is tried again, and isn't taken for sorted
File.WriteAllText(D("Installers"), "a file where the folder should be"); Put("setup.exe"); now = now.AddMinutes(11); Tick();
Check("couldn't be moved", There("setup.exe") && See("setup.exe") is { Why: "", Due: { } due } && due > now, See("setup.exe"));
File.Delete(D("Installers")); now = now.AddMinutes(11); Tick(); Check("the next try", There("Installers", "setup.exe"));

// Turned off and on: what came in between stays
sorter.On = false; now = now.AddMinutes(1); Put("between.pdf"); now = now.AddHours(1); Tick(); sorter.On = true; now = now.AddHours(1); Tick();
Check("only from the moment it's on", There("between.pdf") && See("between.pdf") is { Due: null, Why: "" });
sorter.Wait = 7; Check("only the times there are", sorter.Wait == 10); sorter.Wait = 60;

// The file
sorter.Dispose(); sorter = Make();
Check("remembered", sorter.On && sorter.Wait == 60 && sorter.Rules.Count == 8 && sorter.Rules[0].Endings == "*.psd .ai");
sorter.Dispose(); File.WriteAllText(config, """{"On":true,"Wait":3,"Sorted":null,"Rules":[null,{"Id":"a","Words":null},{"Id":"b"},{"Id":"c","Words":"x","To":"X"},{"Id":"c","Words":"y"},{"Kind":"video","To":"Films"},{"Kind":"nonsense"}]}""");
sorter = Make(); Check("a damaged file", sorter.Wait == 10 && string.Join(",", sorter.Rules.Select(r => $"{r.Id}:{r.To}")) == "c:X,picture:Pictures,video:Films,audio:Music,document:Documents,archive:Archives,app:Installers", string.Join(",", sorter.Rules.Select(r => $"{r.Id}:{r.To}")));
File.WriteAllText(config, "no"); sorter = Make(); Check("an unreadable one: off", !sorter.On && sorter.Rules.Count == 6);
Check("a file can only go to its folder when it's there", sorter.Move(["nothing.pdf"]) is not null);

sorter.Dispose(); ops.Dispose();
Directory.Delete(top, recursive: true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

sealed class NoBin : IRecycleBin
{
    public string? WhyNot(string path, long size) => "There is no Recycle Bin.";
    public string? Put(string path) => throw new IOException();
    public string? Find(string path) => null;
    public void Restore(string token, string to) => throw new IOException();
}
