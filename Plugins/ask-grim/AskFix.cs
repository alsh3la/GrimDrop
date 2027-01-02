using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Drop;

/// Puts right what small models get wrong with tools. The ideas are from Forge (github.com/antoinezambelli/forge, MIT): a call that was written as text is still
/// a call, and one that is wrong is answered with what would be right, so that the next try works.
public static partial class AskFix
{
    /// Calls that came as words instead of as calls. Empty when the words are an answer.
    public static List<(string Name, string Arguments)> Calls(string text, IReadOnlyCollection<string> tools)
    {
        var found = new List<(string, string)>();
        // <function=music><parameter=do>next</parameter></function>, also with the tags mixed up: <function>music</parameter>
        foreach (Match m in Tagged().Matches(text))
        {
            var args = new JsonObject();
            foreach (Match p in Filled().Matches(m.Groups[2].Value)) args[p.Groups[1].Value] = p.Groups[2].Value.Trim();
            found.Add((m.Groups[1].Value, args.ToJsonString()));
        }
        if (!found.Any(f => tools.Contains(Known(f.Item1, tools)))) found.Clear();
        else found = [.. found.Select(f => (Known(f.Item1, tools), f.Item2))];
        if (found.Count > 0) return found;
        var rest = text;
        foreach (var json in Objects(text))
        {
            JsonObject? o;
            try { o = JsonNode.Parse(json) as JsonObject; } catch (JsonException) { continue; }
            if (o?["function"] is JsonObject inner) o = inner;
            if ((o?["name"] ?? o?["tool"])?.ToString() is not { } name || !tools.Contains(name = Known(name, tools))) continue;
            var with = o!["arguments"] ?? o["args"] ?? o["parameters"] ?? new JsonObject();
            found.Add((name, with is JsonValue ? with.ToString() : with.ToJsonString()));
            rest = rest.Replace(json, "");
        }
        // With much said around it, it's an example in an answer and not a call.
        return Regex.Replace(rest, @"</?tool_call>|```\w*|\[TOOL_CALLS\]|[\s\[\],]", "").Length <= 120 ? found : [];
    }

    /// Names that models give to tools of their own making, and the one that does it here.
    public static string Known(string name, IReadOnlyCollection<string> tools) => tools.Contains(name) ? name : name.ToLowerInvariant().Replace('-', '_') switch
    {
        "open_url" or "open_website" or "open_web_page" or "open_webpage" or "open_page" or "open_browser" or "browse" or "browser" or "visit" or "navigate" or "open_site" => "open_link",
        "search" or "google" or "google_search" or "internet_search" or "search_web" or "search_internet" or "websearch" => "web_search",
        "fetch" or "fetch_url" or "read_url" or "get_page" or "read_website" or "web_fetch" => "read_page",
        "launch_app" or "start_app" or "run_app" or "open_application" or "launch" => "open_app",
        _ => name,
    };

    /// The same for what is filled in.
    public static void Rename(AskTool tool, JsonObject args)
    {
        var (to, from) = tool.Name switch
        {
            "open_link" => ("page", new[] { "url", "link", "address", "website", "site" }), "read_page" => ("url", ["page", "link", "address"]),
            "web_search" => ("query", ["search", "words", "q", "text"]), "open_app" => ("name", ["app", "app_name", "application"]), _ => ("", []),
        };
        if (to == "" || args.ContainsKey(to) || from.FirstOrDefault(args.ContainsKey) is not { } was || (tool.Name == "open_link" && args.ContainsKey("search"))) return;
        args[to] = args[was]?.DeepClone();
        args.Remove(was);
    }

    /// What a person may see of an answer: without calls that were written into it.
    public static string Shown(string text) => text.Contains('<') ? Regex.Replace(Written().Replace(text, ""), @"\n{3,}", "\n\n").TrimEnd() : text;

    private static IEnumerable<string> Objects(string text)
    {
        for (var at = text.IndexOf('{'); at >= 0; at = at + 1 < text.Length ? text.IndexOf('{', at + 1) : -1)
        {
            var (depth, quoted, end) = (0, false, -1);
            for (var i = at; i < text.Length && end < 0; i++)
            {
                if (quoted) { if (text[i] == '\\') i++; else if (text[i] == '"') quoted = false; }
                else if (text[i] == '"') quoted = true;
                else if (text[i] == '{') depth++;
                else if (text[i] == '}' && --depth == 0) end = i;
            }
            if (end < 0) yield break;
            yield return text[at..(end + 1)];
            at = end;
        }
    }

    /// For a tool that doesn't exist: the one that was probably meant, or all of them.
    public static string Unknown(string name, IReadOnlyCollection<string> tools)
    {
        var parts = name.ToLowerInvariant().Split('_', '-', '.', ' ').Where(p => p.Length > 2).ToHashSet();
        var near = tools.Select(t => (Tool: t, Score: t.Split('_').Count(parts.Contains))).Where(x => x.Score > 0).OrderByDescending(x => x.Score).Take(3).Select(x => x.Tool).ToList();
        return $"There is no tool called {name}. {(near.Count > 0 ? $"Did you mean {string.Join(" or ", near)}?" : $"The tools are: {string.Join(", ", tools)}.")} Call one that fits, or tell the user that it can't be done.";
    }

    /// What a tool wants, in one line.
    public static string Wants(AskTool tool)
    {
        var shape = (JsonObject)JsonNode.Parse(tool.Parameters)!;
        var must = (shape["required"] as JsonArray ?? []).Select(n => n!.ToString()).ToHashSet();
        return $"{tool.Name} takes {{{string.Join(", ", ((JsonObject)shape["properties"]!).Select(p => $"\"{p.Key}\": {(p.Value!["enum"] is JsonArray some ? string.Join("|", some.Select(s => s!.ToString())) : p.Value["type"])}{(must.Contains(p.Key) ? " (needed)" : "")}"))}}}";
    }

    /// Says that something was done. In the past only: "I can open it" isn't it.
    public static bool Claims(string text) => Claim().IsMatch(text);

    /// Says that it can't do something itself. Small models do, also for what they have a tool for.
    public static bool Refuses(string text) => Cannot().IsMatch(text);

    /// How many things are asked for at once: "mute my mic and lock the PC, then play my Gym playlist" are three.
    public static int Parts(string question) => question.Length > 600 ? 1 : Math.Max(1, Verb().Matches(question).Count);

    [GeneratedRegex(@"<function(?:=|>|\s+name=""?)\s*([\w.-]+)""?\s*(?:>|</\w+>)?(.*?)(?:</function>|(?=<function)|\z)", RegexOptions.Singleline)] private static partial Regex Tagged();
    [GeneratedRegex(@"<tool_call>.*?(?:</tool_call>|\z)|<function(?:=|>|\s+name=).*?(?:</function>|\z)|</?tool_call>|<(?:t(?:o(?:o(?:l(?:_(?:c(?:a(?:l(?:l)?)?)?)?)?)?)?)?)?\z", RegexOptions.Singleline)] private static partial Regex Written();
    [GeneratedRegex(@"<parameter=([\w.-]+)>(.*?)(?:</parameter>|(?=<parameter)|(?=</)|\z)", RegexOptions.Singleline)] private static partial Regex Filled();
    [GeneratedRegex(@"^\W*(done\b|(ok(ay)?[,.!]? )?(i['’]?ve|i have|i) (now |just |already |successfully )?(opened|started|set|cancell?ed|played|paused|stopped|added|saved|created|deleted|removed|sent|turned|muted|unmuted|locked|exported|cut|trimmed|rendered|remembered|scheduled|closed)\b|تم (فتح|تشغيل|إيقاف|ايقاف|إلغاء|الغاء|حفظ|إضافة|اضافة|ضبط|قفل|حذف|إرسال|كتم|قص|تصدير)|(فتحت|شغلت|وقفت|ألغيت|الغيت|حفظت|أضفت|اضفت|قفلت|كتمت|قصيت)(?!\p{L}))", RegexOptions.IgnoreCase)]
    private static partial Regex Claim();
    [GeneratedRegex(@"\b(?:i(?: am|['’]m)?(?: sorry,? (?:but )?i)? ?(?:cannot|can['’]?t|can not|unable to|not able to|don['’]t have (?:the ability|access|a way))|as an ai)\b|لا (?:أستطيع|استطيع|يمكنني|أقدر|اقدر)|ما (?:أقدر|اقدر)|ليس بإمكاني|لا أملك القدرة", RegexOptions.IgnoreCase)]
    private static partial Regex Cannot();
    [GeneratedRegex(@"(?:^|[,;.\n]|\band\b|\bthen\b|\balso\b|ثم|بعدها)\s*(?:please |then |also |and )*(?:open|launch|start|play|pause|stop|skip|find|search|shut|restart|turn|set|cancel|keep|remember|mute|unmute|lock|add|cut|trim|export|make|take|summari[sz]e|read)\b|(?:^|[،,\n]|\sو|ثم |بعدها )\s*(?:افتح|شغل|شغّل|وقف|اطفي|ابحث|ألغ|الغ|تذكر|احفظ|اكتم|اقفل|أضف|اضف|قص|صدر|لخص|سوي)(?!\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex Verb();
}
