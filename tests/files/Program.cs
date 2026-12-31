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

// Games, days, songs and words
Put(P("Videos", "Captures", "Hollow Knight 2026-12-29 20-15-09.png"), 21); Put(P("Videos", "Captures", "Hollow Knight 12_28_2026 8_15_09 PM.mp4"), 22);
Put(P("Videos", "NVIDIA", "Celeste", "Celeste Screenshot 2026.12.27 - 10.00.00.01.png"), 23); Put(P("Steam", "760", "remote", "367520", "screenshots", "20261229_1.jpg"), 24);
Put(P("Steam", "760", "remote", "367520", "screenshots", "thumbnails", "20261229_1.jpg"), 25); Put(P("Received", "IMG_0042.PNG"), 26); Put(P("Pictures", "Trip 2026-05-01 beach.jpg"), 27);
Expect("captures", () => All(new("shots", "", Limit: 100)).Count == 6);
var byGame = index.List(new FileQuery("shots") { Group = "game", Heads = true }, null);
Check("by game, the rest last", string.Join(",", byGame.Groups!.Select(g => $"{g.Name}:{g.Count}")) == "Celeste:1,Hollow Knight:1,Steam game 367520:1,:3", string.Join(",", byGame.Groups!.Select(g => $"{g.Name}:{g.Count}")));
Check("the parts are in the order of the files", byGame.Files.Select(f => f.Game ?? "").Distinct().SequenceEqual(byGame.Groups!.Select(g => g.Name)));
Check("a clip knows its game", All(new("video", "Hollow")) is [{ Game: "Hollow Knight" }]);
string[] own = ["Hollow Knight Recording 2026-12-31 08.40.12.mp4", "Recording 2026-12-31 08.40.12.mp4", "Screen Recording 2026-12-31 084012.mp4", "Hollow Knight Screenshot 2026-12-31 08.40.12.png", "Screenshot 2026-12-31 08.40.12 (2).png"];
var ownGames = string.Join("|", own.Select(n => FileKinds.GameOf(P("Videos", "Screen Recordings"), n)));
Check("Grim's own screenshots and recordings know their game", ownGames == "Hollow Knight|||Hollow Knight|", ownGames);
Check("a recording elsewhere isn't a game's", FileKinds.GameOf(P("Music"), "Piano Recording 2026-12-31 08.40.12.mp4") is null);
Check("Grim's own screenshots are screenshots", FileKinds.IsScreenshot(P("Desktop"), own[3]) && FileKinds.IsScreenshot(P("Desktop"), own[4]));
var byDay = index.List(new FileQuery("all") { Group = "day", Heads = true }, null);
Check("by day adds up", byDay.Groups!.Sum(g => g.Count) == byDay.Count && byDay.Groups!.All(g => DateOnly.TryParse(g.Name, out _)));
index.SetShots(new Dictionary<string, bool> { [P("Received", "IMG_0042.PNG")] = false, [P("Pictures", "cat.JPG")] = true });
Expect("what the user says counts", () => Names(new("shots")) is var n && !n.Contains("IMG_0042") && n.Contains("cat.JPG"));
index.SetShots(new Dictionary<string, bool>());
Expect("and can be taken back", () => Names(new("shots")) is var n && n.Contains("IMG_0042") && !n.Contains("cat.JPG"));
var unread = index.Unread(words: false, 50);
Check("songs and videos to read", unread.Count == 3 && unread.All(u => u.Kind is FileKind.Audio or FileKind.Video), string.Join("|", unread));
var song = unread.Single(u => u.Kind == FileKind.Audio);
index.SaveFacts(song, new FileFacts("Beautiful", "Fairuz", "Best", 3, 245.5), words: false);
Expect("a song's facts", () => All(new("audio")) is [{ Facts: { Artist: "Fairuz", Seconds: 245.5 } }] && index.Unread(false, 50).Count == 2);
Check("found by artist", All(new FileQuery("audio", "fairuz") { Deep = true }).Count == 1 && All(new("audio", "fairuz")).Count == 0);
var shot = index.Unread(words: true, 50).Single(u => u.Path.EndsWith("a.png"));
index.SaveFacts(shot, new FileFacts(Words: "Boss defeated\nمرحبا"), words: true);
Expect("words in a screenshot", () => All(new FileQuery("shots", "defeated مرحبا") { Deep = true }) is [{ Name: "a.png" }] && index.Words(shot.Path)!.StartsWith("Boss"));
File.WriteAllBytes(shot.Path, new byte[33]);
Expect("a changed picture is read again", () => index.Unread(true, 50).Any(u => u.Path == shot.Path && u.Size == 33));
index.SaveFacts(shot, new FileFacts(Words: "old"), words: true);
Thread.Sleep(900);
Check("words of the old picture don't count for the new one", index.Words(shot.Path) is null);
index.NoteWatched(P("Videos", "clip.mp4"), 65, 100); index.NoteWatched(P("Videos", "Captures", "Hollow Knight 12_28_2026 8_15_09 PM.mp4"), 99, 100);
Expect("continue watching, without the ones seen to the end", () => Names(new("watching")) == "clip.mp4" && index.Watched(P("Videos", "clip.mp4")) is (65, 100));

// Collections
string Rule(bool any, FileTest one, FileTest? two = null, FileTest? three = null) => Names(new FileQuery("all", Limit: 500) { Rule = FileCollection.Clean(any, new[] { one, two, three }.OfType<FileTest>()) });
Check("all conditions", Rule(false, new("kind", "is", "document"), new("folder", "is", P("Docs")), new("name", "not", "offers")) == "50% off_final!.pdf,report.docx,seen.txt", Rule(false, new("kind", "is", "document"), new("folder", "is", P("Docs")), new("name", "not", "offers")));
Check("any condition", Rule(true, new("kind", "is", "archive"), new("kind", "is", "app")) == "setup.exe,x.zip");
Check("size and age", Rule(false, new("size", "more", "0.0009"), new("age", "less", "1")) == "clip.mp4" && Rule(false, new("age", "more", "1")) == "");
Check("device and length", Rule(false, new("device", "is", "iphone")) == "Cat.HEIC" && Rule(false, new("length", "more", "4")) == "أغنية جميلة.mp3" && Rule(false, new("length", "less", "4")) == "");
Check("nothing the editor can't make gets in", FileCollection.Clean(false, [new("kind; DROP TABLE files", "is", "x"), new("name", "=", "x")]).Tests.Count == 0 && Rule(false, new FileTest("name", "is", "x' OR 1=1 --")) == "");
Check("the ready-made ones work", FileCollection.ReadyMade(P("Downloads")).All(c => index.List(new FileQuery("all") { Rule = c.Rule }, P("Received")).Count >= 0) && index.Count(new FileQuery("all") { Rule = FileCollection.ReadyMade(P("Downloads"))[1].Rule }, P("Received")) == 3,
    index.Count(new FileQuery("all") { Rule = FileCollection.ReadyMade(P("Downloads"))[1].Rule }, P("Received")));

// Selecting a stretch of a list
var stretch = index.Ids(new("all", Sort: "name", Descending: false), null, 2, 5);
Check("ids are those of the list", stretch.SequenceEqual(All(new("all", Sort: "name", Descending: false, Offset: 2, Limit: 5)).Select(f => f.Id)));

// Tags follow their files. Off Windows a file has no number, so here a table stands in for Windows' own.
var numbers = new Dictionary<string, string>();
FileMarks Marks() => new(p => OperatingSystem.IsWindows() ? FileKeys.Of(p) : numbers.GetValueOrDefault(p), (was, key) => OperatingSystem.IsWindows() ? FileKeys.Find(was, key) : numbers.FirstOrDefault(n => n.Value == key && File.Exists(n.Key)).Key, index.Same);
string pdf = P("Docs", "50% off_final!.pdf"), report = P("Docs", "deep", "er", "still", "report.docx");
numbers[pdf] = "V-1"; numbers[report] = "V-2";
var marks = Marks();
marks.Tag([pdf, report], "Bills", true); marks.Star([report], true); marks.Star([P("Docs")], true);
Check("tags and stars", marks.With("bills").Count == 2 && marks.With("").Count == 2 && marks.Of(report) is (true, ["Bills"]));
index.SetMarks([(pdf, "Bills"), (report, "Bills"), (report, "")]);
Expect("lists by tag", () => Names(new FileQuery("all") { Tag = "bills" }) == "50% off_final!.pdf,report.docx" && Names(new FileQuery("document") { Tag = "" }) == "report.docx");
Check("collections by tag", Rule(false, new("tag", "is", "Bills"), new("favorite", "not", "")) == "50% off_final!.pdf", Rule(false, new("tag", "is", "Bills"), new("favorite", "not", "")));
// Renamed and moved while Grim is closed
var saved = marks.All();
File.Move(pdf, P("Desktop", "bill.pdf")); numbers.Remove(pdf); numbers[P("Desktop", "bill.pdf")] = "V-1";
marks = Marks(); marks.Load(saved); Check("a lost one is noticed", marks.AnyLost()); marks.Check(DateTime.Now); Check("and found", !marks.AnyLost());
Check("a tag survives a rename and a move", marks.With("Bills").Contains(P("Desktop", "bill.pdf")) && marks.Missing == 0, string.Join("|", marks.With("Bills")));
Directory.Move(P("Docs", "deep"), P("Docs", "deeper"));
marks.Moved(P("Docs", "deep"), P("Docs", "deeper"));
report = P("Docs", "deeper", "er", "still", "report.docx");
Check("and its folder being renamed", marks.Of(report) is (true, ["Bills"]));
// To another drive: a new number, the same name, size and date
File.WriteAllBytes(P("Docs", "deeper", "contract.pdf"), new byte[4321]);
marks.Tag([P("Docs", "deeper", "contract.pdf")], "Bills", true);
var date = File.GetLastWriteTimeUtc(P("Docs", "deeper", "contract.pdf"));
File.Copy(P("Docs", "deeper", "contract.pdf"), P("Music", "contract.pdf")); File.SetLastWriteTimeUtc(P("Music", "contract.pdf"), date); File.Delete(P("Docs", "deeper", "contract.pdf"));
Expect("the copy is listed", () => index.Same("contract.pdf", 4321) is [var one] && one == P("Music", "contract.pdf"));
marks.Check(DateTime.Now);
Check("found on another drive", marks.Of(P("Music", "contract.pdf")).Tags is ["Bills"], string.Join("|", marks.With("Bills")));
File.Delete(P("Music", "contract.pdf"));
marks.Check(DateTime.Now); marks.Check(DateTime.Now.AddDays(89));
Check("a missing file keeps its tags", marks.Missing == 1 && marks.All().Any(m => m.Path == P("Music", "contract.pdf")));
marks.Check(DateTime.Now.AddDays(91));
Check("for 90 days", marks.Missing == 0 && marks.All().All(m => m.Path != P("Music", "contract.pdf")));
marks.RenameTag("Bills", "Money"); Check("a renamed tag", marks.With("Money").Count == 2 && marks.With("Bills").Count == 0);
marks.RenameTag("Money", null); Check("a deleted tag leaves the stars", marks.All().Count == 2 && marks.With("").Count == 2);
File.Move(P("Desktop", "bill.pdf"), pdf); Directory.Move(P("Docs", "deeper"), P("Docs", "deep"));

// The Folders tab: what is on the disk, also where the index doesn't look
var ids = new PathIds();
using (var folder = new FolderView(ids))
{
    FileQuery In(string path, string sort = "name", bool desc = false, string text = "", int offset = 0) => new("dir", text, path, sort, desc, offset);
    foreach (var n in new[] { "10.txt", "9.txt", "b.txt", "A.txt" }) Put(Path.Combine(away, "f", n), n.Length);
    Put(Path.Combine(away, "f", "zz", "in.txt")); Put(Path.Combine(away, "f", ".secret"));
    var l = await folder.ListAsync(In(Path.Combine(away, "f")), false);
    Check("folders first, names as people count", string.Join(",", l.Files.Select(f => f.Name)) == "zz,9.txt,10.txt,A.txt,b.txt", string.Join(",", l.Files.Select(f => f.Name)));
    Check("hidden ones only when asked", (await folder.ListAsync(In(Path.Combine(away, "f")), true)).Count == 6);
    Check("sorted the other way, folders still first", (await folder.ListAsync(In(Path.Combine(away, "f"), desc: true), false)).Files.Select(f => f.Name).Take(2).SequenceEqual(["zz", "b.txt"]));
    Check("ids lead back to paths", ids.Path(l.Files[1].Id) == Path.Combine(away, "f", "9.txt") && ids.Path(5) is null && ids.Path(-99999) is null);
    Check("typing finds the next one", await folder.FindAsync(In(Path.Combine(away, "f")), false, "b", 0) == 4 && await folder.FindAsync(In(Path.Combine(away, "f")), false, "q", 0) == -1);
    Check("a folder that isn't there says so", (await folder.ListAsync(In(Path.Combine(away, "gone")), false)) is { Count: 0, Error: not null });
    await folder.ListAsync(In(Path.Combine(away, "f")), false);
    var told = new ManualResetEventSlim(); folder.Changed += told.Set;
    Put(Path.Combine(away, "f", "new.txt"));
    Check("the open folder follows changes", told.Wait(5000) && (await folder.ListAsync(In(Path.Combine(away, "f")), false)).Files.Any(f => f.Name == "new.txt"));
    Directory.CreateDirectory(Path.Combine(away, "big")); Parallel.For(0, 10_000, i => File.WriteAllBytes(Path.Combine(away, "big", $"{i}.txt"), []));
    var clock = Stopwatch.StartNew();
    Check("10,000 files", (await folder.ListAsync(In(Path.Combine(away, "big"), offset: 9_990), false)) is { Count: 10_000 } big && big.Files[^1].Name == "9999.txt" && clock.ElapsedMilliseconds < 5000, clock.ElapsedMilliseconds);
    Check("the tree", FolderView.Folders(Path.Combine(away, "f"), false) is [var only] && only.EndsWith("zz"));
}

// Storage
{
    string S(params string[] parts) => Path.Combine([away, "drive", .. parts]);
    byte[] Bytes(int size, int seed) { var b = new byte[size]; new Random(seed).NextBytes(b); return b; }
    string W(byte[] bytes, params string[] parts) { Directory.CreateDirectory(Path.GetDirectoryName(S(parts))!); File.WriteAllBytes(S(parts), bytes); return S(parts); }
    using (var hole = File.Create(Path.Combine(Directory.CreateDirectory(S("Games", "Big")).FullName, "data.pak"))) hole.SetLength(300_000_000);
    W(Bytes(12_000_000, 1), "Videos", "a.mp4"); W(Bytes(1000, 2), "Videos", "small.txt"); W(Bytes(500, 3), "top.txt");
    Check("games are left alone", FileKinds.OfGame(@"D:\SteamLibrary\steamapps\common\x\a.pak") && !FileKinds.OfGame(@"D:\Videos\steam.mp4"));
    if (!OperatingSystem.IsWindows()) Directory.CreateSymbolicLink(S("Loop"), S());
    long told = 0;
    var map = StorageMap.Scan(S(), (_, bytes) => told = bytes, default);
    var all = map.In(S())!;
    Check("a drive by size", all.Size == 312_001_500 && all.Files == 4 && all.Items.Select(i => i.Name).SequenceEqual(["Games", "Videos"]) && all.RestSize == 500 && told == all.Size, $"{all.Size} {all.Files} {string.Join(",", all.Items.Select(i => i.Name))} {all.RestSize}");
    Check("a folder in it", map.In(S("Videos")) is { Files: 2, RestSize: 1000, RestFiles: 1 } v && v.Items is [{ Name: "a.mp4", Folder: false }] && map.In(S("nope")) is null);
    Check("the largest files", map.Largest.Select(l => l.Name).SequenceEqual(["data.pak", "a.mp4"]));
    var before = map.Remember();
    using (var hole = File.Open(S("Games", "Big", "data.pak"), FileMode.Open)) hole.SetLength(700_000_000);
    var grew = StorageMap.Grew(before, StorageMap.Scan(S(), null, default).Remember());
    Check("what grew, named once", grew is [{ By: 400_000_000 } one] && one.Path == S("Games", "Big"), string.Join("|", grew));
    var looks = Path.Combine(away, "looks.json");
    map.Save(looks); Check("two looks on one day are one", StorageMap.Scan(S(), null, default).Save(looks) is { Before: null, Now: not null });
    for (var i = 0; i < 400; i++) { var dir = Directory.CreateDirectory(Path.Combine(S(), "many", $"{i % 20}", $"{i}")).FullName; File.WriteAllBytes(Path.Combine(dir, "a.bin"), new byte[i]); }
    for (var n = 0; n < 5; n++) { var sum = StorageMap.Scan(S(), null, default).In(Path.Combine(S(), "many")); Check("folders read side by side add up", sum is { Files: 400, Size: 79800 }); }
    using (var stop = new CancellationTokenSource()) { stop.Cancel(); try { StorageMap.Scan(S(), null, stop.Token); Check("a scan can be stopped", false); } catch (OperationCanceledException) { } }

    var same = Bytes(2_000_000, 7); var middle = (byte[])same.Clone(); middle[1_000_000] ^= 1;
    string d1 = W(same, "d", "one.bin"), d2 = W(same, "d", "two.bin"), d3 = W(middle, "d", "almost.bin"), d4 = W(same, "d", "x", "three.bin");
    File.SetLastWriteTimeUtc(d2, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    var dup = FileDuplicates.Find(new[] { d1, d2, d3, d4 }.Select(p => (p, 2_000_000L)), FileKeys.Of, null, default);
    Check("exact copies only, the oldest first", dup.Groups is [{ Extra: 4_000_000 } g] && g.Copies.Count == 3 && g.Copies[0].Path == d2, string.Join("|", dup.Groups.SelectMany(x => x.Copies)));
    Check("extra copies may go", dup.Allowed([d1, d4]) is ({ Count: 2 }, null) && dup.Allowed([d3]).Go.Count == 1);
    Check("never all of them", dup.Allowed([d1, d2, d4]) is ({ Count: 0 }, not null));
    File.AppendAllText(d2, "x");
    Check("the one that stays must still be the same", dup.Allowed([d1, d4]) is ({ Count: 0 }, not null));
    File.Delete(d4); File.WriteAllBytes(d2, same);
    Check("what is left", dup.Left().Groups is [{ Copies.Count: 2 }]);
    File.Delete(d1); Check("one is no duplicate", dup.Left().Groups.Count == 0);
}

// Previews
string T(string name, byte[] bytes) { var path = Path.Combine(away, name); File.WriteAllBytes(path, bytes); return path; }
Check("text", FilePreview.Text(T("t.txt", "سطر\nline <b>"u8.ToArray())) is { Text: "سطر\nline <b>", More: false });
Check("text cut in the middle of a letter", FilePreview.Text(T("long.txt", System.Text.Encoding.UTF8.GetBytes("a" + string.Concat(Enumerable.Repeat("س", 200_000))))) is { More: true } cut && !cut.Text.Contains('\uFFFD') && cut.Text.EndsWith('س'));
Check("many lines", FilePreview.Text(T("lines.txt", System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("x\n", 5000))))) is { More: true } many && many.Text.Count(c => c == '\n') == 3000);
Check("UTF-16", FilePreview.Text(T("u16.txt", [0xFF, 0xFE, .. System.Text.Encoding.Unicode.GetBytes("Grim")])) is { Text: "Grim" });
Check("programs aren't text", FilePreview.Text(T("p.bin", [77, 90, 0, 3])) is null && FilePreview.Text(T("q.bin", [1, 2, 3, 4, 5, 6, 7, 8])) is null);
using (var z = System.IO.Compression.ZipFile.Open(Path.Combine(away, "t.zip"), System.IO.Compression.ZipArchiveMode.Create)) { using (var w = z.CreateEntry("a/ملف.txt").Open()) w.Write(new byte[100]); z.CreateEntry("a/"); }
Check("what is in a .zip", FilePreview.Zip(Path.Combine(away, "t.zip")) is { Count: 1, Bytes: 100 } inZip && inZip.Entries[0].Name == "a/ملف.txt");
try { FilePreview.Zip(T("bad.zip", [1, 2, 3])); Check("a damaged .zip", false); } catch (InvalidDataException) { }
Check("parts of a video", FilePreview.Range("bytes=5-", 100, 10) is (5, 14) && FilePreview.Range("bytes=90-200", 100, 50) is (90, 99) && FilePreview.Range("bytes=-7", 100, 50) is (93, 99) && FilePreview.Range(null, 100, 500) is (0, 99) && FilePreview.Range("bytes=100-", 100, 10) is null && FilePreview.Range("bytes=x", 0, 10) is null);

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
