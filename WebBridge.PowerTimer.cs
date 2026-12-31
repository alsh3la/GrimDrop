using System.Text.Json.Nodes;

namespace Drop;

/// The shutdown timer (Web\js\powertimer.js).
///   C# → JS: {type:"powerTimer"}
///   JS → C#: commands that begin with pt.
public sealed partial class WebBridge
{
    private void PushPowerTimer()
    {
        if (!_ready) return;
        var t = _window.PowerTimer;
        var s = t.Settings;
        Post(new
        {
            type = "powerTimer", on = t.On, due = t.Due?.ToUnixTimeMilliseconds(), warning = t.Warning, waiting = t.Waiting,
            settings = new { action = s.Action, how = s.How, hours = s.Hours, minutes = s.Minutes, at = s.At, warn = s.Warn, sound = s.Sound, waitForWork = s.WaitForWork, waitForGame = s.WaitForGame, force = s.Force },
        });
    }

    /// Opens its window in the page.
    public void OpenPowerTimer() => Post(new { type = "powerTimerOpen" });

    private void OnPowerTimer(string cmd, JsonNode? msg)
    {
        var t = _window.PowerTimer;
        switch (cmd)
        {
            case "ptStart": if (t.Start(Str(msg, "how"), Int(msg, "hours"), Int(msg, "minutes"), Str(msg, "at")) is { } wrong) Say(wrong); break;
            case "ptStop": t.Stop(); break;
            case "ptAdd": t.Add(Int(msg, "minutes")); break;
            case "ptSet": t.Set(Str(msg, "key"), Str(msg, "text"), Int(msg, "number"), Yes(msg, "on")); break;
        }
    }
}
