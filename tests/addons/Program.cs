using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Drop;
using GrimPlugins;

int passed = 0, failed = 0;
void Check(string what, bool ok, object? got = null)
{
    if (ok) { passed++; return; }
    failed++;
    Console.WriteLine($"FAILED  {what}{(got is null ? "" : $"  (got {got})")}");
}

var packed = Path.GetFullPath(args[0]);
var folder = Directory.CreateTempSubdirectory("grim-addons").FullName;
var site = new Site(packed);
var store = new AddOnStore(folder, new HttpClient(site));

Check("the published list", await store.LookAsync() && store.Catalog.Any(a => a.Id == "ask-grim"), store.Catalog.Count);
Check("nothing is here at first", store.Catalog.All(a => !store.Here(a.Id)));

// What comes has to be what was published
site.Change = data => { data[^30] ^= 1; return data; };
try { await store.FetchAsync("ask-grim", _ => { }, default); Check("a changed file is refused", false); } catch (InvalidDataException) { Check("a changed file is refused", !store.Here("ask-grim")); }
site.Change = data => [.. data, 0];
try { await store.FetchAsync("ask-grim", _ => { }, default); Check("a longer file is refused", false); } catch (InvalidDataException) { Check("a longer file is refused", !store.Here("ask-grim")); }
site.Change = null;
site.Down = true;
Check("offline: the list stays", !await store.LookAsync() && store.Catalog.Count > 0 && new AddOnStore(folder, new HttpClient(site)).Catalog.Count == store.Catalog.Count);
site.Down = false;
var full = Directory.CreateTempSubdirectory("grim-addons").FullName;
Directory.CreateDirectory(Path.Combine(full, "catalog.json", "x"));        // nothing can be written there
Check("the list counts when it can't be kept", new AddOnStore(full, new HttpClient(site)) is var unkept && await unkept.LookAsync() && unkept.Catalog.Count == store.Catalog.Count);
Directory.Delete(full, recursive: true);

foreach (var id in store.Catalog.Select(a => a.Id).ToList())
{
    var info = store.Published(id)!;
    await store.FetchAsync(id, _ => { }, default);
    Check($"{id}: it's here", store.Here(id) && !store.Newer(id) && store.Info(id) is { } i && i.Name == info.Name && i.Needs.Length > 0);
    var (addOn, home, page) = store.Open(id);
    Check($"{id}: its page is in its own folder", File.Exists(Path.Combine(store.WebFolder, page, "page.html")) && File.Exists(Path.Combine(store.WebFolder, page, "page.js")) && File.Exists(Path.Combine(store.WebFolder, page, "page.css")), page);
    Check($"{id}: what its page needs in Spotlight", info.Panel is null || File.Exists(Path.Combine(store.WebFolder, page, "panel.js")) && File.Exists(Path.Combine(store.WebFolder, page, "panel.css")));
    var grim = new FakeGrim(store, id);
    Directory.CreateDirectory(grim.Folder);
    addOn.Start(grim);
    await addOn.OnMessageAsync("show", []);
    for (var n = 0; n < 50 && grim.Said.IsEmpty; n++) await Task.Delay(20);
    Check($"{id}: it answers its page", !grim.Said.IsEmpty);
    if (id == "ask-grim")
    {
        await addOn.OnMessageAsync("ask", new() { ["text"] = "Skip this song" });
        Check("ask-grim: a plain command goes to Grim without an AI", grim.Did.Contains("music {\"do\":\"next\"}"), string.Join("; ", grim.Did));
        addOn.OnShortcut();
        Check("ask-grim: its shortcut opens its window", grim.Panel == 1);
        await addOn.OnMessageAsync("ruleSave", new() { ["name"] = "mine", ["use"] = "always", ["about"] = "", ["text"] = "- Short" });
        Check("ask-grim: a rule is kept where backups look", Directory.EnumerateFiles(Path.Combine(grim.Folder, "keep"), "mine.md", SearchOption.AllDirectories).Any());
    }
    Check($"{id}: nothing went wrong", grim.Problems.IsEmpty, string.Join("; ", grim.Problems));
    addOn.Dispose();
    home.Unload();
}

// Changed on the disk afterwards
var file = Path.Combine(folder, "ask-grim.zip");
var good = File.ReadAllBytes(file);
File.WriteAllBytes(file, [.. good, 1]);
try { store.Open("ask-grim"); Check("a changed file isn't started", false); } catch (InvalidDataException) { Check("a changed file isn't started", true); }
File.WriteAllBytes(file, good);

// What it leaves
Directory.CreateDirectory(store.SharedFolder("ai"));
var sharers = store.Catalog.Where(a => a.Shares.Contains("ai")).Select(a => a.Id).ToList();
foreach (var id in sharers)
{
    Check($"{id}: what is shared stays for the others", Directory.Exists(store.SharedFolder("ai")));
    store.Remove(id, sharers.Skip(sharers.IndexOf(id)));
    Check($"{id}: nothing of it is left", !store.Here(id) && !Directory.Exists(store.DataFolder(id)) && Directory.GetDirectories(store.WebFolder, id + "-*").Length == 0);
}
Check("what was shared goes with the last one", !Directory.Exists(store.SharedFolder("ai")));
try { store.SharedFolder("../x"); Check("a shared folder can't be elsewhere", false); } catch (ArgumentException) { Check("a shared folder can't be elsewhere", true); }

Directory.Delete(folder, recursive: true);
Console.WriteLine(failed == 0 ? $"All {passed} good" : $"{failed} failed");
return failed == 0 ? 0 : 1;

/// The release on GitHub.
sealed class Site(string packed) : HttpMessageHandler
{
    public Func<byte[], byte[]>? Change;
    public bool Down;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (Down) throw new HttpRequestException("no internet");
        var name = request.RequestUri!.AbsoluteUri.Replace($"https://github.com/alsh3la/GrimDrop/releases/download/addons-v{AddOnStore.Api}/", "");
        var data = await File.ReadAllBytesAsync(Path.Combine(packed, name), ct);
        return new(HttpStatusCode.OK) { Content = new ByteArrayContent(name.EndsWith(".zip") && Change is not null ? Change(data) : data) };
    }
}

sealed class FakeGrim(AddOnStore store, string id) : IGrim
{
    public ConcurrentQueue<string> Said = [], Did = [], Problems = [];
    public int Panel;
    public string Folder => store.DataFolder(id);
    public string Shared(string name) => store.SharedFolder(name);
    public void Show(object message) => Said.Enqueue(JsonSerializer.Serialize(message));
    public void Run(Action what) { lock (this) what(); }
    public void Notice(string title, string text) { }
    public void Log(string text, Exception? problem = null) { if (problem is not null) Problems.Enqueue($"{text}: {problem.Message}"); }
    public bool Watched => true;
    public bool GameRunning => false;
    public event Action? GameChanged { add { } remove { } }
    public void TogglePanel() => Panel++;
    public void OpenLink(string url) { }
    public void Copy(string text) { }
    public void ShowInFolder(string path) { }
    public Task<string?> PickFileAsync(params string[] types) => Task.FromResult<string?>(null);
    public Task<string?> SaveFileAsync(string name) => Task.FromResult<string?>(null);
    public Task<GrimAnswer> DoAsync(string what, JsonObject with, CancellationToken ct = default) { Did.Enqueue($"{what} {with.ToJsonString()}"); return Task.FromResult(new GrimAnswer("Done.")); }
}
