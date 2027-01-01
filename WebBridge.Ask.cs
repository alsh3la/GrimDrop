using System.Text.Json.Nodes;

namespace Drop;

/// The Ask Grim page (Web\js\ask.js).
///   C# → JS: {type:"ask"} models, options, rules and what was noticed, {type:"askChat"} the talk, {type:"askDo"} something to do with the music, {type:"askRule"} a saved rule file or what's wrong with it
///   JS → C#: commands that begin with ak
public sealed partial class WebBridge
{
    private string? _askSent;
    private bool _askStale = true;
    private (List<AskRules.Rule> Rules, List<string> Noticed) _askRules = ([], []);

    private void PushAsk()
    {
        if (!_ready) return;
        var a = _window.Ask;
        Post(a.View());
        var s = a.Settings;
        // The rest only when it changed: words arrive many times a second, and the files would be read each time.
        if (a.Chat.Busy) _askStale = true;
        else if (_askStale) { _askRules = (a.Rules.All(), a.Rules.Noticed()); _askStale = false; }
        var rest = new
        {
            type = "ask", model = s.Model, loaded = a.Loaded, fetching = a.Fetching, progress = Math.Round(a.Progress, 3), problem = a.Problem,
            key = new { label = s.Hotkey.Key == 0 ? null : s.Hotkey.Label, error = a.HotkeyError },
            models = AskEngine.Models.Select(m => new { m.Id, m.Name, m.About, m.Gigabytes, m.Memory, here = a.Engine.Here(m), begun = a.Engine.Begun(m) }),
            ollama = a.Others.Select(m => new { id = AskOllama.Prefix + m.Name, m.Name, gigabytes = Math.Round(m.Gigabytes, 1), m.Tools, tooBig = a.Room > 0 && m.Gigabytes > a.Room * .9 }),
            settings = new { keep = s.KeepMinutes, s.InGames, s.Web, s.Learn, s.Think },
            rules = _askRules.Rules, noticed = _askRules.Noticed, examples = a.Rules.Examples,
        };
        var text = System.Text.Json.JsonSerializer.Serialize(rest, Json);
        if (text == _askSent) return;
        _askSent = text;
        Post(rest);
    }

    /// What Spotlight's window asks is the same as on the page.
    public Task AskCommandAsync(string cmd, JsonNode? msg) => OnAskAsync(cmd, msg);

    private async Task OnAskAsync(string cmd, JsonNode? msg)
    {
        var a = _window.Ask;
        switch (cmd)
        {
            case "akShow": _askSent = null; _askStale = true; PushAsk(); await a.LookAsync(); break;
            case "akWarm": a.Warm(); break;
            case "akAsk": await a.AskAsync(Str(msg, "text")); break;
            case "akStop": a.Chat.Stop(); break;
            case "akClear": a.Clear(); break;
            case "akAnswer": a.Chat.Answer(Str(msg, "id"), Yes(msg, "on")); break;
            case "akRate": a.Chat.Rate(Str(msg, "id"), msg?["good"]?.GetValue<bool>()); break;
            case "akLink": OpenAskLink(Str(msg, "url")); break;
            case "akCopy": ScreenTranslate.SetClipboard(Str(msg, "text")); break;
            case "akFetch": await a.FetchAsync(Str(msg, "id")); break;
            case "akFetchStop": a.StopFetching(); break;
            case "akRemove": a.Remove(Str(msg, "id")); break;
            case "akFree": a.Free(); break;
            case "akSet": a.Set(Str(msg, "key"), Yes(msg, "on"), Str(msg, "text")); break;
            case "akRuleSave":
                var wrong = a.Rules.Save(Str(msg, "name"), Str(msg, "use"), Str(msg, "about"), Str(msg, "text"));
                Post(new { type = "askRule", problem = wrong });
                _askStale = true;
                PushAsk();
                break;
            case "akRuleDelete": a.Rules.Delete(Str(msg, "name")); _askStale = true; PushAsk(); break;
            case "akRuleFolder": a.Rules.Prepare(); MainWindow.ShowInFolder(Path.Combine(a.Rules.Folder, AskRules.LearnedFile)); break;
            case "akRemember": a.Rules.Remember(Str(msg, "text")); _askStale = true; PushAsk(); break;
            case "akForget": if (Str(msg, "what") == "habits") a.Rules.ForgetHabits(); else a.Rules.ForgetExamples(); _askStale = true; PushAsk(); break;
            case "akDone": a.OnPageDid(Str(msg, "id"), msg); break;
            case "akRecording": a.Pause(Yes(msg, "on")); break;
            case "akHotkey": a.SetHotkey(msg?["mods"]?.GetValue<uint>() ?? 0, msg?["vk"]?.GetValue<uint>() ?? 0, Str(msg, "label")); break;
            case "akClearHotkey": a.SetHotkey(0, 0, null); break;
        }
    }

    /// An answer's link, in the browser; nothing but web pages.
    public static void OpenAskLink(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") ScreenTranslate.Open(u!.AbsoluteUri);
    }
}
