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
        ["apps.json"] = [],
        ["artwork.json"] = ["Found", "Looked", "Software"],
        ["countdowns.json"] = ["peers", "checked"],
        ["displays.json"] = ["Software"],
        ["files.json"] = ["ReadIn"],
        ["gameboost-settings.json"] = ["SavedPowerPlan", "SavedCoresPlan", "SavedMinCores", "AfterMax"],
        ["games.json"] = ["Played"],
        ["git.json"] = [],
        ["maintenance.json"] = ["LastRun", "LastRestorePoint", "FreedTotal"],
        ["mic.json"] = [],
        ["musicbot-settings.json"] = [],
        ["phone-speaker.json"] = ["LastDevice"],
        ["shelf.json"] = ["Items"],
        ["shortcuts.json"] = [],
        ["spotlight.json"] = ["Usage"],
        ["textgrab.json"] = [],
        ["update.json"] = ["Skipped", "Notified", "Ready", "Installed"],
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
        if (files["artwork.json"] is JsonObject artwork) backup["artwork"] = OwnArtwork(artwork, Path.Combine(data, "Artwork"));
        return backup;
    }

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
    private static readonly string[] Passing = ["fl-last", "fl-second", "fl-tree"];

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
            ["startWithWindows"] = backup["startWithWindows"]?.DeepClone(),
        };
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Sorted(same)!.ToJsonString())));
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
            var next = name == "countdowns.json" ? Countdowns(content, mine) : (JsonObject)Move(content, from, home)!;
            foreach (var key in local) next.Remove(key);
            foreach (var (key, value) in mine ?? [])           // this PC's own, and settings newer than the backup
                if (!next.ContainsKey(key)) next[key] = value?.DeepClone();
            write.Add((path, next.ToJsonString()));
        }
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
        if (picture is null) return;
        var avatar = Path.Combine(data, "Avatar");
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
