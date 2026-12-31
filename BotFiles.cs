using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Drop;

/// Music › PlayStation party › Fetch files: the MusicBot folder of alsh3la/GrimDrop's main branch, straight from GitHub.
/// Only files that differ are downloaded. All of them come from one commit and are checked against Git's own hash
/// before the first one is put in place, so a lost connection leaves the folder as it was. Replaced files are kept in
/// "previous". What isn't in the repository (config.json, python_path.txt, tools, node_modules) is never touched.
public static class BotFiles
{
    private const string Repo = "alsh3la/GrimDrop";
    private const string Branch = "main";
    private const string RepoFolder = "MusicBot";
    private const long MaxFile = 20 << 20;

    /// Where the files go on a PC that doesn't have the bot yet.
    public static string DefaultFolder => AppPaths.File("MusicBot");
    public static bool Has(string folder) => File.Exists(Path.Combine(folder, "launcher.py")) && File.Exists(Path.Combine(folder, "setup.bat"));

    public sealed record Result(int Added, int Replaced);
    private sealed record RepoFile(string Path, string Sha, long Size);

    /// The GrimDrop clone this MusicBot folder belongs to: Git updates that one, or it would show every file as changed.
    public static string? CloneRoot(string folder)
    {
        var root = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
        if (root is null || !File.Exists(Path.Combine(root, "Drop.csproj"))) return null;
        var git = Path.Combine(root, ".git");
        return Directory.Exists(git) || File.Exists(git) ? root : null;
    }

    public static async Task<Result> FetchAsync(HttpClient http, string folder, CancellationToken stop = default)
    {
        var commit = JsonNode.Parse(await TextAsync(http, $"https://api.github.com/repos/{Repo}/commits/{Branch}", stop))?["sha"]?.GetValue<string>()
                     ?? throw new InvalidDataException("GitHub's answer wasn't understood.");
        var tree = JsonNode.Parse(await TextAsync(http, $"https://api.github.com/repos/{Repo}/git/trees/{commit}:{RepoFolder}?recursive=1", stop));
        if (tree?["truncated"]?.GetValue<bool>() == true) throw new InvalidDataException("GitHub sent only part of the file list.");
        var files = (tree?["tree"]?.AsArray() ?? [])
            .Where(f => f?["type"]?.GetValue<string>() == "blob")
            .Select(f => new RepoFile(f!["path"]!.GetValue<string>(), f["sha"]!.GetValue<string>(), f["size"]?.GetValue<long>() ?? 0))
            .ToList();
        if (!files.Any(f => f.Path == "launcher.py")) throw new InvalidDataException("the bot's files aren't in the repository.");

        folder = Path.GetFullPath(folder);
        var changed = files.Where(f => !Same(Inside(folder, f.Path), f.Sha)).ToList();
        if (changed.Count == 0) return new(0, 0);

        Directory.CreateDirectory(folder);
        var staging = Path.Combine(folder, ".fetch");
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            foreach (var f in changed)
            {
                if (f.Size > MaxFile) throw new InvalidDataException($"{f.Path} is too large.");
                var url = $"https://raw.githubusercontent.com/{Repo}/{commit}/{RepoFolder}/{string.Join('/', f.Path.Split('/').Select(Uri.EscapeDataString))}";
                using var response = await http.GetAsync(url, stop);
                response.EnsureSuccessStatusCode();
                var data = await response.Content.ReadAsByteArrayAsync(stop);
                if (BlobSha(data) != f.Sha) throw new InvalidDataException($"{f.Path} didn't arrive whole.");
                var path = Inside(staging, f.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, data, stop);
            }

            int added = 0, replaced = 0;
            foreach (var f in changed)
            {
                var target = Inside(folder, f.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                {
                    var kept = Inside(Path.Combine(folder, "previous"), f.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
                    File.Copy(target, kept, overwrite: true);
                    replaced++;
                }
                else added++;
                File.Move(Inside(staging, f.Path), target, overwrite: true);
            }
            return new(added, replaced);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch (Exception ex) { Log.Quiet(ex); }
        }
    }

    /// In plain words, for the page.
    public static string Friendly(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests } => "GitHub is limiting requests; try again later.",
        HttpRequestException { StatusCode: { } code } => $"GitHub answered {(int)code}.",
        HttpRequestException => "no connection to GitHub.",
        TaskCanceledException => "GitHub didn't answer in time.",
        _ => ex.Message,
    };

    private static async Task<string> TextAsync(HttpClient http, string url, CancellationToken stop)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Grim", null));      // GitHub refuses requests without one
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await http.SendAsync(request, stop);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(stop);
    }

    /// A path from the list, which must stay inside the folder.
    private static string Inside(string root, string path)
    {
        var full = Path.GetFullPath(Path.Combine(root, path));
        if (!full.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{path} is outside the bot's folder.");
        return full;
    }

    /// The file on the PC is the repository's one. Git on Windows may have written it with CRLF line ends.
    private static bool Same(string path, string sha)
    {
        if (!File.Exists(path)) return false;
        var data = File.ReadAllBytes(path);
        if (BlobSha(data) == sha) return true;
        var lf = new List<byte>(data.Length);
        for (var i = 0; i < data.Length; i++)
            if (data[i] != '\r' || i + 1 >= data.Length || data[i + 1] != '\n') lf.Add(data[i]);
        return lf.Count != data.Length && BlobSha([.. lf]) == sha;
    }

    /// The name Git gives a file's contents.
    public static string BlobSha(byte[] data) =>
        Convert.ToHexStringLower(SHA1.HashData([.. Encoding.ASCII.GetBytes($"blob {data.Length}\0"), .. data]));
}
