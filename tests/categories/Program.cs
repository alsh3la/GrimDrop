using Drop;

void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
    if (!ok) Environment.Exit(1);
}

var file = Path.Combine(Path.GetTempPath(), $"grim-categories-{Guid.NewGuid():N}.json");
var list = new AppCategories(file);
var changes = 0;
list.Changed += () => changes++;
Check(list.All.Count == 0, "starts empty");
var video = list.Put(null, " Video editing ", "film").Id!;
var tools = list.Put(null, "أدوات", "<svg>").Id!;
Check(list.Find(video) is { Name: "Video editing", Icon: "film" } && list.Find(tools) is { Name: "أدوات", Icon: "folder" }, "two categories, only known kinds of icon names");
foreach (var (name, why) in new[] { (" ", "no name"), ("VIDEO editing", "taken"), (new string('a', 41), "too long"), ("a\nb", "two lines") })
    Check(list.Put(null, name, "film") is { Problem.Length: > 5, Id: null }, "refuses " + why);
Check(list.Put(video, "video Editing", "scissors") is { Problem: null } && list.All.Count == 2 && list.Find(video)!.Icon == "scissors", "its own name in other letters");

const string resolve = @"C:\Program Files\Blackmagic\Resolve.exe", portable = @"D:\Portable\ffmpeg gui.exe";
Check(list.Add(video, [("Resolve", resolve), ("Clipchamp", "app:Clipchamp_x!App"), ("", portable), ("again", resolve.ToUpperInvariant())]) == 3, "each once");
Check(list.Find(video)!.Apps.Select(a => a.Name).SequenceEqual(["Clipchamp", "ffmpeg gui.exe", "Resolve"]), "by name");
Check(list.Add(video, [("x", @"C:\a.bat"), ("x", "a.exe"), ("x", "https://a.exe"), ("x", "app:"), ("x", ""), ("x", "C:\\a\n.exe"), ("x", "/bin/a.exe")]) == 0, "only programs with a full path, and Start's apps");
Check(AppCategories.IsTarget(@"\\nas\tools\a.exe"), "from a network folder");

string Id(string name) => list.All.SelectMany(c => c.Apps).First(a => a.Name == name).Id;
list.Rename(Id("ffmpeg gui.exe"), "  A converter ");
Check(list.Find(video)!.Apps[0].Name == "A converter", "renamed, and in its new place");
list.Rename(Id("A converter"), "  ");
Check(Id("A converter") is not null, "never without a name");
list.MoveApp(Id("A converter"), tools);
Check(list.Find(tools)!.Apps.Single().Target == portable && list.Find(video)!.Apps.Count == 2, "moved to another category");
list.Add(video, [("Copy", portable)]);
list.MoveApp(Id("Copy"), tools);
Check(list.Find(tools)!.Apps.Count == 1 && list.Find(video)!.Apps.Count == 2, "there already: only leaves the old one");
list.SetProgram(Id("Resolve"), @"E:\Resolve.exe");
Check(list.FindApp(Id("Resolve"))!.Value.App.Target == @"E:\Resolve.exe", "another .exe");
var before = changes;
list.SetProgram(Id("Resolve"), "x.txt"); list.MoveApp(Id("Resolve"), "nowhere"); list.Move(video, -1); list.Move(tools, 1); list.Remove("nowhere"); list.RemoveApp("nowhere");
Check(changes == before, "nothing happens when it can't");
list.Move(tools, -1);
Check(list.All[0].Id == tools, "a category goes up");

string All(AppCategories l) => string.Join("|", l.All.Select(c => $"{c.Name},{c.Icon}:{string.Join(",", c.Apps.Select(a => a.Name + "=" + a.Target))}"));
Check(All(new AppCategories(file)) == All(list), "read again");
list.RemoveApp(Id("Resolve")); list.Remove(tools);
Check(All(new AppCategories(file)) == "video Editing,scissors:Clipchamp=app:Clipchamp_x!App", "removed");

File.WriteAllText(file, """{"Categories":[null,{"Name":""},{"Id":"x","Name":"A","Icon":null,"Apps":[null,{"Name":null,"Target":"C:\\a.exe"},{"Name":"b","Target":"cmd /c x"},{"Name":"c","Target":null}]},{"Id":"x","Name":"a"},{"Name":"B","Apps":null}]}""");
list = new AppCategories(file);
Check(All(list) == @"A,folder:a.exe=C:\a.exe|B,folder:" && list.All[0].Id != list.All[1].Id, "a file edited by hand: only what is allowed");
File.WriteAllText(file, "{broken");
Check(new AppCategories(file).All.Count == 0, "a broken file");
list = new AppCategories(file);
for (var i = 0; i < 45; i++) list.Put(null, "c" + i, null);
Check(list.All.Count == 40 && list.Add(list.All[0].Id, Enumerable.Range(0, 250).Select(i => ("x", $@"C:\{i}.exe"))) == 200, "not without end");
File.Delete(file);
Console.WriteLine("Categories OK");
