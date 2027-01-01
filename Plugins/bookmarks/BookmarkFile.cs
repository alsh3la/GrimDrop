using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Drop;

/// Something in a bookmarks file, in its place: a folder, a link, or a line between them.
public abstract class Mark
{
    /// As they were in the file, such as the date it was added and its picture.
    public List<(string Name, string Value)> More { get; init; } = [];
    public string? About { get; set; }
    public string? Get(string name) => More.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
}
public sealed class MarkLine : Mark;
public sealed class MarkFolder : Mark
{
    public string Title { get; set; } = "";
    public List<Mark> Inside { get; } = [];
    public bool IsBar => Get("PERSONAL_TOOLBAR_FOLDER") == "true";
    public IEnumerable<MarkLink> Links => Inside.SelectMany(m => m is MarkFolder f ? f.Links : m is MarkLink l ? [l] : []);
}
public sealed class MarkLink : Mark
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public long Added => long.TryParse(Get("ADD_DATE"), out var n) ? n : 0;
}

/// The file every browser exports and imports ("Netscape bookmarks", HTML that never closes its lines).
public static partial class BookmarkFile
{
    private const int MostLinks = 50_000, Deepest = 60;

    public static MarkFolder Read(string html)
    {
        var root = new MarkFolder();
        var open = new Stack<MarkFolder>([root]);
        MarkFolder? next = null;                 // its list comes after its name
        Mark last = root;
        var id = 0;
        foreach (Match m in Parts().Matches(html))
        {
            if (m.Groups["a"].Success)
            {
                var more = Attributes(m.Groups["a"].Value);
                var url = more.FirstOrDefault(x => x.Name.Equals("HREF", StringComparison.OrdinalIgnoreCase)).Value;
                if (string.IsNullOrWhiteSpace(url) || id >= MostLinks) continue;
                more.RemoveAll(x => x.Name.Equals("HREF", StringComparison.OrdinalIgnoreCase));
                var link = new MarkLink { Id = ++id, Title = Words(m.Groups["title"].Value), Url = url.Trim(), More = more };
                open.Peek().Inside.Add(link);
                last = link;
            }
            else if (m.Groups["h"].Success)
            {
                next = new() { Title = Words(m.Groups["name"].Value), More = Attributes(m.Groups["h"].Value) };
                open.Peek().Inside.Add(next);
                last = next;
            }
            else if (m.Groups["open"].Success) { if (open.Count < Deepest) open.Push(next ?? open.Peek()); next = null; }
            else if (m.Groups["close"].Success) { if (open.Count > 1) open.Pop(); next = null; }
            else if (m.Groups["line"].Success) open.Peek().Inside.Add(new MarkLine());
            else if (Words(m.Groups["about"].Value) is { Length: > 0 } about) last.About = about;
        }
        if (id == 0) throw new InvalidDataException("No bookmarks are in this file. Export them in your browser first, then choose the .html file it makes.");
        return root;
    }

    private static List<(string Name, string Value)> Attributes(string text) => [.. Attribute().Matches(text).Select(m => (m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Value)))];
    private static string Words(string html) => Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(html, "")), " ").Trim();

    public static string Write(MarkFolder root)
    {
        var t = new StringBuilder("<!DOCTYPE NETSCAPE-Bookmark-file-1>\n<!-- This is an automatically generated file.\n     It will be read and overwritten.\n     DO NOT EDIT! -->\n<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">\n<TITLE>Bookmarks</TITLE>\n<H1>Bookmarks</H1>\n");
        Inside(t, root, 0);
        return t.ToString();
    }

    private static void Inside(StringBuilder t, MarkFolder folder, int depth)
    {
        var gap = new string(' ', depth * 4);
        t.Append(gap).Append("<DL><p>\n");
        foreach (var m in folder.Inside)
        {
            var more = string.Concat(m.More.Select(x => $" {x.Name}=\"{Safe(x.Value)}\""));
            if (m is MarkLink l) t.Append($"{gap}    <DT><A HREF=\"{Safe(l.Url)}\"{more}>{Safe(l.Title)}</A>\n");
            else if (m is MarkFolder f) t.Append($"{gap}    <DT><H3{more}>{Safe(f.Title)}</H3>\n");
            else t.Append($"{gap}    <HR>\n");
            if (m.About is not null) t.Append($"{gap}    <DD>{Safe(m.About)}\n");
            if (m is MarkFolder inner) Inside(t, inner, depth + 1);
        }
        t.Append(gap).Append("</DL><p>\n");
    }

    public static string Safe(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    [GeneratedRegex("""<A\b(?<a>(?>[^<>"]+|"[^"]*")*)>(?<title>.{0,4000}?)</A>|<H3\b(?<h>(?>[^<>"]+|"[^"]*")*)>(?<name>.{0,4000}?)</H3>|(?<open><DL\b[^>]*>)|(?<close></DL>)|(?<line><HR\b[^>]*>)|<DD>(?<about>[^<]*)""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Parts();
    [GeneratedRegex("""([\w:-]+)\s*=\s*"([^"]*)"\s*""")] private static partial Regex Attribute();
    [GeneratedRegex("<[^>]*>")] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
