using System.Diagnostics;
using Drop;

int passed = 0, failed = 0;
void Check(string what, bool ok, object? got = null)
{
    if (ok) { passed++; return; }
    failed++;
    Console.WriteLine($"FAILED  {what}{(got is null ? "" : $"  (got {got})")}");
}

var top = Directory.CreateTempSubdirectory("grim-files").FullName;
string data = Path.Combine(top, "data"), home = Path.Combine(top, "home"), away = Path.Combine(top, "away");
string P(params string[] parts) => Path.Combine([home, .. parts]);
void Put(string path, int size = 10) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, new byte[size]); }

var paused = false;
FileIndex index = null!;
void Start(params string[] roots)
{
    index = new FileIndex(data, () => paused, [P("Program Files")]);
    index.SetRoots(roots);
    index.Start();
}
List<IndexedFile> All(FileQuery? q = null) => index.List(q ?? new FileQuery("all", Limit: 500), P("Received")).Files;
string Names(FileQuery? q = null) => string.Join(",", All(q).Select(f => f.Name).Order(StringComparer.Ordinal));
bool Wait(Func<bool> ok, int seconds = 15)
{
    for (var t = Stopwatch.StartNew(); t.Elapsed.TotalSeconds < seconds; Thread.Sleep(50)) if (!index.IsScanning && ok()) return true;
    return false;
}
void Expect(string what, Func<bool> ok) => Check(what, Wait(ok), Names());

// What is listed and what isn't
Put(P("Pictures", "cat.JPG"), 100); Put(P("Pictures", "Screenshots", "a.png"), 20); Put(P("Desktop", "Screenshot 2026-12-29.png"), 30);
Put(P("Videos", "clip.mp4"), 1000); Put(P("Music", "أغنية جميلة.mp3"), 50); Put(P("Docs", "50% off_final!.pdf"), 5); Put(P("Docs", "500 offers final.pdf"), 6);
Put(P("Docs", "deep", "er", "still", "report.docx"), 7); Put(P("Downloads", "setup.exe"), 8); Put(P("Downloads", "x.zip"), 9); Put(P("Downloads", "data.bin"), 4);
Put(P("Received", "from phone.heic"), 60); Put(P("bin", "mine.txt"), 3);
foreach (var no in new[] { P("Downloads", "movie.mkv.crdownload"), P("Docs", "~$report.docx"), P("Docs", ".hidden", "h.txt"), P("code", "node_modules", "n.js"), P("code", "obj", "o.txt"),
                           P("Program Files", "app.exe"), P("Desktop", "Game.lnk"), P("Games", "steamapps", "common", "g", "texture.png"), P("Received", ".drop-1.part") }) Put(no);
Put(P("code", "app.csproj"), 2);
Directory.CreateSymbolicLink(P("Docs", "loop"), home);

Start(home, P("Docs"));
Expect("the first scan", () => All().Count == 14);
Check("folders inside another are covered by it", index.Roots.Count == 1, string.Join("|", index.Roots));
Check("nothing that should be left out", !All().Any(f => f.Name is "h.txt" or "n.js" or "o.txt" or "app.exe" or "texture.png" or "Game.lnk" || f.Folder.Contains("loop")), Names());
var t = index.Totals(P("Received")).ToDictionary(x => x.View);
Check("pictures", t["picture"] is { Count: 4, Bytes: 210 }, t["picture"]);
Check("the other kinds", t["video"].Count == 1 && t["audio"].Count == 1 && t["document"].Count == 4 && t["archive"].Count == 1 && t["app"].Count == 1 && t["other"].Count == 2, string.Join(" ", t.Values));
Check("kinds add up", Enum.GetNames<FileKind>().Sum(k => t[k.ToLowerInvariant()].Count) == 14);
Check("screenshots", t["shots"] is { Count: 2, Bytes: 50 }, t["shots"]);
Check("the received folder counts as received", t["received"].Count == 1, t["received"]);

// Lists
Check("search takes % and _ literally", Names(new("document", "50% off_final!")) == "50% off_final!.pdf", Names(new("document", "50% off_final!")));
Check("search needs every word, in any order", Names(new("all", "final 500")) == "500 offers final.pdf");
Check("search in Arabic", All(new("all", "جميلة")).Count == 1);
Check("a folder and what is in it", Names(new("all", Folder: P("Docs", "deep"))) == "report.docx" && All(new("all", Folder: P("Doc"))).Count == 0);
var bySize = All(new("all", Sort: "size", Limit: 3));
Check("sorted by size", bySize.Select(f => f.Size).SequenceEqual([1000L, 100, 60]), string.Join(",", bySize.Select(f => f.Size)));
var pages = Enumerable.Range(0, 5).SelectMany(i => All(new("all", Sort: "name", Descending: false, Offset: i * 3, Limit: 3))).Select(f => f.Id).ToList();
Check("pages don't repeat or miss a file", pages.Count == 14 && pages.Distinct().Count() == 14);
Check("recent leaves out the unsorted ones", index.Recent(50).Count == 12);

// Following changes
Put(P("Downloads", "new.pdf"), 11);
Expect("a new file", () => Names().Contains("new.pdf"));
var id = All(new("all", "new.pdf")).Single().Id;
File.WriteAllBytes(P("Downloads", "new.pdf"), new byte[222]);
Expect("a changed size, the same id", () => All(new("all", "new.pdf")) is [{ Size: 222 } f] && f.Id == id);
File.Move(P("Downloads", "new.pdf"), P("Downloads", "renamed.pdf"));
Expect("a rename", () => Names().Contains("renamed.pdf") && !Names().Contains("new.pdf"));
Check("an old id finds nothing", index.Paths([id]).Count == 0, string.Join("|", index.Paths([id])));
Put(Path.Combine(away, "album", "one", "1.flac")); Put(Path.Combine(away, "album", "2.flac"));
Directory.Move(Path.Combine(away, "album"), P("Music", "album"));
Expect("a folder moved in, with what is in it", () => Names().Contains("1.flac") && Names().Contains("2.flac"));
Directory.Move(P("Music", "album"), P("Music", "best album"));
Expect("a renamed folder", () => All(new("all", "flac")) is { Count: 2 } l && l.All(f => f.Folder.Contains("best album")));
Directory.Delete(P("Music", "best album"), recursive: true);
Expect("a deleted folder", () => !Names().Contains("flac"));
Put(P("Docs", ".hidden", "h2.txt")); Put(P("code", "node_modules", "deep", "n2.js")); Put(P("Docs", "seen.txt"));
Expect("changes in left-out folders stay out", () => Names().Contains("seen.txt") && !Names().Contains("h2.txt") && !Names().Contains("n2.js"));
Parallel.For(0, 3000, i => Put(P("many", $"d{i % 60}", $"{i}.txt"), 1));
Expect("many at once", () => All(new("all", Folder: P("many"), Limit: 1)).Count == 1 && index.List(new("all", Folder: P("many")), null).Count == 3000);

// Where files came from
Put(P("Received", "IMG_1.HEIC"), 77);
index.NoteReceived(P("Received", "IMG_1.HEIC"), "RS iPhone");
Expect("a received file knows its device", () => All(new("received", "IMG_1")) is [{ Device: "RS iPhone" }]);
File.Move(P("Received", "IMG_1.HEIC"), P("Pictures", "IMG_1.HEIC"));
Expect("also after it is moved", () => All(new("received", "IMG_1")) is [{ Device: "RS iPhone" } f] && f.Folder == P("Pictures"));
File.Move(P("Pictures", "IMG_1.HEIC"), P("Pictures", "Cat.HEIC"));
Expect("and renamed", () => All(new("received", "Cat")) is [{ Device: "RS iPhone" }]);
index.NoteDrives([new("C:", 5, 10)]); index.NoteDrives([new("C:", 4, 10)]);
Expect("one line a day for each drive", () => index.DriveHistory() is [{ Space.Free: 4 }]);

// While a game runs
paused = true; Thread.Sleep(200);
Put(P("Docs", "while playing.txt")); Thread.Sleep(1500);
Check("nothing is read during a game", !Names().Contains("while playing") && index.IsPaused);
paused = false;
Expect("and it catches up after", () => Names().Contains("while playing.txt"));

// Closed, changed meanwhile, opened again
index.Dispose();
File.Delete(P("Videos", "clip.mp4")); Directory.Delete(P("many"), recursive: true); Put(P("Videos", "while closed.mov"));
File.Move(P("Pictures", "Cat.HEIC"), P("Desktop", "Cat.HEIC"));
Start(home);
Check("the last list is there at once", Wait(() => All().Count > 0), Names());
Expect("then what changed while closed", () => Names().Contains("while closed.mov") && !Names().Contains("clip.mp4") && index.List(new("all", Folder: P("many")), null).Count == 0);
Check("a received file moved while closed", Wait(() => All(new("received", "Cat")) is [{ Device: "RS iPhone" }]));
index.SetRoots([P("Docs")]);
Expect("a folder taken out leaves the list", () => All().All(f => f.Folder.StartsWith(P("Docs"))) && All().Count > 0);
index.SetRoots([Path.Combine(top, "unplugged")]);
Expect("a drive that isn't there", () => All().Count == 0);
Check("the files themselves are untouched", File.Exists(P("Pictures", "cat.JPG")) && File.Exists(P("Docs", "seen.txt")));

// A damaged list starts over, and what can't be found again stays
index.Dispose();
File.WriteAllText(Path.Combine(data, "files.db"), new string('x', 9000));
foreach (var end in new[] { "-wal", "-shm" }) File.Delete(Path.Combine(data, "files.db" + end));
Start(home);
Expect("a damaged list is made again", () => Names().Contains("cat.JPG"));
Check("the history stays", index.DriveHistory().Count == 1 && All(new("received", "Cat")) is [{ Device: "RS iPhone" }]);
index.Dispose();

Directory.Delete(top, recursive: true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
