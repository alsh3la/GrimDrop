using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.UI.Dispatching;

namespace Drop;

/// Updates from GitHub Releases (alsh3la/GrimDrop). A release whose tag is newer than this build (v2.2.0 > 2.1.0)
/// and that carries a file named Grim.exe is offered; Update downloads it, checks it (size, SHA-256, a Windows program
/// with the release's version) and swaps it in place of the running Grim.exe, keeping the old one as Grim.old.exe.
/// Only the one-file Grim.exe updates itself; a folder build (zip, Debug) gets "Open download page" instead.
public sealed class Updater
{
    private const string Repo = "alsh3la/GrimDrop";
    private const string AssetName = "Grim.exe";
    private static readonly TimeSpan Every = TimeSpan.FromHours(6);

    private readonly DispatcherQueue _ui;
    private readonly Config _config;
    private readonly Timer _timer;
    private static readonly HttpClient Http = CreateClient();

    public Updater(DispatcherQueue ui)
    {
        _ui = ui;
        _config = Config.Load();
        CleanUpAfterUpdate();
        _timer = new Timer(_ => _ui.TryEnqueue(() => { if (_config.Auto) _ = CheckAsync(quiet: true); }),
            null, TimeSpan.FromSeconds(30), Every);
    }

    public event Action? Changed;
    public event Action<string, string>? Notice;

    public static string CurrentVersion => Log.Version;

    /// Running as the one-file Grim.exe (unpacked to %TEMP%\.net\Grim\…), so the exe can be swapped.
    public static bool CanSelfUpdate
    {
        get
        {
            var exeDir = Path.GetDirectoryName(Environment.ProcessPath)?.TrimEnd('\\');
            return !string.Equals(AppContext.BaseDirectory.TrimEnd('\\'), exeDir, StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool Auto
    {
        get => _config.Auto;
        set { _config.Auto = value; _config.Save(); Changed?.Invoke(); }
    }

    public string? Busy { get; private set; }
    public string? Status { get; private set; }
    public DateTime? CheckedAt { get; private set; }
    public Release? Available { get; private set; }
    public int Progress { get; private set; }               // 0–100 while downloading

    public sealed record Release(string Version, string Tag, string Title, string Notes, string Page,
                                 string? DownloadUrl, long Size, string? Sha256);

    // MARK: Check

    public async Task CheckAsync(bool quiet = false)
    {
        if (Busy is not null) return;
        Set(() => { Busy = "Checking for updates…"; Status = null; });
        try
        {
            var release = await LatestAsync();
            var newer = release is not null && IsNewer(release.Version, CurrentVersion);
            var skipped = newer && quiet && release!.Version == _config.Skipped;
            Set(() =>
            {
                CheckedAt = DateTime.Now;
                Available = newer ? release : null;
                Status = newer ? null : $"Grim {CurrentVersion} is up to date.";
            });
            if (newer && !skipped && (quiet ? _config.Notified != release!.Version : false))
            {
                _config.Notified = release!.Version;
                _config.Save();
                Notice?.Invoke($"Grim {release.Version} is available", "Open Grim to update.");
            }
            Log.Info("update", newer ? $"Found {release!.Tag}" : $"Up to date ({CurrentVersion})");
        }
        catch (Exception ex)
        {
            Log.Warn("update", $"Check failed: {ex.Message}");
            Set(() => Status = quiet ? null : $"Couldn't check for updates: {Friendly(ex)}");
        }
        finally { Set(() => Busy = null); }
    }

    public void Skip()
    {
        if (Available is null) return;
        _config.Skipped = Available.Version;
        _config.Save();
        Set(() => { Status = $"Skipped {Available.Version}. Check now to see it again."; Available = null; });
    }

    public void OpenPage() =>
        Process.Start(new ProcessStartInfo(Available?.Page ?? $"https://github.com/{Repo}/releases/latest") { UseShellExecute = true });

    private static async Task<Release?> LatestAsync()
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;          // no release yet
        response.EnsureSuccessStatusCode();
        var gh = await JsonSerializer.DeserializeAsync<GhRelease>(await response.Content.ReadAsStreamAsync());
        if (gh?.Tag is null || gh.Draft || gh.Prerelease) return null;
        var version = gh.Tag.TrimStart('v', 'V');
        if (!System.Version.TryParse(version, out _)) return null;
        var asset = gh.Assets?.FirstOrDefault(a => string.Equals(a.Name, AssetName, StringComparison.OrdinalIgnoreCase));
        var sha = asset?.Digest is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? d[7..]
            : Regex.Match(gh.Body ?? "", @"SHA-?256[^0-9a-fA-F]*([0-9a-fA-F]{64})") is { Success: true } m ? m.Groups[1].Value : null;
        return new Release(version, gh.Tag, gh.Name ?? $"Grim {version}", Trim(gh.Body), gh.Page ?? "",
                           asset?.Url, asset?.Size ?? 0, sha?.ToLowerInvariant());
    }

    private static bool IsNewer(string candidate, string current) =>
        System.Version.TryParse(candidate, out var a) && System.Version.TryParse(current.Split('-')[0], out var b) && a > b;

    // MARK: Update

    public async Task UpdateAsync(Action<string> restartInto)
    {
        var release = Available;
        if (release is null || Busy is not null) return;
        if (!CanSelfUpdate || release.DownloadUrl is null) { OpenPage(); return; }

        var exe = Environment.ProcessPath!;
        var folder = Path.Combine(AppPaths.Data, "update");
        var download = Path.Combine(folder, $"Grim-{release.Version}.exe");
        Set(() => { Busy = $"Downloading Grim {release.Version}…"; Progress = 0; Status = null; });
        try
        {
            Directory.CreateDirectory(folder);
            await DownloadAsync(release.DownloadUrl, download, release.Size);
            Verify(download, release);

            // A running exe can be renamed but not overwritten: move it aside, put the new one in its place.
            var old = Path.Combine(Path.GetDirectoryName(exe)!, "Grim.old.exe");
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            try { File.Move(download, exe); }
            catch { File.Move(old, exe); throw; }

            Log.Info("update", $"Updated to {release.Version}; restarting");
            Set(() => Busy = "Restarting…");
            restartInto(exe);
        }
        catch (UnauthorizedAccessException)
        {
            Fail($"Grim can't replace itself in {Path.GetDirectoryName(exe)}. Move Grim.exe to a folder you own (Desktop, Documents) or download it from the release page.");
        }
        catch (Exception ex) { Fail($"Update failed: {Friendly(ex)}"); }
        finally { try { if (File.Exists(download)) File.Delete(download); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); } }

        void Fail(string message)
        {
            Log.Warn("update", message);
            Set(() => { Busy = null; Status = message; });
        }
    }

    private async Task DownloadAsync(string url, string path, long expected)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? expected;
        await using var source = await response.Content.ReadAsStreamAsync();
        await using var target = File.Create(path);
        var buffer = new byte[1 << 16];
        long done = 0;
        int read, last = -1;
        while ((read = await source.ReadAsync(buffer)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read));
            done += read;
            var percent = total > 0 ? (int)(done * 100 / total) : 0;
            if (percent != last) { last = percent; Set(() => Progress = percent); }
        }
    }

    /// Same size, same SHA-256 as GitHub reports, a Windows x64 program, and its version is the release's.
    private static void Verify(string path, Release release)
    {
        var info = new FileInfo(path);
        if (release.Size > 0 && info.Length != release.Size) throw new InvalidDataException("the download is incomplete.");
        if (release.Sha256 is { } expected)
        {
            using var stream = File.OpenRead(path);
            var actual = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (actual != expected) throw new InvalidDataException("the download doesn't match the release (SHA-256).");
        }
        using (var stream = File.OpenRead(path))
        {
            var head = new byte[2];
            if (stream.Read(head) != 2 || head[0] != 'M' || head[1] != 'Z') throw new InvalidDataException("the download isn't a Windows program.");
        }
        var version = FileVersionInfo.GetVersionInfo(path);
        var product = (version.ProductVersion ?? "").Split('+')[0];
        if (!product.StartsWith(release.Version, StringComparison.Ordinal) && version.FileVersion?.StartsWith(release.Version) != true)
            throw new InvalidDataException($"the download is version {product}, not {release.Version}.");
    }

    /// After an update: the old exe and old one-file unpack folders are no longer needed.
    private static void CleanUpAfterUpdate()
    {
        try
        {
            if (Path.GetDirectoryName(Environment.ProcessPath) is { } dir)
            {
                var old = Path.Combine(dir, "Grim.old.exe");
                if (File.Exists(old)) File.Delete(old);
            }
            if (CanSelfUpdate && Directory.GetParent(AppContext.BaseDirectory.TrimEnd('\\')) is { Name: "Grim" } unpack)
                foreach (var other in unpack.EnumerateDirectories())
                    if (!string.Equals(other.FullName.TrimEnd('\\'), AppContext.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                        try { other.Delete(recursive: true); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }   // still in use by a running copy
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    // MARK: Helpers

    private void Set(Action change)
    {
        void Apply() { change(); Changed?.Invoke(); }
        if (_ui.HasThreadAccess) Apply();
        else _ui.TryEnqueue(Apply);
    }

    private static string Trim(string? notes)
    {
        var text = (notes ?? "").Trim();
        return text.Length > 1200 ? text[..1200] + "…" : text;
    }

    private static string Friendly(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden } => "GitHub is limiting requests; try again later.",
        HttpRequestException => "no connection to GitHub.",
        TaskCanceledException => "GitHub didn't answer in time.",
        _ => ex.Message,
    };

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Grim", CurrentVersion.Split('+')[0]));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    private sealed class GhRelease
    {
        [JsonPropertyName("tag_name")] public string? Tag { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("body")] public string? Body { get; set; }
        [JsonPropertyName("html_url")] public string? Page { get; set; }
        [JsonPropertyName("draft")] public bool Draft { get; set; }
        [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
        [JsonPropertyName("assets")] public List<GhAsset>? Assets { get; set; }
    }

    private sealed class GhAsset
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("digest")] public string? Digest { get; set; }
        [JsonPropertyName("browser_download_url")] public string? Url { get; set; }
    }

    private sealed class Config
    {
        public bool Auto { get; set; } = true;
        public string? Skipped { get; set; }
        public string? Notified { get; set; }

        private static string FilePath => AppPaths.File("update.json");

        public static Config Load()
        {
            try { return JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new(); }
            catch { return new(); }
        }

        public void Save()
        {
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        }
    }
}
