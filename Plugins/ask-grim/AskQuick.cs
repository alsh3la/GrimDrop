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

    /// Without what doesn't matter: capitals, please, the end of the sentence, and how Arabic letters are written.
    private static string Plain(string s)
    {
        s = Marks().Replace(s.Trim().ToLowerInvariant(), "");
        s = string.Concat(s.Select(c => c is 'أ' or 'إ' or 'آ' ? 'ا' : c is 'ة' ? 'ه' : c is 'ى' ? 'ي' : c is >= '٠' and <= '٩' ? (char)('0' + c - '٠') : c)).TrimEnd('.', '!', ' ');
        return Polite().Replace(Spaces().Replace(s, " "), "").Trim();
    }

    [GeneratedRegex(@"[\u064B-\u0652\u0640]")] private static partial Regex Marks();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"^please |,? please$| لو سمحت$")] private static partial Regex Polite();
    [GeneratedRegex(@" (?:in|on|في)(?: the)? ?(party|playstation party|discord|البارتي|ديسكورد)$")] private static partial Regex Where();
    [GeneratedRegex(@"^(?:(?:set )?(?:the )?volume(?: to| at)?|(?:خلي |خل )?الصوت(?: علي)?) (\d{1,3}) ?%?$")] private static partial Regex Volume();
    [GeneratedRegex(@"^(?:(?:shut ?down|turn off|(?<re>restart))(?: (?:my|the) (?:pc|computer))? in (?:an?|(?<n>\d{1,3})) (?:(?<h>hours?)|minutes?)|(?:اطفي|طفي|(?<re>اعد تشغيل)) الكمبيوتر بعد (?:(?<n>\d{1,3}) )?(?:(?<h>ساعه|ساعات)|دقيقه|دقايق|دقائق))$")] private static partial Regex Off();
}
