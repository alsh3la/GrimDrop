using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using GrimPlugins;

namespace Drop;

/// What an add-on can ask Grim to do (IGrim.DoAsync), with the same code as Grim's own buttons. The list for who makes one is in Plugins/README.md: what is there stays as it is.
public sealed partial class AddOns
{
    private readonly Dictionary<string, TaskCompletionSource<JsonNode?>> _waiting = [];
    private readonly Dictionary<string, List<IndexedFile>> _found = [];        // for each add-on, so its numbers stay its own

    /// Asks Grim's page to do something with the music: an id for OnPageDid, and what.
    public Action<string, JsonObject>? PageDo { get; set; }

    private static string T(JsonObject a, string key) => a[key] is JsonValue v ? v.ToString() : "";
    private static int N(JsonObject a, string key) => a[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
    private static bool B(JsonObject a, string key) => a[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private async Task<GrimAnswer> DoAsync(string addOn, string what, JsonObject a, CancellationToken ct)
    {
        switch (what)
        {
            case "music": return await MusicAsync(a, ct);
            case "music_bot": return Bot(T(a, "which"), B(a, "on"));
            case "shutdown_timer": return Timer(a);
            case "countdown": return Countdown(a);
            case "keep_awake":
                var minutes = N(a, "minutes");
                if (minutes > 0) _main.Awake.ForMinutes(minutes); else _main.Awake.Stop();
                return new(minutes > 0 ? $"The PC stays awake until {_main.Awake.Until:HH:mm}." : "The PC may sleep again.");
            case "open_app": return await OpenAsync(T(a, "name"));
            case "find_files": return await FindAsync(addOn, T(a, "words"), T(a, "kind"), N(a, "days"));
            case "open_file": return OpenFile(addOn, N(a, "number"), B(a, "folder"));
            case "open_grim_page": _main.ShowWindow(); _main.Bridge.Navigate(T(a, "page")); return new("The page is open.");
            case "pc_action": return _main.Spotlight.RunCommand(T(a, "action")) ? new("Done.") : GrimAnswer.Wrong("Grim can't do that here.");
            case "pc_status": return new(await Task.Run(Status, ct));
            case "graphics_memory": return new(await Task.Run(() => ((SystemMonitor.Read().VramTotal ?? 0) / 1e9).ToString("0.0", CultureInfo.InvariantCulture), ct));
            default: return GrimAnswer.Wrong("This Grim can't do that.");
        }
    }

    private async Task<GrimAnswer> MusicAsync(JsonObject a, CancellationToken ct)
    {
        if (PageDo is null) return GrimAnswer.Wrong("Grim isn't ready yet.");
        var id = Guid.NewGuid().ToString("N");
        var wait = _waiting[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonNode? said;
        try { PageDo(id, a); said = await wait.Task.WaitAsync(TimeSpan.FromSeconds(12), ct); }
        catch (TimeoutException) { return GrimAnswer.Wrong("The music page didn't answer."); }
        finally { _waiting.Remove(id); }
        // The party's bot has its own words for it, and says what came of them.
        if (said?["command"]?.ToString() is { Length: > 0 } command)
        {
            var reply = await _main.MusicBot.CommandAsync(command).WaitAsync(ct);
            return new(reply.Length > 0 ? reply : "The music bot has it.", reply.StartsWith('⚠'));
        }
        return new(said?["text"]?.ToString() ?? "Done.", said?["failed"]?.GetValue<bool>() ?? false);
    }

    public void OnPageDid(string id, JsonNode? said) { if (_waiting.GetValueOrDefault(id) is { } wait) wait.TrySetResult(said); }

    private GrimAnswer Bot(string which, bool on)
    {
        if (which == "discord")
        {
            if (!_main.DiscordMusic.HasToken) return GrimAnswer.Wrong("The Discord bot isn't set up yet. The Music page does that.");
            if (on) _main.DiscordMusic.Start(); else _ = _main.DiscordMusic.StopAsync();
        }
        else
        {
            if (!_main.MusicBot.Configured) return GrimAnswer.Wrong("The party's music bot isn't set up yet. The Music page does that.");
            if (on) _main.MusicBot.Start(); else _main.MusicBot.Stop();
        }
        return new(on ? "The music bot is starting. That takes a moment." : "The music bot is turning off.");
    }

    private GrimAnswer Timer(JsonObject a)
    {
        var timer = _main.PowerTimer;
        string Left() => $"{PowerTimer.Does(timer.Settings.Action)} at {timer.Due!.Value.LocalDateTime:HH:mm}, in {Length((int)Math.Round(timer.Left.TotalMinutes))}.";
        switch (T(a, "do"))
        {
            case "cancel":
                if (!timer.On) return new("No timer was on.");
                timer.Stop();
                return new("The timer is cancelled.");
            case "start":
                var all = Math.Max(0, N(a, "hours")) * 60 + Math.Max(0, N(a, "minutes"));
                var at = T(a, "at");
                var before = timer.Settings.Action;
                timer.Set("action", T(a, "action"), 0, false);
                if (timer.Start(at.Length > 0 ? "at" : "after", all / 60, all % 60, at) is not { } problem) return new(Left());
                timer.Set("action", before, 0, false);
                return GrimAnswer.Wrong(problem);
            default: return new(timer.On ? Left() : "No timer is on.");
        }
    }

    private GrimAnswer Countdown(JsonObject a)
    {
        var list = _main.Session.Countdowns;
        if (T(a, "do") == "list")
        {
            var soon = list.Events.Select(e => (Title: e["title"]?.ToString() ?? "", At: CountdownMerge.FromStamp(CountdownMerge.Target(e)).LocalDateTime)).Where(e => e.At > DateTime.Now).OrderBy(e => e.At).Take(15).ToList();
            return new(soon.Count == 0 ? "Nothing is coming up." : string.Join("\n", soon.Select(e => $"{e.Title}: {e.At.ToString("ddd d MMM yyyy HH:mm", CultureInfo.InvariantCulture)}")));
        }
        if (!DateTime.TryParseExact(T(a, "date"), ["yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return GrimAnswer.Wrong("The date must be like 2027-03-20 or 2027-03-20 18:00.");
        list.Put(new JsonObject { ["title"] = T(a, "title"), ["emoji"] = "📅", ["targetDate"] = CountdownMerge.ToStamp(new DateTimeOffset(date)) });
        return new($"“{T(a, "title")}” is on the Countdowns page for {date.ToString("dddd d MMMM yyyy HH:mm", CultureInfo.InvariantCulture)}.");
    }

    private async Task<GrimAnswer> OpenAsync(string name)
    {
        // Games by name first: the Start menu often doesn't have them.
        var game = _main.Games.Games.Select(g => (Game: g, Score: SpotlightSearch.Match(g.Name, name))).Where(g => g.Score > 0).OrderByDescending(g => g.Score).FirstOrDefault();
        var mine = _main.MyApps.Categories.All.SelectMany(c => c.Apps).Select(x => (App: x, Score: SpotlightSearch.Match(x.Name, name))).Where(x => x.Score > 0).OrderByDescending(x => x.Score).FirstOrDefault();
        var app = _main.Spotlight.Search.Apps(name, _ => 0).OrderByDescending(i => i.Score).FirstOrDefault();
        var start = app is null ? 0 : SpotlightSearch.Match(app.Title, name);
        if (game.Game is not null && game.Score >= Math.Max(mine.Score, start)) return _main.Games.Play(game.Game) is { } wrong ? GrimAnswer.Wrong(wrong) : new($"{game.Game.Name} is starting.");
        if (mine.App is not null && mine.Score >= start) return await _main.MyApps.OpenAsync(mine.App.Id, false) is { } wrong ? GrimAnswer.Wrong(wrong) : new($"{mine.App.Name} is open.");
        if (app?.Path is null) return GrimAnswer.Wrong($"No app or game called “{name}” is on this PC.");
        Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{app.Path}") { UseShellExecute = true })?.Dispose();
        return new($"{app.Title} is open.");
    }

    private async Task<GrimAnswer> FindAsync(string addOn, string words, string kind, int days)
    {
        var q = new FileQuery(kind is "" or "any" ? "all" : kind, words, Limit: 10);
        if (days > 0) q = q with { Rule = new FileRule(false, [new("age", "less", $"{days}")]) };
        var list = await _main.Files.ListAsync(q, hidden: false);
        // Small models put words in that aren't in the name; the longest one is most likely the real one.
        if (list.Files.Count == 0 && words.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 1 } some) list = await _main.Files.ListAsync(q with { Text = some.MaxBy(w => w.Length)! }, hidden: false);
        var found = _found[addOn] = [.. list.Files.Where(f => !f.IsFolder)];
        if (found.Count == 0) return GrimAnswer.Wrong("No file like that in the folders on the Files page.");
        var text = new StringBuilder(list.Count > found.Count ? $"{list.Count} files, the newest {found.Count}:\n" : "");
        for (var i = 0; i < found.Count; i++)
            text.Append(CultureInfo.InvariantCulture, $"{i + 1}. {found[i].Name}, in {Path.GetFileName(found[i].Folder)}, {DateTimeOffset.FromUnixTimeMilliseconds(found[i].Date).LocalDateTime:d MMM yyyy}, {SpotlightSearch.SizeText(found[i].Size)}\n");
        return new(text.ToString());
    }

    private GrimAnswer OpenFile(string addOn, int number, bool folder)
    {
        if (_found.GetValueOrDefault(addOn) is not { } found || number < 1 || number > found.Count) return GrimAnswer.Wrong("Find the file first, then use its number.");
        var file = found[number - 1];
        if (!File.Exists(file.Path)) return GrimAnswer.Wrong($"{file.Name} isn't there any more.");
        // Programs and scripts are only shown: starting one is the user's own click.
        var safe = file.Kind is FileKind.Document or FileKind.Picture or FileKind.Video or FileKind.Audio;
        if (folder || !safe) { MainWindow.ShowInFolder(file.Path); return new($"{file.Name} is shown in its folder."); }
        MainWindow.OpenFile(file.Path);
        return new($"{file.Name} is open.");
    }

    private static string Status()
    {
        var s = SystemMonitor.Read();
        static string Gb(long? b) => $"{(b ?? 0) / 1073741824.0:0.#} GB";
        var t = new StringBuilder();
        if (s.Cpu is { } cpu) t.Append(CultureInfo.InvariantCulture, $"Processor: {cpu:0}% used\n");
        t.Append(CultureInfo.InvariantCulture, $"Memory: {Gb(s.Ram)} of {Gb(s.RamTotal)} used\n");
        if (s.GpuName is not null) t.Append(CultureInfo.InvariantCulture, $"Graphics card: {s.GpuName}, {s.Gpu:0}% used, {s.GpuTemp:0} °C, {Gb(s.Vram)} of {Gb(s.VramTotal)} memory used\n");
        if (s.Uptime is { } up) t.Append(CultureInfo.InvariantCulture, $"On for {up / 3600} hours\n");
        foreach (var d in FileLibrary.Drives()) t.Append($"Drive {d.Name}: {Gb(d.Free)} free of {Gb(d.Total)}\n");
        var most = new Dictionary<string, long>();
        foreach (var p in Process.GetProcesses())
            using (p) try { most[p.ProcessName] = most.GetValueOrDefault(p.ProcessName) + p.WorkingSet64; } catch (Exception ex) { Log.Quiet(ex); }
        t.Append($"Most memory: {string.Join(", ", most.OrderByDescending(m => m.Value).Take(7).Select(m => $"{m.Key} {Gb(m.Value)}"))}");
        return t.ToString();
    }

    private static string Length(int minutes)
    {
        static string Some(int n, string one) => $"{n} {one}{(n == 1 ? "" : "s")}";
        minutes = Math.Max(1, minutes);
        return minutes < 60 ? Some(minutes, "minute") : minutes % 60 == 0 ? Some(minutes / 60, "hour") : $"{Some(minutes / 60, "hour")} {Some(minutes % 60, "minute")}";
    }
}
