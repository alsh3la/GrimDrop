namespace Drop;

/// Remote control for the paired iPhone: its Remote Control screen asks for the way in, and may turn it on and off.
///   remote{id, name: state|on|off} → done{text: RemoteRules.ForPhone} / failed{reason}
/// Turning on takes a while, so the answer comes at once and the iPhone asks for the state again until it is on.
public sealed partial class DropSession
{
    /// Set by the window. Called on the UI thread with "state", "on" or "off"; the answer, or why not.
    public Func<string, (string? State, string? Refusal)>? RemoteAsked { get; set; }

    private async Task HandleRemoteAsync(DropLink link, WireHeader h)
    {
        if (h.Id is not { } id) return;
        var reply = new WireHeader { Id = id };
        if (!IsTrusted(link)) reply.Reason = "Pair this iPhone with “Always Allow” on the PC first.";
        else
            try { (reply.Text, reply.Reason) = await OnUiAsync(() => Task.FromResult(RemoteAsked?.Invoke(h.Name ?? "") ?? (null, "Remote control isn't ready on the PC yet."))); }
            catch (Exception ex) { Log.Error("remote", "The iPhone's request failed", ex); (reply.Text, reply.Reason) = (null, "The PC couldn't do it."); }
        await link.SendAsync(reply.Reason is null ? FrameKind.Done : FrameKind.Failed, reply);
    }
}
