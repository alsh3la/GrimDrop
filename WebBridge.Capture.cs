using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Drop;

/// The Capture page (Web\js\capture.js).
///   C# → JS: {type:"capture"} the state and settings, {type:"captures"} the newest screenshots and recordings
///   JS → C#: commands that begin with cp
public sealed partial class WebBridge
{
    private void ListenToCapture(bool on)
    {
        if (on) _window.Capture.Changed += PushCapture; else _window.Capture.Changed -= PushCapture;
        if (on) _window.Capture.Notice += ShowNewCapture; else _window.Capture.Notice -= ShowNewCapture;
    }

    private void ShowNewCapture(string title, string text, string? path)
    {
        if (!_ready) return;
        Say(path is null ? $"{title}: {text}" : title);
        _ = PushCapturesAsync();
    }

    private void PushCapture()
    {
        if (!_ready) return;
        var c = _window.Capture;
        var s = c.Settings;
        Post(new
        {
            type = "capture", supported = ScreenRecorder.Supported, phase = c.Now.ToString().ToLowerInvariant(), elapsed = (long)c.Elapsed.TotalMilliseconds, status = c.Status,
            keys = Capture.Names.ToDictionary(n => n, n => new { label = c.Key(n).Key == 0 ? null : c.Key(n).Label, error = c.HotkeyError(n) }),
            settings = new { copy = s.Copy, sound = s.Sound, microphone = s.Microphone, cursor = s.Cursor, countdown = s.Countdown, bar = s.Bar, small = s.Small, fps = s.Fps },
        });
    }

    private async Task PushCapturesAsync()
    {
        var items = await _window.Capture.LatestAsync();
        Post(new { type = "captures", items = items.Select(i => new { id = i.Id, name = Path.GetFileName(i.Path), video = i.Video, date = new DateTimeOffset(i.Date).ToUnixTimeMilliseconds(), size = i.Size }) });
    }

    private async Task OnCaptureAsync(string cmd, JsonNode? msg)
    {
        var c = _window.Capture;
        // cpShotHotkey, cpFullRecording, cpRecClearHotkey…: the three shortcuts.
        foreach (var name in Capture.Names)
            if (cmd == $"cp{name}Recording") { c.Pause(name, Yes(msg, "on")); return; }
            else if (cmd == $"cp{name}ClearHotkey") { c.SetHotkey(name, 0, 0, null); return; }
            else if (cmd == $"cp{name}Hotkey") { c.SetHotkey(name, msg?["mods"]?.GetValue<uint>() ?? 0, msg?["vk"]?.GetValue<uint>() ?? 0, Str(msg, "label")); return; }

        switch (cmd)
        {
            case "cpShow": await PushCapturesAsync(); break;
            case "cpShoot": await c.ShootAsync(Yes(msg, "whole"), fromPage: true); break;
            case "cpRecord": await c.RecordAsync(Yes(msg, "whole"), fromPage: true); break;
            case "cpStop": await c.StopAsync(); break;
            case "cpSet": c.Set(Str(msg, "key"), Yes(msg, "on"), Int(msg, "number")); break;
            case "cpFolder":
                var folder = Yes(msg, "video") ? AppPaths.Recordings : AppPaths.Screenshots;
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true })?.Dispose();
                break;
            case "cpOpen": case "cpFind": case "cpCopy": case "cpSend": case "cpShelf":
                if (c.PathOf(Str(msg, "id")) is not { } path) { Say("This file isn't there any more."); await PushCapturesAsync(); break; }
                if (cmd == "cpOpen") MainWindow.OpenFile(path);
                else if (cmd == "cpFind") MainWindow.ShowInFolder(path);
                else if (cmd == "cpCopy") await CopyPictureAsync(path);
                else if (cmd == "cpSend") _session.Send([path]);
                else { _window.Shelf.Add([path]); _window.Shelf.Show(); }
                break;
        }
    }
}
