using System.Text.RegularExpressions;

namespace Drop;

/// A link, what was found out about it, and what becomes of it in the new file.
public sealed class Item(MarkLink link, string folder, bool loose)
{
    public MarkLink Link => link;
    public int Id => link.Id;
    /// The folders it's in, as "Bar / Design".
    public string Folder => folder;
    /// Directly on the bookmarks bar, where it's seen all the time.
    public bool Loose => loose;

    public string? NewTitle { get; set; }
    public string? NewUrl { get; set; }
    public string? NewFolder { get; set; }              // a folder it had ("Bar / Design") or the name of a new one, null: stays where it is
    public bool Gone { get; set; }

    public int CopyOf { get; set; }                      // the one that stays
    public bool KeepCopy { get; set; }

    public string State { get; set; } = "";              // "" not checked, ok, moved, dead, unsure, skipped
    public string? Why { get; set; }
    public string? Moved { get; set; }                   // where it is now
    public string? Saved { get; set; }                   // its copy in the Internet Archive
    public bool Looked { get; set; }
    public List<Found> Others { get; set; } = [];
    public sealed record Found(string Title, string Url, string About);

    public string Title => NewTitle ?? link.Title;
    public string Url => NewUrl ?? link.Url;
    public bool Changed => NewTitle is not null || NewUrl is not null || NewFolder is not null;
}

/// The bookmarks as they were and as they'll be. Nothing here changes what was read: the new file is made from both.
public sealed partial class Tidy
{
    public Tidy(MarkFolder root)
    {
        Root = root;
        Walk(root, "", false, true);
        ById = Items.ToDictionary(i => i.Id);
        FindCopies();
    }

    private void Walk(MarkFolder folder, string path, bool bar, bool top)
    {
        foreach (var m in folder.Inside)
            if (m is MarkLink l) Items.Add(new(l, path, bar));
            else if (m is MarkFolder f)
            {
                var at = top ? f.Title : $"{path} / {f.Title}";
                Paths.TryAdd(at, f);
                Walk(f, at, f.IsBar, false);
                Folders++;
            }
    }

    /// The folders it had, by "Bar / Design".
    public Dictionary<string, MarkFolder> Paths { get; } = [];

    public MarkFolder Root { get; }
    public List<Item> Items { get; } = [];
    public Dictionary<int, Item> ById { get; }
    public int Folders { get; private set; }
    /// Copies are left out of the new file.
    public bool NoCopies { get; set; } = true;
    public int Copies => Items.Count(i => i.CopyOf > 0);
    public bool LeftOut(Item i) => i.Gone || (NoCopies && i.CopyOf > 0 && !i.KeepCopy);
    public int Left => Items.Count(LeftOut);

    // MARK: Copies

    /// The same page with another spelling: http or https, www, the end, and what ads add to an address.
    public static string Same(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return url.Trim();
        var host = u.IdnHost.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        var query = string.Join('&', u.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Where(q => !Tracking().IsMatch(q)));
        var part = u.Fragment.StartsWith("#/") || u.Fragment.StartsWith("#!") ? u.Fragment : "";
        return $"{host}{(u.IsDefaultPort ? "" : ":" + u.Port)}{u.AbsolutePath.TrimEnd('/')}?{query}{part}";
    }

    private void FindCopies()
    {
        foreach (var same in Items.GroupBy(i => Same(i.Link.Url)).Where(g => g.Count() > 1))
        {
            // The one on the bar stays, then the one that was sorted into a folder, then the oldest.
            var stays = same.OrderByDescending(i => i.Loose).ThenByDescending(i => i.Folder.Count(c => c == '/')).ThenBy(i => i.Link.Added == 0 ? long.MaxValue : i.Link.Added).First();
            foreach (var i in same) if (i != stays) i.CopyOf = stays.Id;
        }
    }

    // MARK: Titles

    /// A title without what sites put around it: "(3) Home | Welcome!!" has no better name in it, so Grim only takes away what is surely too much.
    public static string Clean(string title, string url)
    {
        var t = Unread().Replace(title, "").Trim();
        var parts = Between().Split(t).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        if (parts.Count > 1) parts.RemoveAll(p => Empty().IsMatch(p));
        t = parts.Count == 0 ? t : string.Join(" - ", parts.Distinct(StringComparer.OrdinalIgnoreCase));
        t = Loud().Replace(t, "").Trim();
        if (t.Length == 0 || Uri.TryCreate(t, UriKind.Absolute, out _)) t = Site(url);
        return t;
    }

    public static string Site(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Length > 0 ? (u.Host.StartsWith("www.") ? u.Host[4..] : u.Host) : url;

    // MARK: The new file

    public const string Unsorted = "Unsorted";

    /// The folder that new ones are made in: the bookmarks bar when there is one.
    private static MarkFolder Home(MarkFolder root) => root.Inside.OfType<MarkFolder>().FirstOrDefault(f => f.IsBar) ?? root;

    public MarkFolder Make()
    {
        var moved = Items.Where(i => i.NewFolder is not null && !LeftOut(i)).ToList();
        var into = moved.Where(i => Paths.ContainsKey(i.NewFolder!)).ToLookup(i => Paths[i.NewFolder!]);
        MarkFolder Copy(MarkFolder from)
        {
            var to = new MarkFolder { Title = from.Title, More = from.More, About = from.About };
            foreach (var m in from.Inside)
                switch (m)
                {
                    case MarkLink l when ById[l.Id] is var i: if (!LeftOut(i) && i.NewFolder is null) to.Inside.Add(Link(i)); break;
                    case MarkFolder f:
                        var inner = Copy(f);
                        // A folder that lost everything goes too. One that was empty before, or is the bar, stays.
                        if (inner.Inside.Any(x => x is not MarkLine) || (!f.Links.Any() && !f.Inside.OfType<MarkFolder>().Any()) || f.IsBar) to.Inside.Add(inner);
                        break;
                    default: if (to.Inside.Count > 0 && to.Inside[^1] is not MarkLine) to.Inside.Add(m); break;
                }
            to.Inside.AddRange(into[from].Select(Link));
            return to;
        }
        var root = Copy(Root);
        var home = Home(root);
        foreach (var some in moved.Where(i => !Paths.ContainsKey(i.NewFolder!)).GroupBy(i => i.NewFolder!, StringComparer.CurrentCultureIgnoreCase).OrderBy(g => g.Key == Unsorted).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            var folder = home.Inside.OfType<MarkFolder>().FirstOrDefault(f => f.Title.Equals(some.Key, StringComparison.CurrentCultureIgnoreCase));
            if (folder is null) home.Inside.Add(folder = new() { Title = some.Key });
            folder.Inside.AddRange(some.OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase).Select(Link));
        }
        return root;
    }

    private static MarkLink Link(Item i) => new() { Id = i.Id, Title = i.Title, Url = i.Url, More = i.Link.More, About = i.Link.About };

    [GeneratedRegex(@"^(utm_\w+|fbclid|gclid|igshid|mc_[ce]id|ref_src|si)=", RegexOptions.IgnoreCase)] private static partial Regex Tracking();
    [GeneratedRegex(@"^\(\d+\+?\)\s*")] private static partial Regex Unread();
    [GeneratedRegex(@"\s+[|–—·•»-]\s+")] private static partial Regex Between();
    [GeneratedRegex(@"^(home ?page|home|welcome|index|untitled|new tab|الرئيسية|الصفحة الرئيسية)$", RegexOptions.IgnoreCase)] private static partial Regex Empty();
    [GeneratedRegex(@"!{2,}")] private static partial Regex Loud();
}
