using System.Net;
using System.Text;
using System.Text.Json;
using Drop;

int passed = 0, failed = 0;
void Check(string what, bool ok, object? got = null)
{
    if (ok) { passed++; return; }
    failed++;
    Console.WriteLine($"FAILED  {what}{(got is null ? "" : $"  (got {got})")}");
}

var root = Directory.CreateTempSubdirectory("grim-botfiles").FullName;
var bot = Path.Combine(root, "bot");
string At(params string[] parts) => Path.Combine([bot, .. parts]);
var github = new GitHub();
var http = new HttpClient(github);

Check("Git's hash", BotFiles.BlobSha("hello\n"u8.ToArray()) == "ce013625030ba8dba906f756967f9e9ca394464a");

github.Files = new() { ["launcher.py"] = "v1\n", ["setup.bat"] = "@echo off\r\n", ["cloud/src/worker.js"] = "const WORKER_VERSION = 1\n" };
var r = await BotFiles.FetchAsync(http, bot);
Check("a new folder gets every file", r is { Added: 3, Replaced: 0 } && File.ReadAllText(At("cloud", "src", "worker.js")).Contains("= 1"), r);
Check("byte for byte", File.ReadAllText(At("setup.bat")) == "@echo off\r\n" && BotFiles.Has(bot));
Check("nothing left over", !Directory.Exists(At(".fetch")) && !Directory.Exists(At("previous")));

File.WriteAllText(At("config.json"), "mine");
File.WriteAllText(At("launcher.py"), "v1\r\n");                      // the way Git on Windows writes it
github.Downloads = 0;
r = await BotFiles.FetchAsync(http, bot);
Check("the same files aren't fetched again", r is { Added: 0, Replaced: 0 } && github.Downloads == 0, r);

github.Files["launcher.py"] = "v2\n";
github.Files["chat.py"] = "new\n";
r = await BotFiles.FetchAsync(http, bot);
Check("only what changed", r is { Added: 1, Replaced: 1 } && github.Downloads == 2, r);
Check("the old one is kept", File.ReadAllText(At("launcher.py")) == "v2\n" && File.ReadAllText(At("previous", "launcher.py")) == "v1\r\n");
Check("settings stay", File.ReadAllText(At("config.json")) == "mine");

async Task Refused(string what, Action<GitHub> set)
{
    github.Files = new() { ["launcher.py"] = "v3\n", ["setup.bat"] = "v3\n" };
    set(github);
    try { await BotFiles.FetchAsync(http, bot); Check(what, false, "no error"); }
    catch (Exception ex) when (ex is InvalidDataException or HttpRequestException)
    {
        Check(what, File.ReadAllText(At("launcher.py")) == "v2\n" && !Directory.Exists(At(".fetch")), ex.Message);
        Check(what + " (in plain words)", BotFiles.Friendly(ex).Length > 10);
    }
    github.Broken = github.Missing = null;
}
await Refused("a damaged file changes nothing", g => g.Broken = "setup.bat");
await Refused("a lost file changes nothing", g => g.Missing = "setup.bat");
await Refused("a path out of the folder is refused", g => g.Files["../evil.py"] = "x");
Check("and isn't written", !File.Exists(Path.Combine(root, "evil.py")));
await Refused("a repository without the bot is refused", g => g.Files.Remove("launcher.py"));

var clone = Directory.CreateDirectory(Path.Combine(root, "GrimDrop")).FullName;
var inClone = Directory.CreateDirectory(Path.Combine(clone, "MusicBot")).FullName;
Directory.CreateDirectory(Path.Combine(clone, ".git"));
Check("another repository isn't a GrimDrop clone", BotFiles.CloneRoot(inClone) is null);
File.WriteAllText(Path.Combine(clone, "Drop.csproj"), "");
Check("a GrimDrop clone is found", BotFiles.CloneRoot(inClone + Path.DirectorySeparatorChar) == clone && BotFiles.CloneRoot(bot) is null);

// The real one, only when asked: dotnet run --project tests/botfiles -- live
if (args.Contains("live"))
{
    var live = Path.Combine(root, "live");
    using var web = new HttpClient();
    r = await BotFiles.FetchAsync(web, live);
    Check("from GitHub", r.Added > 10 && BotFiles.Has(live), r);
    Check("and again", await BotFiles.FetchAsync(web, live) is { Added: 0, Replaced: 0 });
}

Directory.Delete(root, recursive: true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

/// Answers like api.github.com and raw.githubusercontent.com.
sealed class GitHub : HttpMessageHandler
{
    public Dictionary<string, string> Files = [];
    public string? Broken, Missing;
    public int Downloads;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
    {
        var url = Uri.UnescapeDataString(request.RequestUri!.AbsoluteUri);
        string? text = null;
        const string raw = "https://raw.githubusercontent.com/alsh3la/GrimDrop/c0ffee/MusicBot/";
        if (url.EndsWith("/commits/main")) text = """{"sha":"c0ffee"}""";
        else if (url.Contains("/git/trees/c0ffee:MusicBot?recursive=1"))
            text = JsonSerializer.Serialize(new
            {
                truncated = false,
                tree = Files.Select(f => (object)new { path = f.Key, type = "blob", sha = BotFiles.BlobSha(Encoding.UTF8.GetBytes(f.Value)), size = f.Value.Length })
                    .Append(new { path = "cloud", type = "tree", sha = "0" }),
            });
        else if (url.StartsWith(raw) && url[raw.Length..] is var path && path != Missing && Files.TryGetValue(path, out var file))
        {
            Downloads++;
            text = path == Broken ? file[..^1] : file;
        }
        return Task.FromResult(text is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)) });
    }
}
