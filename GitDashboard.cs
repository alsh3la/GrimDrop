using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Dispatching;

namespace Drop;

/// One Git repository on this PC, with what the last status check found.
public sealed class GitRepo
{
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path));
    public string? Branch { get; set; }
    public string? Upstream { get; set; }
    public int Ahead { get; set; }
    public int Behind { get; set; }
    public int Changed { get; set; }
    public int Untracked { get; set; }
    public int Conflicts { get; set; }
    public string? LastCommit { get; set; }
    public string? LastWhen { get; set; }
    public string? WebUrl { get; set; }
    public string? Solution { get; set; }
    public string? Error { get; set; }
    public string? Busy { get; set; }
    public string? Note { get; set; }
    public DateTime? FetchedAt { get; set; }
    public bool IsDirty => Changed + Untracked + Conflicts > 0;
}

/// The Git page: finds repositories under chosen folders, shows branch / ahead / behind / local changes,
/// and fetches or pulls them all. Pull is always fast-forward only, so it never makes merge commits or
/// touches your local changes; anything that would need a merge is reported instead.
public sealed class GitDashboard
{
    private readonly DispatcherQueue _ui;
    private readonly string _file;
    private readonly Timer _timer;
    private Config _config;
    private string? _git;

    private sealed class Config
    {
        public List<string> Roots { get; set; } = [];
        public List<string> Extra { get; set; } = [];
        public List<string> Hidden { get; set; } = [];
        public bool AutoFetch { get; set; }
    }

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "Pods", "build", "dist", "DerivedData", ".venv", "venv", "__pycache__",
        ".vs", ".idea", "packages", "target", "vendor", ".gradle", "Library", "$RECYCLE.BIN", "System Volume Information",
    };

    public GitDashboard(DispatcherQueue ui)
    {
        _ui = ui;
        _file = AppPaths.File("git.json");
        try { _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(_file)) ?? new(); }
        catch { _config = new(); }
        // Auto fetch: every 30 minutes while Grim runs (first one 2 minutes after start).
        _timer = new Timer(_ => _ui.TryEnqueue(() => { if (_config.AutoFetch && Busy is null) _ = RefreshAsync(fetch: true, quiet: true); }),
                           null, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(30));
    }

    public event Action? Changed;
    public event Action<string, string>? Notice;

    public IReadOnlyList<GitRepo> Repos { get; private set; } = [];
    public IReadOnlyList<string> Roots => _config.Roots;
    public int HiddenCount => _config.Hidden.Count;
    public bool AutoFetch => _config.AutoFetch;
    public string? Busy { get; private set; }
    public string? Result { get; private set; }
    public string? GitVersion { get; private set; }
    public bool GitMissing { get; private set; }
    public DateTime? CheckedAt { get; private set; }

    // MARK: Settings

    public async Task AddRootAsync(string folder)
    {
        if (!_config.Roots.Contains(folder, StringComparer.OrdinalIgnoreCase)) _config.Roots.Add(folder);
        Save();
        await RefreshAsync();
    }

    public async Task RemoveRootAsync(string folder)
    {
        _config.Roots.RemoveAll(r => string.Equals(r, folder, StringComparison.OrdinalIgnoreCase));
        Save();
        await RefreshAsync();
    }

    public void Hide(string path)
    {
        if (!_config.Hidden.Contains(path, StringComparer.OrdinalIgnoreCase)) _config.Hidden.Add(path);
        Save();
        Set(() => Repos = Repos.Where(r => !string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    public async Task UnhideAllAsync()
    {
        _config.Hidden.Clear();
        Save();
        await RefreshAsync();
    }

    public void SetAutoFetch(bool on)
    {
        _config.AutoFetch = on;
        Save();
        Set(() => { });
    }

    // MARK: Status

    /// Finds the repositories and reads their status; with `fetch`, asks every remote for news first.
    public async Task RefreshAsync(bool fetch = false, bool quiet = false)
    {
        if (Busy is not null) return;
        Set(() => { Busy = fetch ? "Fetching all repositories…" : "Checking repositories…"; Result = null; });
        try
        {
            if (!await EnsureGitAsync())
            {
                Set(() => { Repos = []; Result = "Git isn't installed. Install Git for Windows (git-scm.com), then check again."; });
                return;
            }

            var paths = await Task.Run(Discover);
            var old = Repos.ToDictionary(r => r.Path, StringComparer.OrdinalIgnoreCase);
            var repos = paths.Select(p => old.GetValueOrDefault(p) ?? new GitRepo { Path = p }).ToList();
            Set(() => Repos = repos);

            var behindBefore = repos.Sum(r => r.Behind);
            await ForEachAsync(repos, async repo =>
            {
                if (fetch)
                {
                    Set(() => repo.Busy = "Fetching…");
                    var f = await GitAsync(repo.Path, TimeSpan.FromSeconds(90), "fetch", "--all", "--prune", "--quiet");
                    repo.Note = f.Ok ? null : Short(f.Error, "Fetch failed.");
                    if (f.Ok) repo.FetchedAt = DateTime.Now;
                }
                await StatusAsync(repo);
                Set(() => repo.Busy = null);
            });

            var behind = repos.Count(r => r.Behind > 0);
            var dirty = repos.Count(r => r.IsDirty);
            Set(() =>
            {
                CheckedAt = DateTime.Now;
                Result = repos.Count == 0
                    ? (_config.Roots.Count == 0 ? null : "No repositories found in these folders.")
                    : fetch ? $"Fetched {repos.Count} repositories · {behind} can be pulled · {dirty} with local changes."
                    : null;
            });
            if (quiet && fetch && repos.Sum(r => r.Behind) > behindBefore && behind > 0)
                Notice?.Invoke("Git", $"{behind} repositor{(behind == 1 ? "y has" : "ies have")} new commits to pull.");
        }
        catch (Exception ex) { Set(() => Result = ex.Message); }
        finally { Set(() => Busy = null); }
    }

    private async Task StatusAsync(GitRepo repo)
    {
        var status = await GitAsync(repo.Path, TimeSpan.FromSeconds(20), "status", "--porcelain=v2", "--branch");
        if (!status.Ok)
        {
            repo.Error = Short(status.Error, "Couldn't read this repository.");
            Log.Warn("git", $"{repo.Name}: {repo.Error}");
            return;
        }
        repo.Error = null;
        int changed = 0, untracked = 0, conflicts = 0, ahead = 0, behind = 0;
        string? branch = null, upstream = null;
        foreach (var line in status.Output.Split('\n'))
        {
            if (line.StartsWith("# branch.head ")) branch = line[14..].Trim();
            else if (line.StartsWith("# branch.upstream ")) upstream = line[18..].Trim();
            else if (line.StartsWith("# branch.ab "))
            {
                var m = Regex.Match(line, @"\+(\d+) -(\d+)");
                if (m.Success) { ahead = int.Parse(m.Groups[1].Value); behind = int.Parse(m.Groups[2].Value); }
            }
            else if (line.StartsWith("1 ") || line.StartsWith("2 ")) changed++;
            else if (line.StartsWith("u ")) conflicts++;
            else if (line.StartsWith("? ")) untracked++;
        }
        repo.Branch = branch == "(detached)" ? "detached HEAD" : branch;
        repo.Upstream = upstream;
        repo.Ahead = ahead;
        repo.Behind = behind;
        repo.Changed = changed;
        repo.Untracked = untracked;
        repo.Conflicts = conflicts;

        var log = await GitAsync(repo.Path, TimeSpan.FromSeconds(10), "log", "-1", "--format=%s%x1f%cr");
        if (log.Ok && log.Output.Split('\u001f') is [var subject, var when, ..])
        {
            repo.LastCommit = subject.Trim();
            repo.LastWhen = when.Trim();
        }
        else { repo.LastCommit = null; repo.LastWhen = null; }

        if (repo.WebUrl is null)
        {
            var remote = await GitAsync(repo.Path, TimeSpan.FromSeconds(5), "remote", "get-url", "origin");
            repo.WebUrl = remote.Ok ? WebUrl(remote.Output.Trim()) : null;
        }
        repo.Solution ??= FindSolution(repo.Path);
    }

    // MARK: Fetch / pull

    public async Task FetchAsync(string path)
    {
        if (Find(path) is not { } repo || repo.Busy is not null) return;
        Set(() => repo.Busy = "Fetching…");
        var f = await GitAsync(repo.Path, TimeSpan.FromSeconds(90), "fetch", "--all", "--prune", "--quiet");
        repo.Note = f.Ok ? null : Short(f.Error, "Fetch failed.");
        if (f.Ok) repo.FetchedAt = DateTime.Now;
        await StatusAsync(repo);
        Set(() => repo.Busy = null);
    }

    public async Task PullAsync(string path)
    {
        if (Find(path) is not { } repo || repo.Busy is not null) return;
        Set(() => repo.Busy = "Pulling…");
        repo.Note = await PullOneAsync(repo);
        await StatusAsync(repo);
        Set(() => repo.Busy = null);
    }

    /// Pulls one folder's repository for another page (Music › Fetch files), only when it's on that branch. null when it worked.
    public async Task<string?> PullFolderAsync(string path, string branch)
    {
        if (!await EnsureGitAsync()) return "Git isn't installed. Install Git for Windows (git-scm.com), then try again.";
        var repo = Find(path) ?? new GitRepo { Path = path };
        if (repo.Busy is not null) return "Grim is already working on that repository.";
        Set(() => repo.Busy = "Pulling…");
        try
        {
            await StatusAsync(repo);
            if (repo.Error is { } error) return error;
            if (repo.Branch != branch) return $"{repo.Name} is on {repo.Branch}. Switch it to {branch} first.";
            var problem = await PullOneAsync(repo);
            await StatusAsync(repo);
            return problem;
        }
        finally { Set(() => repo.Busy = null); }
    }

    /// Pushes the current branch to its upstream. Never forces: if the remote moved on, it says to pull first.
    public async Task PushAsync(string path)
    {
        if (Find(path) is not { } repo || repo.Busy is not null) return;
        Set(() => repo.Busy = "Pushing…");
        if (repo.Upstream is null)
            repo.Note = "No upstream branch. Push it once from a terminal (git push -u origin <branch>).";
        else
        {
            var p = await GitAsync(repo.Path, TimeSpan.FromSeconds(120), "push", "--quiet");
            repo.Note = p.Ok ? null
                : p.Error.Contains("rejected", StringComparison.OrdinalIgnoreCase) || p.Error.Contains("fetch first", StringComparison.OrdinalIgnoreCase)
                    ? "The remote has new commits. Pull first, then push."
                : p.Error.Contains("Authentication", StringComparison.OrdinalIgnoreCase) || p.Error.Contains("could not read Username", StringComparison.OrdinalIgnoreCase)
                    ? "Sign-in needed. Run git push once in a terminal to sign in."
                : Short(p.Error, "Push failed.");
            Log.Info("git", $"{repo.Name}: push {(p.Ok ? "done" : "failed: " + repo.Note)}");
        }
        await StatusAsync(repo);
        Set(() => repo.Busy = null);
    }

    /// Puts local changes aside (git stash, new files included), pulls, then puts them back.
    /// If they don't go back cleanly, they stay safe in the stash and Git marks the conflicts.
    public async Task StashPullAsync(string path)
    {
        if (Find(path) is not { } repo || repo.Busy is not null) return;
        Set(() => repo.Busy = "Stashing and pulling…");
        var stash = await GitAsync(repo.Path, TimeSpan.FromSeconds(30), "stash", "push", "--include-untracked", "-m", "Grim: before pull");
        if (!stash.Ok)
            repo.Note = Short(stash.Error, "Couldn't stash the local changes.");
        else
        {
            var pull = await PullOneAsync(repo);
            var pop = await GitAsync(repo.Path, TimeSpan.FromSeconds(30), "stash", "pop");
            repo.Note = pull is not null ? $"{pull} Your changes were put back."
                : pop.Ok ? null
                : "Pulled, but your changes conflict with the new commits. They're marked in the files, and a copy stays in git stash.";
            Log.Info("git", $"{repo.Name}: stash + pull: {repo.Note ?? "done"}");
        }
        await StatusAsync(repo);
        Set(() => repo.Busy = null);
    }

    /// Changed, new and conflicted files (up to 300): (two-letter status, path).
    public async Task<List<(string Code, string Path)>> FilesAsync(string path)
    {
        var files = new List<(string, string)>();
        if (Find(path) is not { } repo) return files;
        var r = await GitAsync(repo.Path, TimeSpan.FromSeconds(20), "status", "--porcelain=v1", "-z", "--untracked-files=all");
        if (!r.Ok) return files;
        var entries = r.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < entries.Length && files.Count < 300; i++)
        {
            var e = entries[i];
            if (e.Length < 4) continue;
            var code = e[..2];
            files.Add((code, e[3..]));
            if (code[0] is 'R' or 'C') i++;            // the next entry is the old name
        }
        return files;
    }

    /// Fetches everything, then pulls (fast-forward only) every repository that is behind and has no local changes.
    public async Task PullAllAsync()
    {
        if (Busy is not null) return;
        await RefreshAsync(fetch: true);
        var targets = Repos.Where(r => r.Behind > 0 && r.Upstream is not null && r.Error is null).ToList();
        if (targets.Count == 0)
        {
            Set(() => Result = "Everything is up to date.");
            return;
        }
        Set(() => Busy = $"Pulling {targets.Count} repositor{(targets.Count == 1 ? "y" : "ies")}…");
        int pulled = 0, skipped = 0, failed = 0;
        try
        {
            await ForEachAsync(targets, async repo =>
            {
                if (repo.IsDirty)
                {
                    repo.Note = "Skipped: has local changes. Commit or stash them, then pull this one.";
                    Interlocked.Increment(ref skipped);
                    Set(() => { });
                    return;
                }
                Set(() => repo.Busy = "Pulling…");
                repo.Note = await PullOneAsync(repo);
                if (repo.Note is null) Interlocked.Increment(ref pulled); else Interlocked.Increment(ref failed);
                await StatusAsync(repo);
                Set(() => repo.Busy = null);
            });
        }
        finally
        {
            var parts = new List<string> { $"Pulled {pulled}." };
            if (skipped > 0) parts.Add($"{skipped} skipped (local changes).");
            if (failed > 0) parts.Add($"{failed} need attention.");
            Log.Info("git", $"Pull all: {string.Join(" ", parts)}");
            Set(() => { Result = string.Join(" ", parts); Busy = null; });
        }
    }

    /// null when it worked, otherwise what went wrong in plain words.
    private async Task<string?> PullOneAsync(GitRepo repo)
    {
        if (repo.Upstream is null) return "No upstream branch to pull from.";
        var p = await GitAsync(repo.Path, TimeSpan.FromSeconds(120), "pull", "--ff-only", "--quiet");
        if (p.Ok) return null;
        var e = p.Error;
        if (e.Contains("Not possible to fast-forward", StringComparison.OrdinalIgnoreCase) || e.Contains("diverg", StringComparison.OrdinalIgnoreCase))
            return "Your branch and the remote both have new commits. Merge or rebase it yourself.";
        if (e.Contains("would be overwritten", StringComparison.OrdinalIgnoreCase))
            return "Local changes would be overwritten. Commit or stash them first.";
        if (e.Contains("Authentication", StringComparison.OrdinalIgnoreCase) || e.Contains("could not read Username", StringComparison.OrdinalIgnoreCase))
            return "Sign-in needed. Run git pull once in a terminal to sign in.";
        return Short(e, "Pull failed.");
    }

    // MARK: Open

    public void Open(string path, string how)
    {
        if (Find(path) is not { } repo) return;
        try
        {
            switch (how)
            {
                case "folder":
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{repo.Path}\"") { UseShellExecute = true });
                    break;
                case "code":
                    Process.Start(new ProcessStartInfo("cmd.exe", $"/c code \"{repo.Path}\"")
                        { CreateNoWindow = true, UseShellExecute = false });
                    break;
                case "vs":
                    if (repo.Solution is { } sln) Process.Start(new ProcessStartInfo(sln) { UseShellExecute = true });
                    break;
                case "terminal":
                    try { Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{repo.Path}\"") { UseShellExecute = true }); }
                    catch { Process.Start(new ProcessStartInfo("powershell.exe") { WorkingDirectory = repo.Path, UseShellExecute = true }); }
                    break;
                case "web":
                    if (repo.WebUrl is { } url) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                    break;
            }
        }
        catch (Exception ex) { Set(() => Result = ex.Message); }
    }

    // MARK: Helpers

    private GitRepo? Find(string path) =>
        Repos.FirstOrDefault(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));

    /// Repositories under the chosen folders (up to 4 levels deep), plus ones added by hand, minus hidden ones.
    private List<string> Discover()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in _config.Roots.Where(Directory.Exists)) Walk(root, 0);
        foreach (var extra in _config.Extra.Where(IsRepo)) found.Add(extra);
        return found
            .Where(p => !_config.Hidden.Contains(p, StringComparer.OrdinalIgnoreCase))
            .OrderBy(p => System.IO.Path.GetFileName(p), StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        void Walk(string dir, int depth)
        {
            if (IsRepo(dir)) { found.Add(dir); return; }       // don't look inside a repository
            if (depth >= 4) return;
            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(dir, "*", new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
                }).ToList();
            }
            catch { return; }
            foreach (var child in children)
                if (!SkipDirs.Contains(System.IO.Path.GetFileName(child))) Walk(child, depth + 1);
        }
    }

    private static bool IsRepo(string dir) =>
        Directory.Exists(System.IO.Path.Combine(dir, ".git")) || File.Exists(System.IO.Path.Combine(dir, ".git"));

    private static string? FindSolution(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*.sln").Concat(Directory.EnumerateFiles(dir, "*.slnx")).FirstOrDefault()
                ?? Directory.EnumerateDirectories(dir).Take(20)
                    .SelectMany(d => { try { return Directory.EnumerateFiles(d, "*.sln*"); } catch { return Enumerable.Empty<string>(); } })
                    .FirstOrDefault(f => f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase));
        }
        catch { return null; }
    }

    /// git@github.com:user/repo.git or https://…/repo.git → https://github.com/user/repo
    private static string? WebUrl(string remote)
    {
        var m = Regex.Match(remote, @"^git@([^:]+):(.+?)(\.git)?$");
        if (m.Success) return $"https://{m.Groups[1].Value}/{m.Groups[2].Value}";
        m = Regex.Match(remote, @"^https?://(?:[^@/]+@)?(.+?)(\.git)?/?$");
        return m.Success ? $"https://{m.Groups[1].Value}" : null;
    }

    private async Task<bool> EnsureGitAsync()
    {
        if (_git is not null) return true;
        foreach (var candidate in new[] { "git",
                     @"C:\Program Files\Git\cmd\git.exe",
                     System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Git\cmd\git.exe") })
        {
            var r = await RunAsync(candidate, null, TimeSpan.FromSeconds(10), "--version");
            if (r.Ok)
            {
                _git = candidate;
                var version = r.Output.Trim().Replace("git version ", "");
                Set(() => { GitVersion = version; GitMissing = false; });
                return true;
            }
        }
        Set(() => GitMissing = true);
        return false;
    }

    private readonly record struct GitResult(bool Ok, string Output, string Error);

    private Task<GitResult> GitAsync(string repo, TimeSpan timeout, params string[] args) =>
        RunAsync(_git ?? "git", repo, timeout, args);

    private static async Task<GitResult> RunAsync(string exe, string? repo, TimeSpan timeout, params string[] args)
    {
        try
        {
            var info = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            if (repo is not null) { info.ArgumentList.Add("-C"); info.ArgumentList.Add(repo); }
            foreach (var a in args) info.ArgumentList.Add(a);
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";        // never wait for a password prompt
            info.Environment["GIT_OPTIONAL_LOCKS"] = "0";         // status doesn't lock the index (editors stay happy)

            using var p = Process.Start(info);
            if (p is null) return new(false, "", "Couldn't start git.");
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeout);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
                return new(false, "", "Timed out.");
            }
            return new(p.ExitCode == 0, await output, await error);
        }
        catch (Exception ex) { return new(false, "", ex.Message); }
    }

    private static async Task ForEachAsync(IEnumerable<GitRepo> repos, Func<GitRepo, Task> work)
    {
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(repos.Select(async r =>
        {
            await gate.WaitAsync();
            try { await work(r); }
            catch (Exception ex) { r.Error = ex.Message; }
            finally { gate.Release(); }
        }));
    }

    private static string Short(string text, string fallback)
    {
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("hint:"));
        if (line is null) return fallback;
        line = Regex.Replace(line, "^(fatal|error): ", "");
        return line.Length > 160 ? line[..160] + "…" : line;
    }

    private void Set(Action change)
    {
        void Apply() { change(); Changed?.Invoke(); }
        if (_ui.HasThreadAccess) Apply();
        else _ui.TryEnqueue(Apply);
    }

    private void Save()
    {
        try { File.WriteAllText(_file, JsonSerializer.Serialize(_config)); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }
}
