using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GrimPlugins;

namespace Drop;

/// What an add-on says about itself (plugin.json). In the published list it also has the size and the fingerprint of its file.
public sealed class AddOnInfo
{
    public sealed class Keys { public string Label { get; set; } = ""; public uint Mods { get; set; } public uint Key { get; set; } public string About { get; set; } = ""; }
    public sealed class PanelInfo { public string Placeholder { get; set; } = ""; public string? Result { get; set; } public string? ResultAbout { get; set; } }

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string About { get; set; } = "";
    public string Icon { get; set; } = "";
    public string[] Needs { get; set; } = [];
    public string? Leaves { get; set; }
    public Keys? Shortcut { get; set; }
    public PanelInfo? Panel { get; set; }
    public string[] Shares { get; set; } = [];
    public string File { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
}

/// The add-ons on this PC and the published ones. They are not part of Grim: the workflow "Add-ons" builds the Plugins folder of the repository and puts
/// them in the release "addons-v1", with a list (catalog.json) of each one's fingerprint. Only a file with that fingerprint is ever kept or started.
///   folder: <id>.zip, installed.json (fingerprints), catalog.json (the list as last seen), Web\<id>-<version> (its page), Data\<id> and Data\shared\<name> (what it keeps)
public sealed partial class AddOnStore(string folder, HttpClient http, string? local = null)
{
    /// Goes up when GrimPlugin.cs changes so that older add-ons don't work any more; the workflow has the same number.
    public const int Api = 1;
    private static readonly string From = $"https://github.com/alsh3la/GrimDrop/releases/download/addons-v{Api}/";
    private const long MaxSize = 30_000_000;
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly Dictionary<string, AddOnInfo> _infos = [];
    private Dictionary<string, string> _installed = Load<Dictionary<string, string>>(Path.Combine(folder, "installed.json")) ?? [];
    private List<AddOnInfo> _catalog = Known(Load<List<AddOnInfo>>(Path.Combine(folder, "catalog.json")));

    public string WebFolder { get; } = Path.Combine(folder, "Web");
    public IReadOnlyList<AddOnInfo> Catalog => _catalog;

    [GeneratedRegex(@"^[a-z][a-z0-9-]{1,39}\z")] public static partial Regex IdShape();
    [GeneratedRegex(@"^[a-z0-9.-]{1,80}\.zip\z")] private static partial Regex FileShape();
    [GeneratedRegex(@"^[0-9a-f]{64}\z")] private static partial Regex ShaShape();

    public static HttpClient Client()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Grim", "1"));
        c.DefaultRequestHeaders.CacheControl = new() { NoCache = true };
        return c;
    }

    private static T? Load<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null; }
        catch (Exception ex) { Log.Quiet(ex); return null; }
    }

    private static List<AddOnInfo> Known(List<AddOnInfo>? list) =>
        [.. (list ?? []).Where(a => IdShape().IsMatch(a.Id) && FileShape().IsMatch(a.File) && ShaShape().IsMatch(a.Sha256) && a.Size is > 0 and <= MaxSize).DistinctBy(a => a.Id)];

    /// Looks what is published. False when it couldn't be reached: the list stays as it was last time.
    public async Task<bool> LookAsync(CancellationToken ct = default)
    {
        string text;
        try
        {
            // The list is small: it's there in a moment or not at all. The client's own limit is for the add-ons.
            using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
            soon.CancelAfter(TimeSpan.FromSeconds(20));
            text = local is not null ? await File.ReadAllTextAsync(Path.Combine(local, "catalog.json"), soon.Token) : await http.GetStringAsync(From + "catalog.json", soon.Token);
            _catalog = Known(JsonSerializer.Deserialize<List<AddOnInfo>>(text, Json));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or JsonException)
        {
            if (!ct.IsCancellationRequested) Log.Warn("add-ons", $"The list couldn't be read: {ex.GetType().Name}");
            return false;
        }
        // Only for the next time without internet, so the list counts when it can't be kept too.
        try { Write(Path.Combine(folder, "catalog.json"), text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("add-ons", $"The list couldn't be kept: {ex.GetType().Name}"); }
        return true;
    }

    public AddOnInfo? Published(string id) => _catalog.FirstOrDefault(a => a.Id == id);
    public bool Here(string id) => _installed.ContainsKey(id) && File.Exists(Zip(id));
    public bool Newer(string id) => _installed.TryGetValue(id, out var sha) && Published(id) is { } p && p.Sha256 != sha;
    private string Zip(string id) => Path.Combine(folder, id + ".zip");
    public string DataFolder(string id) => Path.Combine(folder, "Data", id);
    public string SharedFolder(string name) => IdShape().IsMatch(name) ? Path.Combine(folder, "Data", "shared", name) : throw new ArgumentException("A shared folder's name has only small letters, numbers and -.");
    private string PageFolder(string id) => $"{id}-{_installed[id][..8]}";

    /// Gets the published one, checks it, and puts it in place of the one that was there.
    public async Task FetchAsync(string id, Action<double> progress, CancellationToken ct)
    {
        var info = Published(id) ?? throw new InvalidOperationException("This add-on isn't published.");
        byte[] data;
        if (local is not null) data = await File.ReadAllBytesAsync(Path.Combine(local, info.File), ct);
        else
        {
            using var response = await http.GetAsync(From + info.File, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var all = new MemoryStream();
            var part = new byte[81920];
            for (int n; (n = await stream.ReadAsync(part, ct)) > 0;)
            {
                all.Write(part, 0, n);
                if (all.Length > info.Size) break;
                progress((double)all.Length / info.Size);
            }
            data = all.ToArray();
        }
        if (data.Length != info.Size || Sha(data) != info.Sha256) throw new InvalidDataException("What came isn't the published file, so it was thrown away. Try again.");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Zip(id) + ".tmp", data, ct);
        File.Move(Zip(id) + ".tmp", Zip(id), overwrite: true);
        _installed[id] = info.Sha256;
        _infos.Remove(id);
        SaveInstalled();
    }

    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    private void SaveInstalled() => Write(Path.Combine(folder, "installed.json"), JsonSerializer.Serialize(_installed));
    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// What the one on this PC says about itself, also when it isn't published any more.
    public AddOnInfo? Info(string id)
    {
        if (_infos.TryGetValue(id, out var known)) return known;
        if (!Here(id)) return Published(id);
        try
        {
            using var zip = ZipFile.OpenRead(Zip(id));
            using var file = zip.GetEntry("plugin.json")!.Open();
            var info = JsonSerializer.Deserialize<AddOnInfo>(file, Json)!;
            (info.Id, info.Size) = (id, new FileInfo(Zip(id)).Length);
            return _infos[id] = info;
        }
        catch (Exception ex) { Log.Quiet(ex); return Published(id); }
    }

    /// Takes it out of its file: the page goes in a folder, the program only in the memory. Returns the add-on, what it lives in, and the name of the page's folder.
    public (GrimPlugin AddOn, AssemblyLoadContext Home, string Page) Open(string id)
    {
        var data = File.ReadAllBytes(Zip(id));
        if (Sha(data) != _installed[id]) throw new InvalidDataException("Its file was changed or is damaged. Remove it and add it again.");
        var page = PageFolder(id);
        var web = Path.GetFullPath(Path.Combine(WebFolder, page)) + Path.DirectorySeparatorChar;
        ClosePages(id, page);
        using var zip = new ZipArchive(new MemoryStream(data));
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("web/") && e.Name.Length > 0))
        {
            var to = Path.GetFullPath(Path.Combine(web, entry.FullName[4..]));
            if (!to.StartsWith(web, StringComparison.Ordinal)) throw new InvalidDataException("Its file is damaged.");
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            entry.ExtractToFile(to, overwrite: true);
        }
        using var dll = new MemoryStream();
        using (var file = zip.GetEntry("plugin.dll")!.Open()) file.CopyTo(dll);
        dll.Position = 0;
        var home = new Home(id);
        try
        {
            var type = home.LoadFromStream(dll).GetExportedTypes().First(t => t is { IsAbstract: false } && t.IsSubclassOf(typeof(GrimPlugin)));
            return ((GrimPlugin)Activator.CreateInstance(type)!, home, page);
        }
        catch { home.Unload(); throw; }
    }

    /// Everything of it goes, and what it shared with others when none of them is left.
    public void Remove(string id, IEnumerable<string> others)
    {
        var shares = Info(id)?.Shares ?? [];
        var kept = others.Where(o => o != id).SelectMany(o => Info(o)?.Shares ?? []).ToHashSet();
        ClosePages(id);
        Delete(DataFolder(id));
        foreach (var name in shares.Where(s => IdShape().IsMatch(s) && !kept.Contains(s))) Delete(SharedFolder(name));
        File.Delete(Zip(id));
        _installed.Remove(id);
        _infos.Remove(id);
        SaveInstalled();
    }

    /// The pages of other versions of it, or all.
    public void ClosePages(string id, string? but = null)
    {
        if (!Directory.Exists(WebFolder)) return;
        foreach (var old in Directory.EnumerateDirectories(WebFolder, id + "-????????"))
            if (Path.GetFileName(old) != but && Path.GetFileName(old).Length == id.Length + 9) Delete(old);
    }

    private static void Delete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Quiet(ex); }
    }

    /// Where an add-on's program lives while it's on. It uses Grim's own copy of GrimPlugin.dll, whatever version it was built with.
    private sealed class Home(string id) : AssemblyLoadContext("add-on " + id, isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name) => name.Name == typeof(GrimPlugin).Assembly.GetName().Name ? typeof(GrimPlugin).Assembly : null;
    }
}
