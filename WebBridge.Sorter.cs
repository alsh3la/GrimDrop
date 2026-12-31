using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;

namespace Drop;

/// Files › Downloads (Web\js\filesort.js): Downloads that sort themselves.
///   C# → JS: {type:"sort"} the choices, the rules and what is in Downloads, {type:"sortSaved"} a rule was saved or why not, {type:"sortPicked"}, {type:"sortGo"} open the tab
///   JS → C#: commands that begin with dl
public sealed partial class WebBridge
{
    private bool _sorterShown;
    private DispatcherQueueTimer? _sorterTimer;

    private void PushSorter()
    {
        if (!_sorterShown) return;
        _ = Task.Run(() =>
        {
            try
            {
                var s = _window.Files.Sorter;
                var all = s.Look();
                var go = all.Where(f => f.To is not null).ToList();
                static long? Ms(DateTime? utc) => utc is { } t ? new DateTimeOffset(t, TimeSpan.Zero).ToUnixTimeMilliseconds() : null;
                Post(new
                {
                    type = "sort", on = s.On, wait = s.Wait, tell = s.Tell, folder = s.Folder,
                    rules = s.Rules.Select(r => new { id = r.Id, kind = r.Kind, words = r.Words, endings = r.Endings, to = r.To, on = r.On }),
                    stay = all.Count(f => f.Why == "stays"), parts = all.Count(f => f.Why == "part"), count = go.Count(f => f.Why != "part"),
                    files = go.Where(f => f.Why != "part").Take(500).Select(f => new { name = f.Name, size = f.Size, date = f.Arrived, kind = FileKinds.Of(f.Name).ToString().ToLowerInvariant(), to = f.Rule!.To, why = f.Why, due = Ms(f.Due) }),
                });
            }
            catch (Exception ex) { Log.Quiet(ex); }
        });
    }

    /// From the message that says where files went.
    public void OpenSorter() => Post(new { type = "sortGo" });

    private async Task OnSorterAsync(string cmd, JsonNode? msg)
    {
        var s = _window.Files.Sorter;
        switch (cmd)
        {
            case "dlShow":
                _sorterShown = Yes(msg, "on");
                // Files come and go in other programs, and the minutes count down.
                if (_sorterTimer is null)
                {
                    _sorterTimer = _window.DispatcherQueue.CreateTimer();
                    _sorterTimer.Interval = TimeSpan.FromSeconds(10);
                    _sorterTimer.Tick += (_, _) => { if (_filesShown) PushSorter(); };
                }
                if (_sorterShown) _sorterTimer.Start(); else _sorterTimer.Stop();
                PushSorter();
                break;
            case "dlOn": s.On = Yes(msg, "on"); break;
            case "dlWait": s.Wait = Int(msg, "minutes"); break;
            case "dlTell": s.Tell = Yes(msg, "on"); break;
            case "dlRule": s.SetRule(Str(msg, "id"), Yes(msg, "on")); break;
            case "dlRemove": s.RemoveRule(Str(msg, "id")); break;
            case "dlFolder":
                if (await _window.PickAnyFolderAsync() is { } to && s.SetFolder(Str(msg, "id"), to) is { } problem) Say(problem);
                break;
            case "dlPick": if (await _window.PickAnyFolderAsync() is { } picked) Post(new { type = "sortPicked", path = picked }); break;
            case "dlPut": Post(new { type = "sortSaved", problem = s.Put(Str(msg, "id"), Str(msg, "words"), Str(msg, "endings"), Str(msg, "to")) }); break;
            case "dlMove":
                var names = (msg?["names"] as JsonArray ?? []).Select(n => n!.GetValue<string>()).ToList();
                if (await Task.Run(() => s.Move(names)) is { } why) Say(why);
                break;
        }
    }
}
