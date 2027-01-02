using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Drop;

/// Web pages in the person's browser: which page and which browser is meant, and what a short "yes" says yes to.
/// Small models like to say that they can't open a link, so Grim does what is clear by itself.
public static partial class AskOpen
{
    public static readonly string[] Browsers = ["brave", "chrome", "edge", "firefox", "opera", "vivaldi"];

    /// What was said: a page (Words is "" for "it" or "the link"), or a search for Words in the browser.
    public sealed record Wish(string Words, string Browser, bool Search);

    /// "Open it in Brave", "yes, open the link", "search for red shoes in Chrome". Null when it's anything else.
    public static Wish? Read(string question)
    {
        var (q, browser) = Split(question);
        if (browser != "" && q.ToLowerInvariant() is ("open" or "افتح")) return new("", browser, false);
        if (Opening().Match(q) is { Success: true } o)
        {
            var what = o.Groups["x"].Value.Trim(' ', '"', '“', '”', '«', '»');
            if (It().IsMatch(what)) return new("", browser, false);
            return browser != "" || AskChat.Addresses(what) is [var one] && !what.Contains(' ') && one.Length > 0 ? new(what, browser, false) : null;
        }
        return browser != "" && Searching().Match(q) is { Success: true } s && Text.Words(s.Groups["x"].Value).Count() > 1 ? new(s.Groups["x"].Value.Trim(), browser, true) : null;
    }

    /// Without a yes at the start and a browser at the end.
    private static (string Left, string Browser) Split(string question)
    {
        var q = " " + Yes().Replace(Spaces().Replace(question, " ").Trim().TrimEnd('.', '!', '?', '؟', ' '), "").Trim();
        return In().Match(q) is { Success: true } m ? (q[..m.Index].Trim(), Name(m.Groups["b"].Value)) : (q.Trim(), "");
    }

    /// "Open Discord" or "افتح ديسكورد": the app's name. Null when something else is meant, such as a page of Grim, a file, or more than one thing.
    public static string? App(string question)
    {
        var (q, browser) = Split(question);
        if (browser != "" || !Launching().IsMatch(q)) return null;
        return AppName(Launching().Replace(q, ""));
    }

    /// The same for a name alone: "Brave".
    public static string? AppName(string said)
    {
        var name = Around().Replace(said.Trim(' ', '"', '“', '”', '.', '!'), "").Trim();
        if (name.Length is 0 or > 40 || name.Count(c => c == ' ') > 3 || AskTools.Pages.Contains(name.ToLowerInvariant()) || NotApp().IsMatch(name) || AskChat.Addresses(name).Count > 0) return null;
        return name;
    }

    /// The browser in general: "browser", "المتصفح".
    public static bool IsBrowser(string name) => AnyBrowser().IsMatch(name.Trim());

    private static readonly Dictionary<string, string> Arabic = new()
    {
        ["ديسكورد"] = "Discord", ["دسكورد"] = "Discord", ["ستيم"] = "Steam", ["سبوتيفاي"] = "Spotify", ["سبوتفاي"] = "Spotify", ["واتساب"] = "WhatsApp", ["واتس"] = "WhatsApp", ["تيليجرام"] = "Telegram", ["تلغرام"] = "Telegram", ["تليجرام"] = "Telegram",
        ["كلود"] = "Claude", ["اولاما"] = "Ollama", ["أولاما"] = "Ollama", ["وورد"] = "Word", ["اكسل"] = "Excel", ["إكسل"] = "Excel", ["المفكرة"] = "Notepad", ["الحاسبة"] = "Calculator", ["الآلة الحاسبة"] = "Calculator", ["فوتوشوب"] = "Photoshop", ["فورتنايت"] = "Fortnite", ["ماينكرافت"] = "Minecraft",
    };
    /// An app's name as Windows has it.
    public static string AsInstalled(string name) => Arabic.GetValueOrDefault(name.Trim()) ?? (Name(name.Trim()) is { Length: > 0 } b ? Shown(b) : name.Trim());

    /// "Search for red shoes", "ابحث عن ...": what to search for. Null when it's about files or isn't a search.
    public static string? Search(string question) => Searching().Match(Split(question).Left) is { Success: true } m && !OfThisPc().IsMatch(question) ? m.Groups["x"].Value.Trim() : null;

    /// The browser that is named in a text, or "".
    public static string Browser(string text) => Named().Match(text) is { Success: true } m ? Name(m.Groups["b"].Value) : "";

    /// It's about something in the browser: opening a page, or searching there.
    public static bool Wants(string question) => Read(question) is not null || (Browser(question) != "" && Does().IsMatch(question));

    public static bool Opens(string question) => OpenWord().IsMatch(question) || Wants(question);

    private static string Name(string said) => said.ToLowerInvariant() switch
    {
        "brave" or "بريف" or "برايف" => "brave", "chrome" or "google chrome" or "كروم" or "جوجل كروم" => "chrome", "edge" or "microsoft edge" or "ايدج" or "إيدج" => "edge",
        "firefox" or "فايرفوكس" => "firefox", "opera" or "اوبرا" or "أوبرا" => "opera", "vivaldi" => "vivaldi", _ => "",
    };

    public static string Shown(string browser) => browser.Length == 0 ? "the browser" : char.ToUpperInvariant(browser[0]) + browser[1..];

    /// Only a yes, perhaps with a browser.
    public static bool IsYes(string question) => Yes().IsMatch(question.Trim()) && Split(question).Left == "";

    /// What an answer offers at its end: the sentence, and whether it's a search or a page to open. Null when it offers nothing.
    public static (string Says, bool Search, bool Open)? Offer(string answer)
    {
        var text = Spaces().Replace(answer, " ").Trim().TrimEnd('*', '_', ' ');
        if (!text.EndsWith('?') && !text.EndsWith('؟')) return null;
        var parts = Sentences().Split(text);
        var says = parts[^1];
        if (!Offers().IsMatch(says)) return null;
        if (OpenWord().IsMatch(says)) return (says, false, true);
        if (SearchWord().IsMatch(says)) return (says, true, false);
        // "I can search the internet for that. Would you like me to do that?"
        return parts.Length > 1 && That().IsMatch(says) ? ($"{parts[^2]} {says}", SearchWord().IsMatch(parts[^2]), false) : (says, false, false);
    }

    /// Says that it searched. In the past only.
    public static bool SaysSearched(string text) => Searched().IsMatch(text);

    /// The links in a report that Grim wrote.
    public static List<AskLink> Links(string report) => [.. Link().Matches(report).Select(m => new AskLink(m.Groups[1].Value, m.Groups[2].Value))];

    /// The link whose title has all of these words, the first one when there are more.
    public static AskLink? Find(IEnumerable<AskLink> links, string words)
    {
        var all = Text.Words(words).ToHashSet();
        return all.Count == 0 ? null : links.FirstOrDefault(l => all.IsSubsetOf(Text.Words(l.Title)));
    }

    /// The link that a talk was about: its address was written, or its title shares the most words. Null when that isn't clear.
    public static AskLink? About(IReadOnlyList<AskLink> links, string talk)
    {
        if (links.Where(l => talk.Contains(l.Url)).DistinctBy(l => l.Url).ToList() is [var written]) return written;
        var words = Text.Words(talk).ToHashSet();
        var best = links.DistinctBy(l => l.Url).Select(l => (Link: l, Score: Text.Words(l.Title).Distinct().Count(words.Contains))).OrderByDescending(x => x.Score).ToList();
        // Two with the same title, such as a picture and its name, are the same page to a person.
        return best.Count > 0 && best[0].Score > 1 && best.TakeWhile(x => x.Score == best[0].Score).All(x => x.Link.Title == best[0].Link.Title) ? best[0].Link : null;
    }

    /// A search in the browser. Both keep no profile of who searches.
    public static string Searches(string words, string browser) => (browser == "brave" ? "https://search.brave.com/search?q=" : "https://duckduckgo.com/?q=") + Uri.EscapeDataString(words);

    /// The program of the normal browser, or null.
    [SupportedOSPlatform("windows")]
    public static string? Normal()
    {
        using var choice = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
        if (choice?.GetValue("ProgId") is not string id) return null;
        using var command = Registry.ClassesRoot.OpenSubKey($@"{id}\shell\open\command");
        return command?.GetValue("") is string line && Exe().Match(line) is { Success: true } m && File.Exists(m.Groups[1].Value) ? m.Groups[1].Value : null;
    }

    /// Where a browser is installed, or null.
    [SupportedOSPlatform("windows")]
    public static string? Program(string browser)
    {
        var (file, folders) = browser switch
        {
            "brave" => ("brave.exe", new[] { @"BraveSoftware\Brave-Browser\Application" }), "chrome" => ("chrome.exe", [@"Google\Chrome\Application"]), "edge" => ("msedge.exe", [@"Microsoft\Edge\Application"]),
            "firefox" => ("firefox.exe", ["Mozilla Firefox"]), "opera" => ("opera.exe", [@"Programs\Opera", "Opera"]), "vivaldi" => ("vivaldi.exe", [@"Vivaldi\Application"]), _ => ("", []),
        };
        if (file == "") return null;
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{file}");
            if (key?.GetValue("") is string at && File.Exists(at.Trim('"'))) return at.Trim('"');
        }
        return new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData }
            .SelectMany(f => folders.Select(d => Path.Combine(Environment.GetFolderPath(f), d, file))).FirstOrDefault(File.Exists);
    }

    [GeneratedRegex("""^"?([^"]+?\.exe)""", RegexOptions.IgnoreCase)] private static partial Regex Exe();
    [GeneratedRegex(@"^(?:can you |could you )?(?:open(?: up)?|launch|افتح(?: لي)?|إفتح(?: لي)?) ", RegexOptions.IgnoreCase)] private static partial Regex Launching();
    [GeneratedRegex(@"^(?:the )?(?:app |game |program )?|^(?:تطبيق|برنامج|لعب[ةه]) |(?: app| game| program)?(?: for me| now| please| الآن| الان| لو سمحت)*$", RegexOptions.IgnoreCase)] private static partial Regex Around();
    [GeneratedRegex(@"^(?:it|this|that|them|something|anything|ه|ها)$|\b(?:and|then|my|a|an|first|second|third|fourth|fifth|one|thing|things|last|newest|latest|files?|folders?|pages?|links?|sites?|websites?|pdfs?|documents?|photos?|pictures?|videos?|downloads|results?|articles?|tabs?|windows?|door|settings|playlists?|songs?|grim)\b|ملف|مجلد|صفح|رابط|موقع|الأول|الاول|الثاني|الثالث|آخر|اخر|إعدادات|اعدادات|قائم|أغني|اغني|\sو", RegexOptions.IgnoreCase)] private static partial Regex NotApp();
    [GeneratedRegex(@"^(?:the |my |a |default |web |internet )*browser$|^(?:ال)?متصفح(?: الإنترنت| الانترنت)?$", RegexOptions.IgnoreCase)] private static partial Regex AnyBrowser();
    [GeneratedRegex(@"\b(?:files?|folders?|pdfs?|documents?|photos?|screenshots?|downloads?|my)\b|ملف|مجلد|الصور|التنزيلات", RegexOptions.IgnoreCase)] private static partial Regex OfThisPc();
    private const string Known = @"(?<b>brave|(?:google )?chrome|(?:microsoft )?edge|firefox|opera|vivaldi|بريف|برايف|(?:جوجل )?كروم|[اإ]يدج|فايرفوكس|[اأ]وبرا)";
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"^(?:(?:yes|yeah|yep|yup|sure|ok|okay|please|do it|go ahead|do that|of course|نعم|[اأإ]يه|[اأ]يوه?|[اأ]جل|تمام|[اأ]وكي|طيب|يلا|سو[يّ]?ه?ا?|من فضلك|لو سمحت)(?![\p{L}\p{N}])[\s,،.!]*)+", RegexOptions.IgnoreCase)] private static partial Regex Yes();
    [GeneratedRegex(@"\s+(?:in|via|with|on|using|through|by|في|على|عبر|من خلال|باستخدام)\s+(?:the |my |متصفح |المتصفح |برنامج )?" + Known + @"(?: browser)?$|\s+ب" + Known + "$", RegexOptions.IgnoreCase)] private static partial Regex In();
    [GeneratedRegex(@"(?<![\p{L}\p{N}])" + Known + @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase)] private static partial Regex Named();
    [GeneratedRegex(@"^(?:can you |could you )?(?:(?:open|go to|show me) (?<x>.+)|(?:افتح|إفتح)(?:(?<x>ه|ها)| (?:لي )?(?<x>.+)))$", RegexOptions.IgnoreCase)] private static partial Regex Opening();
    [GeneratedRegex(@"^(?:ه|ها|it|this|that|(?:it|this|that|the) ?(?:link|page|site|website|web ?page|episode|video|article)(?: (?:now|please))?|it now|(?:هذا )?(?:الرابط|الصفح[ةه]|الموقع|الحلق[ةه]|المقال|رابط المشاهد[ةه])(?: الآن| الان)?)$", RegexOptions.IgnoreCase)] private static partial Regex It();
    [GeneratedRegex(@"^(?:can you |could you )?(?:search(?: the (?:web|internet))?(?: for)?|look up|look for|find|google|(?:ابحث|إبحث|بحث|دور|دوّر)(?: لي)?(?: عن| على)?) (?<x>.+)$", RegexOptions.IgnoreCase)] private static partial Regex Searching();
    [GeneratedRegex(@"\b(?:open|search|find|look|show|go to|watch|play)\b|افتح|فتح|بحث|دور|شغل", RegexOptions.IgnoreCase)] private static partial Regex Does();
    [GeneratedRegex(@"(?<=[.!?؟…])\s+")] private static partial Regex Sentences();
    [GeneratedRegex(@"\b(?:would you like|do you want|want me to|shall i|should i|may i|can i)\b|هل (?:تريد|ترغب|تحب|تود|[اأ]\p{L}{2,})|تريدني|تبيني|تبغاني|تبي |تحب |ودك", RegexOptions.IgnoreCase)] private static partial Regex Offers();
    [GeneratedRegex(@"\bopen\b|[اأن]?فتح", RegexOptions.IgnoreCase)] private static partial Regex OpenWord();
    [GeneratedRegex(@"\b(?:search|look (?:it|that|this|them|these|those)? ?up|look online|check online|browse)\b|بحث", RegexOptions.IgnoreCase)] private static partial Regex SearchWord();
    [GeneratedRegex(@"\b(?:that|this|it|so)\b|ذلك|هذا|كذا", RegexOptions.IgnoreCase)] private static partial Regex That();
    [GeneratedRegex(@"\b(?:i(?:['’]ve| have)?(?: just| already)? (?:searched|looked up)|(?:my|the) search (?:found|shows?|returned))\b|تم البحث|لقد بحثت|(?<!\p{L})بحثت(?!\p{L})", RegexOptions.IgnoreCase)] private static partial Regex Searched();
    [GeneratedRegex(@"\[([^\]\n]+)\]\((https?://[^\s)]+)\)")] private static partial Regex Link();
}
