using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace Drop;

/// The Add-ons page and the pages of the add-ons (Web\js\addons.js).
///   C# → JS: {type:"addons"} what there is and what is on, {type:"addon", id, message} from an add-on to its page, {type:"musicDo"} something to do with the music
///   JS → C#: commands that begin with addon; "addon" alone is from an add-on's page to the add-on
public sealed partial class WebBridge
{
    /// Where the pages of the add-ons are. A name that can never be a real site.
    public const string AddOnHost = "addons.grim.invalid";

    /// Allowed from Grim's own page, because scripts of another address are only loaded with that.
    public static void MapAddOns(CoreWebView2 core, MainWindow window)
    {
        Directory.CreateDirectory(window.AddOns.Store.WebFolder);
        core.SetVirtualHostNameToFolderMapping(AddOnHost, window.AddOns.Store.WebFolder, CoreWebView2HostResourceAccessKind.Allow);
    }

    public static string? AddOnBase(string? page) => page is null ? null : $"https://{AddOnHost}/{page}";

    private void ListenToAddOns(bool on)
    {
        var a = _window.AddOns;
        if (on) { a.Changed += PushAddOns; a.Said += OnAddOnSaid; a.PageDo = (id, args) => Post(new { type = "musicDo", id, args }); }
        else { a.Changed -= PushAddOns; a.Said -= OnAddOnSaid; a.PageDo = null; }
    }

    private void OnAddOnSaid(string id, JsonElement message) { if (_ready) Post(new { type = "addon", id, message }); }

    private void PushAddOns()
    {
        if (!_ready) return;
        var a = _window.AddOns;
        Post(new
        {
            type = "addons", looking = a.Looking, offline = a.Offline,
            list = a.All().Select(x => new
            {
                x.Info.Id, x.Info.Name, x.Info.About, x.Info.Icon, x.Info.Needs, x.Info.Leaves, x.Info.Size, keys = x.Info.Shortcut?.About,
                x.Added, x.On, x.Runs, page = AddOnBase(x.Page), x.Fetching, x.Newer, x.Problem, x.Shortcut, x.ShortcutProblem,
            }),
        });
    }

    private async Task OnAddOnAsync(string cmd, JsonNode? msg)
    {
        var a = _window.AddOns;
        var id = Str(msg, "id");
        switch (cmd)
        {
            case "addon": await a.OnMessageAsync(id, Str(msg, "name"), msg?["data"] as JsonObject ?? []); break;
            case "addonsShow": PushAddOns(); await a.LookAsync(); break;
            case "addonsLook": await a.LookAsync(force: true); break;
            case "addonAdd": await a.AddAsync(id); break;
            case "addonUpdate": await a.FetchAsync(id); break;
            case "addonTurn": a.Turn(id, Yes(msg, "on")); break;
            case "addonRemove": a.Remove(id); break;
            case "addonMusicDid": a.OnPageDid(id, msg); break;
            case "addonClearHotkey": a.SetHotkey(id, 0, 0, null); break;
            // A shortcut's row is named after the add-on it's for: "addon-ask-grimHotkey".
            case { } rec when rec.EndsWith("Recording"): a.Pause(Yes(msg, "on")); break;
            case { } key when key.StartsWith("addon-") && key.EndsWith("Hotkey"): a.Pause(false); a.SetHotkey(key[6..^6], msg?["mods"]?.GetValue<uint>() ?? 0, msg?["vk"]?.GetValue<uint>() ?? 0, Str(msg, "label")); break;
        }
    }
}
