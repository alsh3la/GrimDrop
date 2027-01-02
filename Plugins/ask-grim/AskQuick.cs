using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Drop;

/// Plain commands such as "skip" or "pause": Grim knows what they mean, so the AI isn't loaded and the graphics card does nothing.
/// Only whole sentences that can mean one thing. Everything else goes to the AI.
public static partial class AskQuick
{
    private static readonly Dictionary<string, string> Music = new()
    {
        ["next"] = "next", ["skip"] = "next", ["skip it"] = "next", ["skip this"] = "next", ["skip song"] = "next", ["skip this song"] = "next", ["skip the song"] = "next", ["next song"] = "next", ["play next"] = "next", ["play the next song"] = "next",
        ["previous"] = "previous", ["previous song"] = "previous", ["last song"] = "previous", ["go back"] = "previous",
        ["pause"] = "pause", ["pause music"] = "pause", ["pause the music"] = "pause", ["pause song"] = "pause", ["pause the song"] = "pause",
        ["resume"] = "resume", ["resume music"] = "resume", ["resume the music"] = "resume", ["unpause"] = "resume", ["continue the music"] = "resume",
        ["stop music"] = "stop", ["stop the music"] = "stop",
        ["سكب"] = "next", ["التالي"] = "next", ["اللي بعدها"] = "next", ["الاغنيه التاليه"] = "next", ["الاغنيه اللي بعدها"] = "next", ["غير الاغنيه"] = "next", ["اللي قبلها"] = "previous", ["الاغنيه السابقه"] = "previous",
        ["وقف الاغنيه"] = "pause", ["وقف الموسيقي"] = "pause", ["اوقف الموسيقي"] = "pause", ["كمل الاغنيه"] = "resume", ["كمل الموسيقي"] = "resume",
    };

    private static readonly string[] Cancels = ["cancel shutdown", "cancel the shutdown", "cancel shutdown timer", "cancel the shutdown timer", "cancel the timer", "الغ ايقاف الكمبيوتر", "الغي ايقاف الكمبيوتر", "الغ المؤقت", "الغي المؤقت"];

    /// The date, the day or the time: the PC knows it, an AI guesses.
    public static string? Tell(string question, DateTime now)
    {
        var q = Plain(question.Trim().TrimEnd('?', '؟', ' '));
        if (Today().Match(q) is not { Success: true } m) return null;
        var time = m.Groups["t"].Success;
        if (!m.Groups["ar"].Success) return now.ToString(time ? "'It is' HH:mm 'on' dddd." : "'Today is' dddd, d MMMM yyyy.", CultureInfo.InvariantCulture);
        string[] days = ["الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"], months = ["يناير", "فبراير", "مارس", "أبريل", "مايو", "يونيو", "يوليو", "أغسطس", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر"];
        return time ? $"الساعة {now:HH:mm}، يوم {days[(int)now.DayOfWeek]}." : $"اليوم {days[(int)now.DayOfWeek]}، {now.Day} {months[now.Month - 1]} {now.Year}.";
    }

    public static (string Tool, JsonObject Args)? Read(string question)
    {
        var q = Plain(question);
        var place = "";
        if (Where().Match(q) is { Success: true } at) { place = at.Groups[1].Value is "discord" or "ديسكورد" ? "discord" : "party"; q = q[..at.Index].Trim(); }
        (string, JsonObject) Song(JsonObject a) { if (place != "") a["place"] = place; return ("music", a); }
        if (Music.TryGetValue(q, out var does)) return Song(new() { ["do"] = does });
        if (Volume().Match(q) is { Success: true } v && int.Parse(v.Groups[1].Value) is <= 100 and var n) return Song(new() { ["do"] = "volume", ["volume"] = n });
        if (place != "") return null;
        if (Cancels.Contains(q)) return ("shutdown_timer", new() { ["do"] = "cancel" });
        if (Off().Match(q) is { Success: true } off)
        {
            var (many, hours) = (off.Groups["n"].Value is { Length: > 0 } d ? int.Parse(d) : 1, off.Groups["h"].Success);
            if (many is > 0 and < 1000) return ("shutdown_timer", new() { ["do"] = "start", ["action"] = off.Groups["re"].Success ? "restart" : "shutdown", [hours ? "hours" : "minutes"] = many });
        }
        return null;
    }

    private static readonly Dictionary<string, string> Small = new()
    {
        ["lock the pc"] = "lock_pc", ["lock my pc"] = "lock_pc", ["lock pc"] = "lock_pc", ["lock the computer"] = "lock_pc", ["اقفل الكمبيوتر"] = "lock_pc", ["اقفل الجهاز"] = "lock_pc",
        ["mute my mic"] = "mute_or_unmute_microphone", ["unmute my mic"] = "mute_or_unmute_microphone", ["mute the mic"] = "mute_or_unmute_microphone", ["mute mic"] = "mute_or_unmute_microphone", ["unmute mic"] = "mute_or_unmute_microphone", ["اكتم المايك"] = "mute_or_unmute_microphone", ["افتح المايك"] = "mute_or_unmute_microphone",
        ["take a screenshot"] = "screenshot", ["screenshot"] = "screenshot", ["صور الشاشه"] = "screenshot", ["open downloads"] = "downloads_folder", ["open my downloads"] = "downloads_folder", ["open the downloads folder"] = "downloads_folder", ["افتح التنزيلات"] = "downloads_folder",
        ["open task manager"] = "task_manager", ["open windows settings"] = "windows_settings", ["open sound settings"] = "sound_settings", ["open bluetooth settings"] = "bluetooth_settings",
        ["sleep"] = "sleep_now", ["put the pc to sleep"] = "sleep_now", ["restart the pc"] = "restart_now", ["restart my pc"] = "restart_now", ["shut down the pc"] = "shut_down_now", ["shut down my pc"] = "shut_down_now", ["اطفي الكمبيوتر"] = "shut_down_now", ["empty the recycle bin"] = "empty_recycle_bin",
    };

    /// More that Grim understands by itself. Used when the AI is off, since the AI knows better which of two things is meant.
    public static (string Tool, JsonObject Args)? More(string question)
    {
        var q = Plain(question);
        if (Small.TryGetValue(q, out var does)) return ("pc_action", new() { ["action"] = does });
        if (Awake().Match(q) is { Success: true } a && int.Parse(a.Groups["n"].Value is { Length: > 0 } n ? n : "1") * (a.Groups["h"].Success ? 60 : 1) is > 0 and <= 1440 and var minutes) return ("keep_awake", new() { ["minutes"] = minutes });
        if (Page().Match(q) is { Success: true } p && AskTools.Pages.Contains(p.Groups[1].Value)) return ("open_grim_page", new() { ["page"] = p.Groups[1].Value });
        if (Keep().Match(question.Trim()) is { Success: true } k) return ("remember", new() { ["fact"] = k.Groups[1].Value });
        if (FindFile().Match(q) is { Success: true } f) return ("find_files", new() { ["words"] = f.Groups["x"].Value });
        if (Playlist().Match(q) is { Success: true } l) return ("music", new() { ["do"] = "play_playlist", ["name"] = l.Groups["x"].Value });
        return Play().Match(q) is { Success: true } s && s.Groups["x"].Value is not ("my music" or "music" or "it" or "that") ? ("music", new() { ["do"] = "play_song", ["name"] = s.Groups["x"].Value }) : null;
    }
    [GeneratedRegex(@"^(?:keep (?:the |my )?(?:pc|computer) awake|خلي الكمبيوتر شغال)(?: for| لمده)? (?:an? |(?<n>\d{1,4}) )?(?:(?<h>hours?|ساعه|ساعات)|minutes?|دقيقه|دقايق|دقائق)$")] private static partial Regex Awake();
    [GeneratedRegex(@"^open (?:the |grim['’]?s? )?(\w+)(?: page)?$")] private static partial Regex Page();
    [GeneratedRegex(@"^(?:please )?(?:remember that|remember|تذكر (?:أن|ان|إن)|تذكر) (.+)$", RegexOptions.IgnoreCase)] private static partial Regex Keep();
    [GeneratedRegex(@"^(?:(?:find|search for|look for) (?:the |my |a )?(?:files? (?:named |called )?(?<x>[^,]{2,60})|(?<x>[^,]{2,60}?) (?:files?|pdf|document))|(?:ابحث عن|دور|دور علي|دور لي) ملف (?<x>[^،]{2,60}))$")] private static partial Regex FindFile();
    [GeneratedRegex(@"^(?:play (?:my |the )?(?!my |the )(?<x>[^,]{1,50}?) playlist|شغل (?:لي )?(?:قائمه|بلاي ليست|بلايليست) (?<x>[^،]{1,50}))$")] private static partial Regex Playlist();
    [GeneratedRegex(@"^(?:play(?: the song)?|شغل(?: لي)?(?: اغنيه)?) (?!.*\b(?:and|then)\b)(?<x>[^,،]{2,60})$")] private static partial Regex Play();

    private static readonly string[] Firsts = ["first", "second", "third", "fourth", "fifth"], Awwal = ["الاول", "الثاني", "الثالث", "الرابع", "الخامس"];

    /// Which file of a list "open the second one" means.
    public static int? Nth(string question)
    {
        if (Which().Match(Plain(question)) is not { Success: true } m) return null;
        if (m.Groups["d"].Value is { Length: > 0 } d) return int.Parse(d);
        var word = m.Groups["w"].Value;
        return Math.Max(Array.IndexOf(Firsts, word), Array.IndexOf(Awwal, word)) + 1;
    }
    [GeneratedRegex(@"^(?:open|افتح) (?:(?:the |file )?(?:(?<w>first|second|third|fourth|fifth)|(?:number |no\.? |# ?)?(?<d>[1-9]\d?))(?: one| file| pdf)?|(?:الملف |رقم |الملف رقم )?(?:(?<w>الاول|الثاني|الثالث|الرابع|الخامس)|(?<d>[1-9]\d?)))$")] private static partial Regex Which();

    /// Without what doesn't matter: capitals, please, the end of the sentence, and how Arabic letters are written.
    private static string Plain(string s)
    {
        s = Marks().Replace(s.Trim().ToLowerInvariant(), "");
        s = string.Concat(s.Select(c => c is 'أ' or 'إ' or 'آ' ? 'ا' : c is 'ة' ? 'ه' : c is 'ى' ? 'ي' : c is >= '٠' and <= '٩' ? (char)('0' + c - '٠') : c)).TrimEnd('.', '!', ' ');
        return Polite().Replace(Spaces().Replace(s, " "), "").Trim();
    }

    [GeneratedRegex(@"[\u064B-\u0652\u0640]")] private static partial Regex Marks();
    [GeneratedRegex(@"^(?:(?:tell me )?(?:what(?:['’]?s| is)? )?(?:the )?(?:(?:current |today['’]?s )?(?:date|day|year|(?<t>time))(?: is)?(?: it)?|(?<=(?:what['’]?s|what is) )today)(?: today| now| right now)?|(?<ar>(?:(?:كم|ما هو|ما هي|ما|ايش|وش|شنو|شو) )?(?:تاريخ اليوم|التاريخ(?: اليوم| الان| الحين)?|(?<t>الساعه(?: كم)?(?: الان| الحين)?)|اليوم(?: ايش| وش| شنو)|(?<=(?:ايش|وش|شنو|شو) )اليوم)|(?:اي|في اي) (?:يوم|سنه)(?: نحن| احنا)?(?: اليوم| الان| الحين)?))$")] private static partial Regex Today();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"^please |,? please$| لو سمحت$")] private static partial Regex Polite();
    [GeneratedRegex(@" (?:in|on|في)(?: the)? ?(party|playstation party|discord|البارتي|ديسكورد)$")] private static partial Regex Where();
    [GeneratedRegex(@"^(?:(?:set )?(?:the )?volume(?: to| at)?|(?:خلي |خل )?الصوت(?: علي)?) (\d{1,3}) ?%?$")] private static partial Regex Volume();
    [GeneratedRegex(@"^(?:(?:shut ?down|turn off|(?<re>restart))(?: (?:my|the) (?:pc|computer))? in (?:an?|(?<n>\d{1,3})) (?:(?<h>hours?)|minutes?)|(?:اطفي|طفي|(?<re>اعد تشغيل)) الكمبيوتر بعد (?:(?<n>\d{1,3}) )?(?:(?<h>ساعه|ساعات)|دقيقه|دقايق|دقائق))$")] private static partial Regex Off();
}
