using System.Text.Json.Nodes;

namespace Drop;

/// The Translate page (Web\js\translate.js).
///   C# → JS: {type:"translate"} the languages, settings and recent ones, {type:"translated"} the answer to typed text
///   JS → C#: commands that begin with tr
public sealed partial class WebBridge
{
    private void PushTranslate()
    {
        if (!_ready) return;
        var t = _window.Translate;
        var s = t.Settings;
        var known = ScreenText.Known;
        Post(new
        {
            type = "translate", adding = t.Adding, progress = t.Progress, status = t.Status,
            keys = ScreenTranslate.Names.ToDictionary(n => n, n => new { label = t.Key(n).Key == 0 ? null : t.Key(n).Label, error = t.HotkeyError(n) }),
            languages = TranslateRules.Languages.Select(l => new { code = l.Code, name = l.Name, here = t.Packs.Ready(l.Code), reads = known.Contains(l.Code), megabytes = l.Code == "en" ? 0 : TranslatePacks.Megabytes(l.Code) }),
            settings = new { into = s.Into, size = s.Size, original = s.Original, copy = s.Copy, stay = s.Stay, whole = s.Whole, copyCode = s.CopyCode, openLinks = s.OpenLinks },
            history = t.History.Select(e => new { id = e.Id, kind = e.Kind, text = e.Text, result = e.Result, from = e.From, into = e.Into, link = e.Kind == "code" && CodeReader.Describe(e.Text).Link is not null, time = new DateTimeOffset(e.Time).ToUnixTimeMilliseconds() }),
        });
    }

    private async Task OnTranslateAsync(string cmd, JsonNode? msg)
    {
        var t = _window.Translate;
        foreach (var name in ScreenTranslate.Names)
            if (cmd == $"tr{name}Recording") { t.Pause(name, Yes(msg, "on")); return; }
            else if (cmd == $"tr{name}ClearHotkey") { t.SetHotkey(name, 0, 0, null); return; }
            else if (cmd == $"tr{name}Hotkey") { t.SetHotkey(name, msg?["mods"]?.GetValue<uint>() ?? 0, msg?["vk"]?.GetValue<uint>() ?? 0, Str(msg, "label")); return; }

        var entry = t.History.FirstOrDefault(e => e.Id == Str(msg, "id"));
        switch (cmd)
        {
            case "trShow": PushTranslate(); break;
            case "trScreen": await t.TranslateScreenAsync(fromPage: true); break;
            case "trCode": await t.ReadCodeAsync(fromPage: true); break;
            case "trType":
                var seq = Int(msg, "seq");
                try
                {
                    var (from, into, result, missing) = await t.TranslateTextAsync(Str(msg, "text"), Str(msg, "into"));
                    Post(new { type = "translated", seq, from, into, result, missing });
                }
                catch (Exception ex) { Log.Error("translate", "Typed text failed", ex); Post(new { type = "translated", seq, problem = ex.Message }); }
                break;
            case "trAdd": await t.AddAsync([Str(msg, "code")]); break;
            case "trReader": await t.AddReaderAsync(Str(msg, "code")); break;
            case "trStop": t.CancelAdding(); break;
            case "trRemove": t.RemoveLanguage(Str(msg, "code")); break;
            case "trSet": t.Set(Str(msg, "key"), Yes(msg, "on"), Str(msg, "text")); break;
            case "trCopy": ScreenTranslate.SetClipboard(entry is null ? Str(msg, "text") : entry.Kind == "code" ? CodeReader.Describe(entry.Text).Copy : entry.Result); break;
            case "trOpen": if (entry is not null && CodeReader.Describe(entry.Text).Link is { } link) ScreenTranslate.Open(link); break;
            case "trGoogle": ScreenTranslate.OpenGoogle(Str(msg, "text"), "", Str(msg, "into") == "en" ? "en" : "ar"); break;
            case "trForget": t.Forget(Str(msg, "id") is { Length: > 0 } id ? id : null); break;
        }
    }
}
