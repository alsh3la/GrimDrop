using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Drop;

/// The person's own tasks, such as /qrmzi: Grim opens a page, compares its links with the last time, and reports what is new.
/// No AI is needed, so nothing is made up. The list goes along in backups (keep/tasks.json); what was seen stays on this PC.
public sealed partial class AskTasks
{
    public sealed class Job
    {
        public string Name { get; set; } = "";
        public string Url { get; set; } = "";
        /// Only links with one of these words, parted by commas. Empty: all.
        public string Words { get; set; } = "";
        /// Hours between the checks that Grim does by itself. 0: only when asked.
        public int Every { get; set; }
    }
    public sealed class Past
    {
        public string Url { get; set; } = "";
        public DateTime At { get; set; }
        public List<string> Seen { get; set; } = [];
        public string? Problem { get; set; }
        public DateTime Tried { get; set; }
    }
    public sealed record Report(string Text, int New);

    public const int MostJobs = 30;
    private const int MostSeen = 4_000, MostShown = 400;
    private readonly string _file, _pastFile;
    private readonly Internet _web;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Lock _lock = new();
    private readonly List<Job> _jobs;
    private readonly Dictionary<string, Past> _past;

    public AskTasks(string keep, string here, Internet web)
    {
        (_file, _pastFile, _web) = (Path.Combine(keep, "tasks.json"), Path.Combine(here, "tasks-seen.json"), web);
        _jobs = Read<List<Job>>(_file) ?? [];
        _past = Read<Dictionary<string, Past>>(_pastFile) ?? [];
    }

    private static T? Read<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file)) : null; } catch (Exception ex) { Log.Quiet(ex); return null; }
    }
    private static void Write(string file, object what)
    {
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(what));
        File.Move(file + ".new", file, overwrite: true);
    }

    public List<(Job Job, DateTime? At, string? Problem)> All()
    {
        lock (_lock) return [.. _jobs.Select(j => (j, _past.GetValueOrDefault(j.Name) is { } p && p.Url == j.Url && p.At != default ? p.At : (DateTime?)null, _past.GetValueOrDefault(j.Name)?.Problem))];
    }

    /// Null when it's saved, or what is wrong. `was`: the name it had.
    public string? Save(string was, string name, string url, string words, int every)
    {
        name = name.Trim().TrimStart('/').ToLowerInvariant();
        if (!Name().IsMatch(name)) return "The name is one word of up to 30 letters and digits, such as qrmzi.";
        if (Site(url) is not { } site) return "Write the address of a website, such as qrmzi.tv.";
        if (Reserved.Contains(name)) return $"/{name} is one of Grim's own commands. Choose another name.";
        lock (_lock)
        {
            if (was != name && _jobs.Any(j => j.Name == name)) return $"There is a task called /{name} already.";
            var at = _jobs.FindIndex(j => j.Name == was);
            if (at < 0 && _jobs.Count >= MostJobs) return $"{MostJobs} tasks is the most.";
            var job = new Job { Name = name, Url = site, Words = words.Trim(), Every = Math.Clamp(every, 0, 168) };
            if (at < 0) _jobs.Add(job); else _jobs[at] = job;
            if (was != name && _past.Remove(was, out var past)) _past[name] = past;
            try { Write(_file, _jobs); Write(_pastFile, _past); } catch (Exception ex) { Log.Quiet(ex); return "It couldn't be saved on this PC."; }
        }
        return null;
    }

    // MARK: What can be written after a /

    /// more: what still has to be written after the name.
    public sealed record Slash(string Name, string About, string? More = null);
    private static readonly Slash[] Own =
    [
        new("add", "Add a website to check", "Write its address, such as /add example.com. For a name of your own: /add name example.com"),
        new("search", "Search inside a website and sum up the article", "Write the website and what to look for, such as /search example.com batteries. Without a website it searches the internet"),
        new("watch", "Find a show on your trusted websites, then everywhere", "Write its name and the episode, such as /watch name 48. You choose what is opened"),
        new("file", "Sum up a document on this PC"),
        new("slow", "Why the PC is slow, and what to close"),
        new("fix", "Correct the text you copied"),
        new("translate", "Translate the text you copied, Arabic and English"),
        new("short", "Make the text you copied shorter"),
        new("all", "Check all your websites now"),
        new("remove", "Take a website off the list", "Write its name, such as /remove example"),
        new("remember", "Keep something in mind for later", "Write what to remember, such as /remember I play on PS5"),
        new("memory", "What Ask Grim remembers about you"),
        new("new", "Start a new talk"),
        new("help", "Everything that starts with /"),
    ];
    private static readonly HashSet<string> Reserved = [.. Own.Select(c => c.Name), "grim"];

    /// The person's websites first, then Grim's own commands.
    public List<Slash> Commands()
    {
        lock (_lock) return [.. _jobs.Select(j => new Slash(j.Name, $"What is new on {new Uri(j.Url).Host}")), .. Own];
    }

    /// "/file insurance" and "/slow" as a question, in which Grim does its part by itself.
    public static string? Ask(string question)
    {
        var parts = question.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? null : parts[0].ToLowerInvariant() switch
        {
            "/slow" => "Why is my PC slow now, and what should I close?",
            "/file" => parts.Length > 1 ? $"Summarize the file {parts[1]}" : "Summarize a file that I choose",
            _ => null,
        };
    }

    /// "/fix", "/translate" and "/short": the command, what was written after it, and what the AI is asked for.
    public static (string Name, string Text)? Work(string question) =>
        Works().Match(question.Trim()) is { Success: true } m ? (m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value.Trim()) : null;
    public static string Do(string name, string text)
    {
        var arabic = text.Count(c => c is >= '\u0600' and <= '\u06ff') * 2 > text.Count(char.IsLetter);
        return (name switch
        {
            "fix" => "Correct the spelling, grammar and punctuation of this text. Keep its language, its meaning, its tone and its lines. Change nothing that is right.",
            "translate" => $"Translate this text into natural {(arabic ? "English" : "Arabic")}. Keep names, numbers and lines as they are.",
            _ => "Make this text about half as long, in its own language. Keep what matters and its tone.",
        }) + $"\n\n<text>\n{text}\n</text>";
    }
    [GeneratedRegex(@"^/(fix|translate|short)(?:\s+(.+))?$", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex Works();

    /// "/search example.com batteries" as a question for the AI. One of the person's websites can be written by its name.
    public string? Search(string question)
    {
        var parts = question.Trim().Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !parts[0].Equals("/search", StringComparison.OrdinalIgnoreCase)) return null;
        var all = string.Join(' ', parts[1..]);
        string? site;
        lock (_lock) site = _jobs.FirstOrDefault(j => j.Name.Equals(parts[1].TrimStart('/'), StringComparison.OrdinalIgnoreCase))?.Url;
        site ??= AskChat.Addresses(parts[1]).FirstOrDefault();
        var arabic = all.Any(c => c is >= '\u0600' and <= '\u06ff');
        if (site is null) return arabic ? $"ابحث في الإنترنت عن {all} ولخصه" : $"Search the internet for {all} and summarize it";
        var host = new Uri(site).Host;
        if (parts.Length < 3) return $"Summarize the newest article on {host}";
        return arabic ? $"ابحث في {host} عن مقال {parts[2]} ولخصه" : $"Find an article about {parts[2]} on {host} and summarize it";
    }

    /// "/add example.com" and "/add name example.com": the task it made, or what was wrong. An address that is there already isn't added twice.
    public (string? Name, string? Wrong) Add(string rest)
    {
        var parts = rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > 2 || Site(parts[^1]) is not { } url) return (null, "Write the address of a website, such as `/add example.com`, or with a name of your own: `/add name example.com`");
        lock (_lock) if (parts.Length == 1 && _jobs.FirstOrDefault(j => j.Url == url) is { } there) return (there.Name, null);
        var name = parts.Length == 2 ? parts[0].TrimStart('/').ToLowerInvariant() : Free(new Uri(url).Host);
        return Save("", name, url, "", 0) is { } wrong ? (null, wrong) : (name, null);
    }

    /// A short name from the address: example for www.example.com, and example2 when that is taken.
    private string Free(string host)
    {
        var parts = new System.Globalization.IdnMapping().GetUnicode(host.ToLowerInvariant()).Split('.').SkipWhile(p => p is "www" or "m").ToArray();
        var at = parts.Length - 2;
        if (at > 0 && parts[at] is "co" or "com" or "net" or "org" or "gov" or "edu" or "ac") at = Math.Max(0, at - 1);      // example.co.uk
        var name = NotName().Replace(parts[Math.Max(0, at)], "");
        name = name.Length == 0 ? "site" : name.Length > 26 ? name[..26] : name;
        lock (_lock)
        {
            var free = name;
            for (var n = 2; Reserved.Contains(free) || _jobs.Any(j => j.Name == free); n++) free = $"{name}{n}";
            return free;
        }
    }
    [GeneratedRegex(@"[^\p{L}\p{N}_-]")] private static partial Regex NotName();

    public void Delete(string name)
    {
        lock (_lock)
        {
            _jobs.RemoveAll(j => j.Name == name);
            _past.Remove(name);
            try { Write(_file, _jobs); Write(_pastFile, _past); } catch (Exception ex) { Log.Quiet(ex); }
        }
    }

    /// "qrmzi.tv" and "https://qrmzi.tv/" are the same.
    public static string? Site(string text)
    {
        text = text.Trim();
        if (!text.Contains("://")) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u!.Host.Contains('.') ? u.AbsoluteUri : null;
    }

    /// "/qrmzi", "/grim qrmzi" and "/qrmzi qrmzi.tv": the name, and the address when one is given. Null when it isn't a task.
    public static (string Name, string? Url)? Command(string question) =>
        Typed().Match(question.Trim()) is { Success: true } m ? (m.Groups["name"].Value.ToLowerInvariant(), m.Groups["url"].Success ? Site(m.Groups["url"].Value) : null) : null;

    /// What is done by itself now. After a failure it waits an hour.
    public List<Job> Due(DateTime now)
    {
        lock (_lock) return [.. _jobs.Where(j => j.Every > 0 && (_past.GetValueOrDefault(j.Name) is not { } p || (now - p.At >= TimeSpan.FromHours(j.Every) && now - p.Tried >= TimeSpan.FromHours(1))))];
    }

    // MARK: Checking

    public async Task<Report> CheckAsync(string name, DateTime now, CancellationToken ct)
    {
        Job job;
        lock (_lock) job = _jobs.FirstOrDefault(j => j.Name == name) ?? throw new InvalidOperationException($"There is no task called /{name}.");
        await _one.WaitAsync(ct);
        try
        {
            List<Internet.Hit> links;
            try { links = await _web.LinksAsync(job.Url, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var why = ex is HttpRequestException { StatusCode: { } code } ? $"{new Uri(job.Url).Host} refused to show its page to Grim ({(int)code})." : $"{new Uri(job.Url).Host} couldn't be opened.";
                Keep(job, p => (p.Problem, p.Tried) = (why, now));
                throw new InvalidOperationException(why, ex);
            }
            if (links.Count == 0)
            {
                const string none = "The page opened, but it has no links that Grim can read. Some sites build their page only inside a browser.";
                Keep(job, p => (p.Problem, p.Tried) = (none, now));
                throw new InvalidOperationException(none);
            }
            Past? past;
            lock (_lock) past = _past.GetValueOrDefault(job.Name) is { } p && p.Url == job.Url && p.At != default ? p : null;
            var seen = past?.Seen.ToHashSet() ?? [];
            var words = job.Words.Split([',', '،'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var wanted = links.Where(l => words.Length == 0 || words.Any(w => l.Title.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
            var fresh = wanted.Where(l => !seen.Contains(l.Url)).ToList();
            var text = Tell(job, past?.At, past is null ? wanted : fresh, now);
            // All links count as seen, also those without the words, so other words later don't bring up old things.
            Keep(job, p =>
            {
                var now2 = links.Select(l => l.Url).ToHashSet();
                p.Seen = [.. now2.Concat(seen.Where(u => !now2.Contains(u))).Take(MostSeen)];
                (p.Url, p.At, p.Tried, p.Problem) = (job.Url, now, now, null);
            });
            return new(text, past is null ? 0 : fresh.Count);
        }
        finally { _one.Release(); }
    }

    private void Keep(Job job, Action<Past> change)
    {
        lock (_lock)
        {
            if (!_jobs.Contains(job)) return;                 // changed or deleted meanwhile
            if (!_past.TryGetValue(job.Name, out var p)) _past[job.Name] = p = new();
            change(p);
            try { Write(_pastFile, _past); } catch (Exception ex) { Log.Quiet(ex); }
        }
    }

    private static string Tell(Job job, DateTime? before, List<Internet.Hit> links, DateTime now)
    {
        var site = new Uri(job.Url).Host;
        var s = new StringBuilder();
        if (before is null)
            s.Append($"This is the first look at [{site}]({Safe(job.Url)}), so there is nothing to compare with yet. From now on, /{job.Name} tells you what was added.\n\n{(links.Count > 0 ? "On the page now:" : "Nothing on it has your words now.")}\n");
        else if (links.Count == 0)
            return $"Nothing new on [{site}]({Safe(job.Url)}) since {When(before.Value, now)}.";
        else s.Append($"**{links.Count} new** on [{site}]({Safe(job.Url)}) since {When(before.Value, now)}:\n");
        // All of them: the page shows the first ones, and the rest after a click (web/talk.js).
        foreach (var l in links.Take(MostShown)) s.Append($"- [{l.Title.Replace('[', '(').Replace(']', ')')}]({Safe(l.Url)})\n");
        if (links.Count > MostShown) s.Append($"\nThese are the first {MostShown} of {links.Count}.");
        return s.ToString().TrimEnd();
    }

    private static string Safe(string url) => url.Replace("(", "%28").Replace(")", "%29");
    private static string When(DateTime at, DateTime now) =>
        at.Date == now.Date ? $"{at:HH:mm} today" : at.Date == now.Date.AddDays(-1) ? $"{at:HH:mm} yesterday" : at.ToString("d MMMM, HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^[\p{L}\p{N}_-]{1,30}$")] private static partial Regex Name();
    [GeneratedRegex(@"^/\s*(?:grim\s+)?(?<name>[\p{L}\p{N}_-]{1,30})(?:\s+(?<url>(?:https?://)?[^\s/]+\.[^\s]+))?\s*/?$", RegexOptions.IgnoreCase)] private static partial Regex Typed();
}
