using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Enumeration;
using Windows.Networking;
using Windows.Networking.ServiceDiscovery.Dnssd;
using Windows.Networking.Sockets;

namespace Drop;

/// Clipboard sync and its history.
public sealed partial class DropSession
{
    // MARK: Clipboard

    private async void OnClipboardChanged(object? sender, object e)
    {
        if (!ClipboardSync) return;
        string text;
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text)) return;
            text = await content.GetTextAsync();
        }
        catch { return; }                               // clipboard busy or not text
        if (string.IsNullOrEmpty(text) || text == _justWritten) return;
        _justWritten = null;

        text = FitClip(text);
        AddClip(text, "This PC");
        var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _localClip = (text, ts);
        foreach (var link in _links.Values.ToList()) _ = SendClipAsync(link, text, ts);
    }

    private static async Task<bool> SendClipAsync(DropLink link, string text, long ts)
    {
        var id = Guid.NewGuid().ToString();
        var reply = link.ExpectReply(id);
        try
        {
            await link.SendAsync(FrameKind.Clip, new WireHeader { Id = id, Text = text, Ts = ts });
            var finished = await Task.WhenAny(reply, Task.Delay(5000));
            return finished == reply && reply.Result.Kind == FrameKind.Done;
        }
        catch { return false; }
    }

    private void ReceiveClip(string text, string peer, long? ts)
    {
        var when = ts is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : DateTime.Now;
        LastClipText = text;
        LastClipCaption = $"From {peer} · {when:t}";
        AddClip(text, peer);
        if (!ClipboardSync) return;

        _localClip = null;                              // don't send an older PC copy back on the next connect
        _justWritten = text;
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush();                          // keeps the text after Grim quits
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        ClipReceived?.Invoke(peer, text);
    }

    /// Puts text on this PC's clipboard without sending it to devices.
    public void CopyLocal(string text)
    {
        _justWritten = text;
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    /// This text comes to the clipboard next, and is nobody's business: not in the history, not on other devices.
    public void IgnoreNextClip(string text) => _justWritten = text;

    public void CopyLastClip()
    {
        if (string.IsNullOrEmpty(LastClipText)) return;
        _justWritten = LastClipText;
        var package = new DataPackage();
        package.SetText(LastClipText);
        Clipboard.SetContent(package);
    }

    private void AddClip(string text, string from)
    {
        if (ClipHistory.FirstOrDefault() is { } top && top.Text == text) return;
        var old = ClipHistory.FirstOrDefault(c => c.Text == text);
        var pinned = old?.Pinned ?? false;
        if (old is not null) ClipHistory.Remove(old);
        ClipHistory.Insert(0, new ClipEntry { Text = text, From = from, Pinned = pinned });
        while (ClipHistory.Count(c => !c.Pinned) > 20) ClipHistory.Remove(ClipHistory.Last(c => !c.Pinned));
    }

    /// Puts a history entry on this PC's clipboard (not sent to devices).
    public void CopyClip(string id)
    {
        if (ClipHistory.FirstOrDefault(c => c.Id == id) is not { } clip) return;
        _justWritten = clip.Text;
        var package = new DataPackage();
        package.SetText(clip.Text);
        Clipboard.SetContent(package);
    }

    public void PinClip(string id)
    {
        if (ClipHistory.FirstOrDefault(c => c.Id == id) is not { } clip) return;
        clip.Pinned = !clip.Pinned;
        var i = ClipHistory.IndexOf(clip);
        ClipHistory.RemoveAt(i);
        ClipHistory.Insert(i, clip);                     // tell the UI
    }

    public void DeleteClip(string id)
    {
        if (ClipHistory.FirstOrDefault(c => c.Id == id) is { } clip) ClipHistory.Remove(clip);
    }

    public void ClearClips()
    {
        foreach (var c in ClipHistory.Where(c => !c.Pinned).ToList()) ClipHistory.Remove(c);
    }

    private static string FitClip(string text)
    {
        while (Encoding.UTF8.GetByteCount(text) > MaxClipBytes) text = text[..(text.Length * 9 / 10)];
        return text;
    }
}
