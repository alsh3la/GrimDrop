namespace Drop;

/// Countdowns shared with a paired iPhone. The iPhone starts it ("Transfer my Countdown list"); from then on every change
/// on either side is pushed while connected, and the iPhone does a full merge each time it connects.
///   countdowns{id, name: "push", text: list part} → done
///   countdowns{id, name: "pull", size: part number} → done{text: list part, size: number of parts}    (phone → PC only)
public sealed partial class DropSession
{
    private System.Threading.Timer? _countdownPush;

    private void SetUpCountdowns() =>
        Countdowns.Edited += () =>
        {
            _countdownPush?.Dispose();
            _countdownPush = new System.Threading.Timer(_ => _ui.TryEnqueue(PushCountdowns), null, 800, Timeout.Infinite);
        };

    private void PushCountdowns()
    {
        var parts = Drop.Countdowns.Parts(Countdowns.List);
        foreach (var link in _links.Values.ToList())
            if (link.Knows("countdowns") && IsTrusted(link) && Countdowns.Peers.ContainsKey(link.Fingerprint!))
                _ = SendCountdownsAsync(link, parts);
    }

    private static async Task SendCountdownsAsync(DropLink link, List<string> parts)
    {
        try
        {
            foreach (var part in parts)
            {
                var id = Guid.NewGuid().ToString();
                var reply = link.ExpectReply(id);
                await link.SendAsync(FrameKind.Countdowns, new WireHeader { Id = id, Name = "push", Text = part });
                if (await Task.WhenAny(reply, Task.Delay(8000)) != reply || (await reply).Kind != FrameKind.Done) return;
            }
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }           // the next connection merges everything
    }

    private async Task HandleCountdownsAsync(DropLink link, string peer, WireHeader h)
    {
        if (h.Id is not { } id) return;
        var reply = new WireHeader { Id = id };
        if (!IsTrusted(link)) reply.Reason = "Pair this iPhone with “Always Allow” on the PC first.";
        else
            try
            {
                switch (h.Name)
                {
                    case "push" when h.Text is { } text:
                        await OnUiAsync(() => Task.FromResult(Countdowns.MergeFrom(text)));
                        break;
                    case "pull":
                        await OnUiAsync(() =>
                        {
                            var parts = Drop.Countdowns.Parts(Countdowns.List);
                            var part = (int)Math.Clamp(h.Size ?? 0, 0, parts.Count - 1);
                            reply.Text = parts[part];
                            reply.Size = parts.Count;
                            if (part == parts.Count - 1) Countdowns.Shared(link.Fingerprint!, peer);
                            return Task.FromResult(true);
                        });
                        break;
                    default: reply.Reason = "This Grim on the PC is older. Update it."; break;
                }
            }
            catch (Exception ex) { Log.Error("countdowns", "Merge failed", ex); reply.Reason = "The PC couldn't read the list."; }
        await link.SendAsync(reply.Reason is null ? FrameKind.Done : FrameKind.Failed, reply);
    }
}
