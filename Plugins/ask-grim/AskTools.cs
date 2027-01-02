using System.Text.Json;
using System.Text.Json.Nodes;

namespace Drop;

/// Something Ask Grim can do. The AI only chooses one and fills it in; Grim checks that and does the work.
public sealed record AskTool(string Name, string About, string Parameters)
{
    /// Changes something, unlike looking something up.
    public bool Acts { get; init; }
    /// Has to be allowed with a click first: what it does can't be taken back, or opens the PC to others.
    public Func<JsonObject, bool> Asks { get; init; } = _ => false;
    /// What it is about to do, in plain words.
    public Func<JsonObject, string> Says { get; init; } = _ => "Working";
    public bool Web { get; init; }
    /// The other app on this PC that does it (AskApps.cs). Null when Grim does.
    public string? App { get; init; }
}

/// What a tool came back with: the words for the AI, and the links the person can press.
public sealed record AskResult(string Text, bool Failed = false, IReadOnlyList<AskLink>? Links = null, string? Note = null)
{
    public static AskResult Wrong(string text) => new(text, true);
    /// Has words in it that somebody else wrote, such as the text in a video: nothing is done after it without a click.
    public bool Outside { get; init; }
}
public sealed record AskLink(string Title, string Url);

/// The list of what Ask Grim can do. Few tools with short, plain descriptions: a small model chooses better between those.
public static class AskTools
{
    /// The small things, by the name the AI uses: Spotlight's command (Spotlight.cs), what it is, and whether it asks first.
    public static readonly IReadOnlyDictionary<string, (string Command, string Says, bool Asks)> Actions = new Dictionary<string, (string, string, bool)>
    {
        ["mute_or_unmute_microphone"] = ("grim.mic", "Switch the microphone on or off", false),
        ["screenshot"] = ("grim.shotAll", "Take a screenshot of the whole screen", false),
        ["screenshot_of_an_area"] = ("grim.shot", "Take a screenshot of an area", false),
        ["start_or_stop_recording_the_screen"] = ("grim.record", "Start or stop recording the screen", false),
        ["copy_text_from_the_screen"] = ("grim.grab", "Copy text from the screen", false),
        ["translate_the_screen"] = ("grim.translate", "Translate text on the screen", false),
        ["read_qr_code"] = ("grim.code", "Read a QR code on the screen", false),
        ["display_night"] = ("grim.night", "Dim the screens for the night", false),
        ["display_day"] = ("grim.day", "Brighten the screens for the day", false),
        ["display_game"] = ("grim.game", "Set the screens for gaming", false),
        ["choose_files_to_send"] = ("grim.send", "Choose files to send to a device", false),
        ["lock_vault"] = ("grim.vaultLock", "Lock the vault", false),
        ["lock_pc"] = ("win.lock", "Lock the PC", false),
        ["task_manager"] = ("win.taskmgr", "Open Task Manager", false),
        ["windows_settings"] = ("win.settings", "Open Windows Settings", false),
        ["sound_settings"] = ("win.sound", "Open the sound settings", false),
        ["bluetooth_settings"] = ("win.bluetooth", "Open the Bluetooth settings", false),
        ["downloads_folder"] = ("win.downloads", "Open the Downloads folder", false),
        ["remote_control_on_or_off"] = ("grim.remote", "Turn remote control of this PC on or off", true),
        ["sleep_now"] = ("win.sleep", "Put the PC to sleep now", true),
        ["restart_now"] = ("win.restart", "Restart the PC now", true),
        ["shut_down_now"] = ("win.shutdown", "Shut the PC down now", true),
        ["empty_recycle_bin"] = ("win.recycle", "Empty the Recycle Bin", true),
    };

    public static readonly string[] Pages = ["home", "send", "files", "clipboard", "games", "boost", "maint", "git", "music", "countdowns", "shortcuts", "apps", "internet", "convert", "capture", "translate", "remote", "vault", "settings"];

    public static readonly IReadOnlyList<AskTool> All =
    [
        new("music", "Plays and controls music. Use it for every request about songs, playlists, pausing, skipping or volume. A lone \"skip\" or \"next\" is about the song. In Arabic, شغل قائمة means play_playlist.", Object("""
            "do": {"type": "string", "enum": ["play_song", "play_playlist", "pause", "resume", "next", "previous", "stop", "volume", "what_is_playing"]},
            "name": {"type": "string", "description": "The song or playlist, for play_song and play_playlist, exactly as the user said it"},
            "volume": {"type": "integer", "description": "0 to 100, for volume"},
            "place": {"type": "string", "enum": ["pc", "party", "discord"], "description": "Leave out unless the user names it: party is the PlayStation party"}
            """, "do"))
        {
            Acts = true,
            Says = a => T(a, "do") switch
            {
                "play_song" => $"Play “{T(a, "name")}”", "play_playlist" => $"Play the playlist “{T(a, "name")}”", "pause" => "Pause the music", "resume" => "Go on with the music",
                "next" => "Skip this song", "previous" => "Back to the song before", "stop" => "Stop the music", "volume" => $"Set the volume to {N(a, "volume")}%", _ => "See what is playing",
            } + (T(a, "place") switch { "party" => " in the party", "discord" => " in Discord", _ => "" }),
        },
        new("music_bot", "Turns the music bot of the PlayStation party or of Discord on or off.", Object("""
            "which": {"type": "string", "enum": ["party", "discord"]},
            "on": {"type": "boolean"}
            """, "which", "on"))
        { Acts = true, Asks = a => !B(a, "on"), Says = a => $"Turn the {(T(a, "which") == "discord" ? "Discord" : "party")} music bot {(B(a, "on") ? "on" : "off")}" },
        new("shutdown_timer", "The PC itself, never music: shuts down, restarts, sleeps or locks this PC later: after hours and minutes, or at a time. Also cancels that timer or tells how long is left.", Object("""
            "do": {"type": "string", "enum": ["start", "cancel", "status"]},
            "action": {"type": "string", "enum": ["shutdown", "restart", "sleep", "lock"]},
            "hours": {"type": "integer", "description": "1 for an hour and a half"},
            "minutes": {"type": "integer", "description": "What comes on top of the hours: 30 for an hour and a half"},
            "at": {"type": "string", "description": "A time as HH:mm in 24 hours, instead of hours and minutes"}
            """, "do"))
        { Acts = true, Asks = a => T(a, "do") == "start" && T(a, "action") != "lock", Says = TimerSays },
        new("countdown", "Adds an event with a date to the Countdowns page, or lists what is there.", Object("""
            "do": {"type": "string", "enum": ["add", "list"]},
            "title": {"type": "string"},
            "date": {"type": "string", "description": "yyyy-MM-dd or yyyy-MM-dd HH:mm"}
            """, "do"))
        { Acts = true, Says = a => T(a, "do") == "add" ? $"Add the countdown “{T(a, "title")}” for {T(a, "date")}" : "Look at the countdowns" },
        new("keep_awake", "Keeps this PC from sleeping for some minutes. 0 stops that.", Object("""
            "minutes": {"type": "integer"}
            """, "minutes"))
        { Acts = true, Says = a => N(a, "minutes") > 0 ? $"Keep the PC awake for {Length(N(a, "minutes"))}" : "Stop keeping the PC awake" },
        new("open_app", "Opens an app or a game that is installed on this PC.", Object("""
            "name": {"type": "string"}
            """, "name"))
        { Acts = true, Says = a => $"Open {T(a, "name")}" },
        new("find_files", "Finds files on this PC by words in their name, their kind and their age. Newest first.", Object("""
            "words": {"type": "string", "description": "Words in the file's name. Leave empty for any name"},
            "kind": {"type": "string", "enum": ["any", "document", "picture", "video", "audio", "archive", "app"], "description": "document for PDF, Word, Excel and text files"},
            "days": {"type": "integer", "description": "Only files from the last so many days"}
            """, "words"))
        { Says = a => T(a, "words") is { Length: > 0 } w ? $"Look for files named “{w}”" : "Look for files" },
        new("read_file", "Reads what is in a document on this PC: PDF, Word, Excel, PowerPoint or text. Use it to summarize a file or to answer from it.", Object("""
            "words": {"type": "string", "description": "Words in the file's name. Empty lets the user choose the file"},
            "type": {"type": "string", "enum": ["pdf", "docx", "xlsx", "pptx", "txt"]},
            "days": {"type": "integer", "description": "Only files from the last so many days"},
            "newest": {"type": "boolean", "description": "true for the newest file, when it has no name"}
            """, "words"))
        { Says = a => T(a, "words") is { Length: > 0 } w ? $"Read the file “{w}”" : B(a, "newest") || N(a, "days") > 0 ? "Read the newest file" : "Choose a file to read" },
        new("open_file", "Opens a file that find_files found, or the folder it is in.", Object("""
            "number": {"type": "integer", "description": "Its number in the list of find_files"},
            "folder": {"type": "boolean", "description": "true shows it in its folder instead"}
            """, "number"))
        { Acts = true, Says = a => B(a, "folder") ? $"Show file {N(a, "number")} in its folder" : $"Open file {N(a, "number")}" },
        new("open_grim_page", "Shows a page of the Grim app, only when the user wants to see that page. boost is Game Boost, maint is Maintenance, convert is the file converter.", Object($"""
            "page": {JsonEnum(Pages)}
            """, "page"))
        { Acts = true, Says = a => $"Open Grim's {T(a, "page")} page" },
        new("pc_action", "Does one small thing on this PC right now.", Object($"""
            "action": {JsonEnum(Actions.Keys)}
            """, "action"))
        { Acts = true, Asks = a => Actions.TryGetValue(T(a, "action"), out var x) && x.Asks, Says = a => Actions.TryGetValue(T(a, "action"), out var x) ? x.Says : "Do something" },
        new("pc_status", "How this PC is doing now: processor, memory, graphics card, free disk space and the apps that use the most memory. Use it when the PC is slow or hot.", Object("")) { Says = _ => "Look at how the PC is doing" },
        new("web_search", "Searches the internet. Use it for news, prices, versions, dates, people and anything that may have changed or that you aren't sure about.", Object("""
            "query": {"type": "string", "description": "A few search words, without private details"}
            """, "query"))
        { Web = true, Says = a => $"Search the internet for “{T(a, "query")}”" },
        new("search_site", "Searches inside one website that the user named, and reads the best article there.", Object("""
            "site": {"type": "string", "description": "The website, such as example.com"},
            "words": {"type": "string", "description": "What the article is about, in a few words and in the website's language. Empty for its newest article"}
            """, "site"))
        { Web = true, Says = a => T(a, "words") is { Length: > 0 } w ? $"Search {Site(AskChat.Addresses(T(a, "site")).FirstOrDefault() ?? T(a, "site"))} for “{w}”" : $"Look for the newest article on {Site(AskChat.Addresses(T(a, "site")).FirstOrDefault() ?? T(a, "site"))}" },
        new("read_page", "Reads a web page from the search results, or one the user gave.", Object("""
            "url": {"type": "string"}
            """, "url"))
        { Web = true, Says = a => $"Read {Site(T(a, "url"))}" },
        new("open_link", "Opens a web page in the user's browser, or a search there. You can do this: never tell the user to copy a link. Fill in page or search.", Object($$"""
            "page": {"type": "string", "description": "The address of a page from the search results or from the links of this talk, or its title"},
            "search": {"type": "string", "description": "Words to search for in the browser instead, with names written out"},
            "browser": {{JsonEnum(AskOpen.Browsers)}}
            """))
        { Acts = true, Says = a => (T(a, "search") is { Length: > 0 } w ? $"Search for “{w}”" : $"Open {(T(a, "title") is { Length: > 0 } t ? $"“{t}”" : T(a, "page") is { Length: > 0 } p ? p : "a page")}") + $" in {AskOpen.Shown(T(a, "browser"))}" },
        new("remember", "Keeps a lasting fact or wish about the user for next time. Use it only when the user asks to remember something or says how they always want it.", Object("""
            "fact": {"type": "string", "description": "One short sentence"}
            """, "fact"))
        { Acts = true, Says = a => $"Remember: {T(a, "fact")}" },
        new("forget", "Takes back a fact about the user that was remembered. Use it only when the user asks to forget something.", Object("""
            "fact": {"type": "string", "description": "The fact to forget, in a few words"}
            """, "fact"))
        { Acts = true, Says = a => $"Forget: {T(a, "fact")}" },
    ];

    public static AskTool? Find(string name) => All.FirstOrDefault(t => t.Name == name);

    /// What is wrong with how the AI filled it in, in words it can use to do better; null when it's right.
    public static string? Problem(AskTool tool, JsonObject args)
    {
        var shape = (JsonObject)JsonNode.Parse(tool.Parameters)!;
        var known = (JsonObject)shape["properties"]!;
        foreach (var key in args.Select(a => a.Key).ToList())
        {
            if (known[key] is not JsonObject rule) { args.Remove(key); continue; }          // made up: it changes nothing
            var value = args[key];
            switch (rule["type"]!.GetValue<string>())
            {
                case "integer":
                    if (value is JsonValue n && n.GetValueKind() == JsonValueKind.Number && n.TryGetValue<double>(out var d) && Math.Abs(d) < 1e6) args[key] = (int)Math.Round(d);
                    else if (value is JsonValue s && s.GetValueKind() == JsonValueKind.String && int.TryParse(s.ToString(), out var i)) args[key] = i;
                    else if (value is null) args.Remove(key);
                    else return $"{key} must be a whole number.";
                    break;
                case "number":
                    if (value is JsonValue x && x.GetValueKind() == JsonValueKind.Number) break;
                    if (value is null) args.Remove(key);
                    else if (double.TryParse(value.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var f) && double.IsFinite(f)) args[key] = f;
                    else return $"{key} must be a number.";
                    break;
                case "boolean":
                    if (value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False) break;
                    if (bool.TryParse(value?.ToString(), out var b)) args[key] = b;
                    else return $"{key} must be true or false.";
                    break;
                default:
                    if (value is null) { args.Remove(key); break; }
                    var text = value.ToString().Trim();
                    args[key] = text;
                    if (rule["enum"] is JsonArray choices && choices.All(c => c!.GetValue<string>() != text))
                    {
                        if (text == "") { args.Remove(key); break; }
                        return $"{key} must be one of: {string.Join(", ", choices.Select(c => c!.GetValue<string>()))}.";
                    }
                    break;
            }
        }
        foreach (var need in shape["required"] as JsonArray ?? [])
            if (args[need!.GetValue<string>()] is null) return $"{need} is missing.";
        string? Empty(string key) => T(args, key) == "" ? $"{key} is missing." : null;
        return tool.Name switch
        {
            "music" when T(args, "do") is "play_song" or "play_playlist" => Empty("name"),
            "music" when T(args, "do") == "volume" => args["volume"] is null ? "volume is missing." : N(args, "volume") is < 0 or > 100 ? "volume must be 0 to 100." : null,
            "shutdown_timer" when T(args, "do") == "start" => Empty("action") ?? (T(args, "at") == "" && N(args, "hours") <= 0 && N(args, "minutes") <= 0 ? "Say when: hours and minutes, or at." : T(args, "at") == "" && N(args, "hours") > 0 && N(args, "minutes") > 59 ? "minutes come on top of the hours, so with hours they must be under 60." : null),
            "countdown" when T(args, "do") == "add" => Empty("title") ?? Empty("date"),
            "keep_awake" => N(args, "minutes") is < 0 or > 1440 ? "minutes must be 0 to 1440." : null,
            "open_app" => Empty("name"),
            "open_link" => T(args, "page") == "" && T(args, "search") == "" ? "page or search is missing." : null,
            "open_file" => N(args, "number") < 1 ? "The first file is number 1." : null,
            "web_search" => Empty("query"),
            "read_page" => Empty("url"),
            "search_site" => Empty("site"),
            "remember" or "forget" => Empty("fact"),
            _ => null,
        };
    }

    /// As the AI's server wants them.
    public static JsonArray ToJson(IEnumerable<AskTool> tools) => new([.. tools.Select(t => (JsonNode)new JsonObject
    {
        ["type"] = "function",
        ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.About, ["parameters"] = JsonNode.Parse(t.Parameters) },
    })]);

    public static string T(JsonObject a, string key) => a[key] is JsonValue v ? v.ToString() : "";
    public static int N(JsonObject a, string key) => a[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
    public static bool B(JsonObject a, string key) => a[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// Hours and minutes of a timer, where 90 minutes is as good as 1 hour 30.
    public static (int Hours, int Minutes) Time(JsonObject a)
    {
        var all = Math.Max(0, N(a, "hours")) * 60 + Math.Max(0, N(a, "minutes"));
        return (all / 60, all % 60);
    }

    public static string Length(int minutes)
    {
        string Some(int n, string one) => $"{n} {one}{(n == 1 ? "" : "s")}";
        return minutes < 60 ? Some(minutes, "minute") : minutes % 60 == 0 ? Some(minutes / 60, "hour") : $"{Some(minutes / 60, "hour")} {Some(minutes % 60, "minute")}";
    }

    private static string TimerSays(JsonObject a)
    {
        if (T(a, "do") == "cancel") return "Cancel the shutdown timer";
        if (T(a, "do") != "start") return "Look at the shutdown timer";
        var (h, m) = Time(a);
        var what = T(a, "action") switch { "restart" => "Restart the PC", "sleep" => "Put the PC to sleep", "lock" => "Lock the PC", _ => "Shut the PC down" };
        return $"{what} {(T(a, "at") is { Length: > 0 } at ? $"at {at}" : $"in {Length(h * 60 + m)}")}";
    }

    private static string Site(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
    private static string Object(string properties, params string[] required) =>
        $$"""{"type": "object", "properties": { {{properties}} }, "required": [{{string.Join(", ", required.Select(r => $"\"{r}\""))}}]}""";
    private static string JsonEnum(IEnumerable<string> names) => $$"""{"type": "string", "enum": [{{string.Join(", ", names.Select(n => $"\"{n}\""))}}]}""";
}
