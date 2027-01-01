using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Drop;

/// Settings › Backup: Grim's settings in one file (.grimbackup, plain JSON), to bring back here or on another PC.
/// Nothing secret goes in: not this PC's key, the paired devices, the bots' tokens or links. They stay as they are when restoring.
/// Restoring takes two steps, because a running Grim would write its own settings over the restored ones: Stage() keeps the file
/// for the next start, and ApplyPending() puts it in place before anything reads its settings.
public static partial class SetupBackup
{
    public const string Extension = ".grimbackup";
    private const string Format = "grim-setup";
    private const int FormatVersion = 1;
    public const long MaxBytes = 100_000_000;
    private const long MaxPicture = 50_000_000;
    /// Pictures of your own for games, all together. With the profile picture and base64 this still fits in MaxBytes.
    private const long MaxArtwork = 20_000_000;
    private const string PendingFile = "restore-pending.json", PageFile = "restore-page.json";

    /// The settings files that go in, and the parts of each that belong to this PC: never saved, never changed by restoring.
    /// Only files named here are ever written, whatever a backup contains.
    private static readonly Dictionary<string, string[]> Files = new()
    {
        ["settings.json"] = ["Onboarded"],
        ["addons.json"] = [],
        ["apps.json"] = [],
        ["artwork.json"] = ["Found", "Looked", "Software", "Fixed"],
        ["capture.json"] = [],
        ["converter.json"] = ["Folder"],
        ["countdowns.json"] = ["peers", "checked"],
        ["displays.json"] = ["Software"],
        ["downloads.json"] = ["On", "Since", "Sorted"],       // each PC is turned on by itself: it moves files
        ["drive.json"] = ["SaveTo", "Space"],                 // where and how much depends on the PC's disk
        ["files.json"] = ["ReadIn"],
        ["gameboost-settings.json"] = ["SavedPowerPlan", "SavedCoresPlan", "SavedMinCores", "AfterMax"],
        ["gamedetails.json"] = [],
        ["games.json"] = ["Played"],
        ["git.json"] = [],
        ["maintenance.json"] = ["LastRun", "LastRestorePoint", "FreedTotal"],
        ["mic.json"] = [],
        ["musicbot-settings.json"] = [],
        ["party-options.json"] = [],
        ["phone-speaker.json"] = ["LastDevice"],
        ["powertimer.json"] = [],
        ["remote.json"] = ["WithGrim", "Wifi", "Port"],       // each PC is opened by itself
        ["shelf.json"] = ["Items"],
        ["shortcuts.json"] = [],
        ["spotlight.json"] = ["Usage"],
        ["textgrab.json"] = [],
        ["translate.json"] = [],
        ["update.json"] = ["Skipped", "Notified", "Ready", "Installed"],
        ["vault.json"] = ["Folder", "SecondCopy", "Copied", "Checked"],      // only its options: the files and keys stay on the PC
        ["wishlist.json"] = ["Looked"],
        ["DiscordMusic/settings.json"] = ["On", "Updated", "Parts"],
    };

    private static readonly string[] Pictures = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".heic"];

    // MARK: Saving

    /// `page` is what the page remembers by itself (localStorage), such as the collapsed sidebar.
    public static JsonObject Make(string data, string home, string pc, bool startWithWindows, JsonObject? page)
    {
        var files = new JsonObject();
        foreach (var (name, local) in Files)
            if (ReadObject(Path.Combine(data, name)) is { } content)
            {
                foreach (var key in local) content.Remove(key);
                files[name] = content;
            }
        var backup = new JsonObject
        {
            ["format"] = Format,
            ["version"] = FormatVersion,
            ["grim"] = Log.Version,
            ["made"] = DateTimeOffset.Now.ToString("O"),
            ["pc"] = pc,
            ["home"] = home,
            ["startWithWindows"] = startWithWindows,
            ["files"] = files,
            ["page"] = Strings(page),
        };
        var avatar = Path.Combine(data, "Avatar");
        if (Directory.Exists(avatar) && Directory.EnumerateFiles(avatar).FirstOrDefault() is { } picture
            && Pictures.Contains(Path.GetExtension(picture).ToLowerInvariant()) && new FileInfo(picture).Length <= MaxPicture)
            backup["picture"] = new JsonObject
            {
                ["type"] = Path.GetExtension(picture).ToLowerInvariant(),
                ["data"] = Convert.ToBase64String(File.ReadAllBytes(picture)),
            };
        if (KeptByAddOns(data) is { Count: > 0 } kept) backup["addOns"] = kept;
        if (files["artwork.json"] is JsonObject artwork) backup["artwork"] = OwnArtwork(artwork, Path.Combine(data, "Artwork"));
        return backup;
    }

    /// What the add-ons want to keep: the small text files in the "keep" folder of each.
    private static JsonObject KeptByAddOns(string data)
    {
        var all = new JsonObject();
        var root = Path.Combine(data, "Plugins", "Data");
        long total = 0;
        if (Directory.Exists(root))
            foreach (var file in new DirectoryInfo(root).EnumerateDirectories().Select(d => new DirectoryInfo(Path.Combine(d.FullName, "keep"))).Where(d => d.Exists)
                         .SelectMany(d => d.EnumerateFiles("*", SearchOption.AllDirectories)).OrderBy(f => f.FullName, StringComparer.Ordinal))
            {
                var name = Path.GetRelativePath(root, file.FullName).Replace('\\', '/');
                if (!AddOnFile().IsMatch(name) || file.Length > MaxKept || (total += file.Length) > 20 * MaxKept) continue;
                all[name] = File.ReadAllText(file.FullName);
            }
        return all;
    }

    /// The only names a backup may write for add-ons.
    [GeneratedRegex(@"^[a-z][a-z0-9-]{1,39}/keep/([\p{L}\p{N}][\p{L}\p{N} _-]{0,59}/){0,2}[\p{L}\p{N}][\p{L}\p{N} _-]{0,59}\.(md|json|txt)\z")]
    private static partial Regex AddOnFile();
    private const int MaxKept = 200_000;

    /// The game pictures that came from this PC. Those from the internet are fetched again by their address.
    private static JsonObject OwnArtwork(JsonObject artwork, string folder)
    {
        var pictures = new JsonObject();
        long total = 0;
        foreach (var (_, kinds) in artwork["Picks"] as JsonObject ?? [])
            foreach (var (_, art) in kinds as JsonObject ?? [])
            {
                if (art is not JsonObject a || Text(a, "Url") is not null || Text(a, "File") is not { } file || !ArtworkFile().IsMatch(file)) continue;
                var info = new FileInfo(Path.Combine(folder, file));
                if (!info.Exists || total + info.Length > MaxArtwork) continue;
                total += info.Length;
                pictures[file] = Convert.ToBase64String(File.ReadAllBytes(info.FullName));
            }
        return pictures;
    }

    /// The only names a backup may write in the Artwork folder.
    [GeneratedRegex(@"^[0-9a-f]{16}/(cover|banner|background|logo)-p-[0-9a-f]{16}\.(jpg|png|webp)\z")]
    private static partial Regex ArtworkFile();

    /// What the page remembers only because of where someone last was. It goes along, but isn't a change worth syncing.
    private static readonly string[] Passing = ["fl-last", "fl-second", "fl-tree", "gameInfoOpen"];

    /// The same for two backups with the same setup, whichever PC, user folder or moment they're from.
    public static string Fingerprint(JsonObject backup)
    {
        var home = Text(backup, "home");
        var page = (JsonObject?)backup["page"]?.DeepClone() ?? [];
        foreach (var key in Passing) page.Remove(key);
        var same = new JsonObject
        {
            ["files"] = Move(backup["files"], home, "~"),
            ["page"] = Move(page, home, "~"),
            ["picture"] = backup["picture"]?.DeepClone(),
            ["artwork"] = backup["artwork"]?.DeepClone(),
            ["addOns"] = backup["addOns"]?.DeepClone(),
            ["startWithWindows"] = backup["startWithWindows"]?.DeepClone(),
        };
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Sorted(same)!.ToJsonString())));
    }

    /// What a person calls each part of the setup, to say what changed. What isn't here is one of the "Settings".
    private static readonly Dictionary<string, string> PartNames = new()
    {
        ["settings.json/Theme"] = "Look", ["settings.json/Accent"] = "Look", ["page/theme"] = "Look", ["page/accent"] = "Look",
        ["settings.json/Sidebar"] = "Sidebar", ["page/navLayout"] = "Sidebar", ["page/sidebar"] = "Sidebar",
        ["settings.json/Home"] = "Home", ["page/homeLayout"] = "Home", ["page/mu-lists"] = "Music playlists", ["page/mu-place"] = "Music playlists", ["page/mu-lyrics"] = "Lyrics",
        ["shortcuts.json"] = "Text shortcuts", ["apps.json"] = "App categories", ["countdowns.json"] = "Countdowns", ["converter.json"] = "Converter",
        ["games.json"] = "Games", ["gamedetails.json"] = "Games", ["wishlist.json"] = "Game wishlist", ["page/gamesLook"] = "Games", ["page/wishSort"] = "Game wishlist", ["artwork.json"] = "Game artwork", ["artwork"] = "Game artwork", ["gameboost-settings.json"] = "Game Boost",
        ["files.json"] = "Files", ["downloads.json"] = "Sorting Downloads", ["drive.json"] = "Google Drive songs", ["git.json"] = "Git", ["maintenance.json"] = "Maintenance", ["spotlight.json"] = "Spotlight", ["shelf.json"] = "Shelf",
        ["displays.json"] = "Displays", ["capture.json"] = "Screenshots and recordings", ["remote.json"] = "Remote control", ["vault.json"] = "Vault options", ["powertimer.json"] = "Shutdown timer", ["mic.json"] = "Microphone", ["textgrab.json"] = "Copy text from the screen", ["phone-speaker.json"] = "iPhone audio",
        ["translate.json"] = "Translate", ["addons.json"] = "Add-ons", ["addOns"] = "Add-ons",
        ["musicbot-settings.json"] = "Music Bot", ["DiscordMusic/settings.json"] = "Discord Bot", ["picture"] = "Account picture", ["settings.json/Name"] = "Your name",
    };

    public const string CountdownPart = "Countdowns";

    /// Everything in a backup, one by one, with the part it belongs to. Its place is a file, a setting in settings.json, something the page remembers, or the rest.
    private static IEnumerable<(string Part, string Item, JsonNode? Value)> Items(JsonObject backup)
    {
        foreach (var (file, content) in backup["files"] as JsonObject ?? [])
            if (file == "settings.json")
                foreach (var (key, value) in content as JsonObject ?? []) yield return (PartNames.GetValueOrDefault($"{file}/{key}", "Settings"), $"{file}/{key}", value);
            else yield return (PartNames.GetValueOrDefault(file, "Settings"), file, content);
        foreach (var (key, value) in backup["page"] as JsonObject ?? [])
            if (!Passing.Contains(key)) yield return (PartNames.GetValueOrDefault($"page/{key}", key.StartsWith("fl-") ? "Files" : "Settings"), $"page/{key}", value);
        foreach (var item in new[] { "picture", "artwork", "addOns", "startWithWindows" })
            if (backup[item] is { } value) yield return (PartNames.GetValueOrDefault(item, "Settings"), item, value);
    }

    /// The object an item is in, and its name there.
    private static (JsonObject In, string Key) Place(JsonObject backup, string item)
    {
        JsonObject Inside(JsonObject of, string name) => of[name] as JsonObject ?? (JsonObject)(of[name] = new JsonObject())!;
        if (item is "picture" or "artwork" or "addOns" or "startWithWindows") return (backup, item);
        if (item.StartsWith("page/")) return (Inside(backup, "page"), item[5..]);
        if (item.StartsWith("settings.json/")) return (Inside(Inside(backup, "files"), "settings.json"), item[14..]);
        return (Inside(backup, "files"), item);
    }

    /// A short fingerprint for each part: two setups differ in the parts where these do.
    public static Dictionary<string, string> Parts(JsonObject backup)
    {
        var home = Text(backup, "home");
        return Items(backup).GroupBy(i => i.Part).ToDictionary(part => part.Key, part =>
        {
            var all = new JsonObject(part.Select(i => KeyValuePair.Create(i.Item, Move(i.Value, home, "~"))));
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Sorted(all)!.ToJsonString())))[..12];
        });
    }

    /// This PC's setup with some parts from another one. With `both`, countdowns are put together one by one instead: the last edit wins, and deletions count.
    public static JsonObject Combine(JsonObject mine, JsonObject other, IReadOnlyCollection<string> parts, bool both)
    {
        var next = (JsonObject)mine.DeepClone();
        foreach (var (part, item, _) in Items(mine))
            if (parts.Contains(part) && !(both && part == CountdownPart)) { var (from, key) = Place(next, item); from.Remove(key); }
        foreach (var (part, item, value) in Items(other))
            if (parts.Contains(part) && !(both && part == CountdownPart)) { var (to, key) = Place(next, item); to[key] = Move(value, Text(other, "home"), Text(mine, "home") ?? ""); }
        if (both)
        {
            var (a, b) = (mine["files"]?["countdowns.json"] as JsonObject, other["files"]?["countdowns.json"] as JsonObject);
            var merged = CountdownMerge.Merge(CountdownMerge.List.Parse(a?.ToJsonString()), CountdownMerge.List.Parse(b?.ToJsonString()));
            var list = merged.ToJson(merged.Events.OrderBy(CountdownMerge.Id, StringComparer.Ordinal));        // the same on whichever PC
            list["alerts"] = (a is null ? null : Flag(a, "alerts")) ?? (b is null ? null : Flag(b, "alerts")) ?? true;
            ((JsonObject)next["files"]!)["countdowns.json"] = list;
        }
        return next;
    }

    /// Only these parts of a combined setup, to put in place as they are. The rest of this PC's settings isn't touched.
    public static JsonObject Only(JsonObject combined, IReadOnlyCollection<string> parts)
    {
        var some = new JsonObject { ["exact"] = true, ["files"] = new JsonObject(), ["page"] = new JsonObject() };
        foreach (var key in new[] { "format", "version", "grim", "made", "pc", "home" }) some[key] = combined[key]?.DeepClone();
        foreach (var (part, item, value) in Items(combined))
            if (parts.Contains(part)) { var (to, key) = Place(some, item); to[key] = value?.DeepClone(); }
        if (parts.Contains(PartNames["picture"]) && some["picture"] is null) some["picture"] = null;      // it was taken away there
        return some;
    }

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Sorted)]),
        _ => node?.DeepClone(),
    };

    // MARK: Restoring

    /// Reads and checks a backup. The message of what it throws is for the page.
    public static JsonObject Read(string path)
    {
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("This file is too big to be a Grim backup.");
        return Parse(File.ReadAllText(path));
    }

    public static JsonObject Parse(string text)
    {
        JsonObject? root = null;
        try
        {
            root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject;
        }
        catch (JsonException ex) { Log.Quiet(ex); }
        if (root is null || Text(root, "format") != Format || root["files"] is not JsonObject)
            throw new InvalidDataException("This isn't a Grim backup, or the file is damaged.");
        if (root["version"] is not JsonValue v || !v.TryGetValue<int>(out var version) || version > FormatVersion)
            throw new InvalidDataException("This backup was made by a newer Grim. Update Grim, then restore it.");
        return root;
    }

    public static string? Text(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static bool? Flag(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    /// Keeps the backup for the next start of Grim.
    public static void Stage(JsonObject backup, string data) => Write(Path.Combine(data, PendingFile), backup.ToJsonString());

    /// Why the last ApplyPending() failed, for the window.
    public static string? Error { get; private set; }

    /// At start, before any settings are read. True when a setup was restored. It's tried once: a backup that fails can't keep Grim from starting.
    public static bool ApplyPending(string data, string home)
    {
        var pending = Path.Combine(data, PendingFile);
        if (!File.Exists(pending)) return false;
        try
        {
            var backup = Read(pending);
            File.Delete(pending);
            Apply(backup, data, home);
            Log.Info("backup", "Setup restored");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("backup", "The setup couldn't be restored", ex);
            Error = $"The setup couldn't be restored: {ex.Message}";
            try { File.Delete(pending); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
            return false;
        }
    }

    private static void Apply(JsonObject backup, string data, string home)
    {
        var saved = (JsonObject)backup["files"]!;
        var from = Text(backup, "home");
        var write = new List<(string Path, string Text)>();     // everything is worked out first, so a bad part changes nothing
        foreach (var (name, local) in Files)
        {
            if (saved[name] is not JsonObject content) continue;
            var path = Path.Combine(data, name);
            var mine = ReadObject(path);
            // A backup never takes countdowns away. A combined setup (Combine) already has them right.
            var next = name == "countdowns.json" && Flag(backup, "exact") != true ? Countdowns(content, mine) : (JsonObject)Move(content, from, home)!;
            foreach (var key in local) next.Remove(key);
            foreach (var (key, value) in mine ?? [])           // this PC's own, and settings newer than the backup
                if (!next.ContainsKey(key)) next[key] = value?.DeepClone();
            write.Add((path, next.ToJsonString()));
        }
        foreach (var (file, value) in backup["addOns"] as JsonObject ?? [])
            if (AddOnFile().IsMatch(file) && value is JsonValue v && v.TryGetValue<string>(out var kept) && kept.Length <= MaxKept) write.Add((Path.Combine(data, "Plugins", "Data", file), kept));
        write.Add((Path.Combine(data, PageFile), Strings(backup["page"] as JsonObject).ToJsonString()));

        byte[]? picture = null;
        var type = "";
        if (backup["picture"] is JsonObject p && Text(p, "type") is { } ext && Pictures.Contains(ext) && Text(p, "data") is { } base64)
            (picture, type) = (Convert.FromBase64String(base64), ext);

        var artwork = new List<(string Path, byte[] Data)>();
        foreach (var (file, value) in backup["artwork"] as JsonObject ?? [])
            if (ArtworkFile().IsMatch(file) && value is JsonValue v && v.TryGetValue<string>(out var art))
                artwork.Add((Path.Combine(data, "Artwork", file), Convert.FromBase64String(art)));

        foreach (var (path, text) in write) Write(path, text);
        foreach (var (path, bytes) in artwork)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }
        var avatar = Path.Combine(data, "Avatar");
        if (picture is null)
        {
            if (backup.ContainsKey("picture") && backup["picture"] is null && Directory.Exists(avatar)) Directory.Delete(avatar, recursive: true);
            return;
        }
        Directory.CreateDirectory(avatar);
        foreach (var old in Directory.EnumerateFiles(avatar)) File.Delete(old);
        File.WriteAllBytes(Path.Combine(avatar, "avatar" + type), picture);
    }

    /// Countdowns come back without losing any: ones added since stay, deleted ones return, and of two versions the newer stays.
    private static JsonObject Countdowns(JsonObject saved, JsonObject? mine)
    {
        var now = CountdownMerge.ToStamp(DateTimeOffset.UtcNow);
        var current = CountdownMerge.List.Parse(mine?.ToJsonString());
        var old = CountdownMerge.List.Parse(saved.ToJsonString());
        old.Deleted.Clear();
        foreach (var e in old.Events)
            if (current.Deleted.Remove(CountdownMerge.Id(e)!)) e["modifiedAt"] = now;      // newer than the deletion an iPhone remembers
        var next = CountdownMerge.Merge(current, old).ToJson();
        next["alerts"] = Flag(saved, "alerts") ?? true;
        return next;
    }

    /// What the page should remember, once after a restore.
    public static JsonObject? TakePage(string data)
    {
        var path = Path.Combine(data, PageFile);
        if (!File.Exists(path)) return null;
        var page = ReadObject(path) ?? [];
        try { File.Delete(path); }
        catch (Exception ex) { Log.Quiet(ex); return null; }      // it would be sent again after every reload
        return page;
    }

    // MARK: Helpers

    /// Paths in the user folder of the PC the backup is from (C:\Users\old\…) point to this PC's (C:\Users\new\…).
    private static JsonNode? Move(JsonNode? node, string? from, string to)
    {
        switch (node)
        {
            case JsonObject o:
                var moved = new JsonObject();
                foreach (var (key, value) in o) moved[key] = Move(value, from, to);
                return moved;
            case JsonArray a:
                return new JsonArray([.. a.Select(n => Move(n, from, to))]);
            case JsonValue v when from is { Length: > 3 } && v.TryGetValue<string>(out var text):
                // Spotlight's pins have the path after "file:", "path:" or "app:".
                var at = text.StartsWith("file:") || text.StartsWith("path:") ? 5 : text.StartsWith("app:") ? 4 : 0;
                var end = at + from.Length;
                if (string.Compare(text, at, from, 0, from.Length, StringComparison.OrdinalIgnoreCase) != 0
                    || (text.Length > end && text[end] is not ('\\' or '/'))) return text;
                var lower = text[at..end] == from.ToLowerInvariant();                    // Game Boost's app ids are lower case
                return text[..at] + (lower ? to.ToLowerInvariant() : to) + text[end..];
            default:
                return node?.DeepClone();
        }
    }

    private static JsonObject Strings(JsonObject? from)
    {
        var strings = new JsonObject();
        foreach (var (key, value) in from ?? [])
            if (value is JsonValue v && v.TryGetValue<string>(out var s)) strings[key] = s;
        return strings;
    }

    private static JsonObject? ReadObject(string path)
    {
        try { return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null; }
        catch (Exception ex) { Log.Quiet(ex); return null; }
    }

    /// Written next to it and swapped in, so a crash can't leave half a file.
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
