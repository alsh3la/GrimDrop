using CommunityToolkit.Mvvm.ComponentModel;

namespace Drop;

public enum InviteAnswer { Decline, AllowOnce, AlwaysAllow }

public enum TransferState { Active, Done, Failed }

public partial class DropPeer(string name) : ObservableObject
{
    public string Name { get; } = name;
    public bool IsNearby { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool IsConnecting { get; set; }

    public string StatusText => IsConnected ? "Connected" : IsConnecting ? "Connecting…" : "Click to connect";
}

public partial class DropTransfer(string name, string peer, bool sending, long size = 0) : ObservableObject
{
    public string Name { get; } = name;
    public string Peer { get; } = peer;
    public bool IsSending { get; } = sending;
    public long Size { get; set; } = size;
    public string Glyph => IsSending ? "\uE898" : "\uE896";   // Upload / Download

    /// Cancel button: the sender stops, or the receiver drops the connection (it reconnects right after).
    public CancellationTokenSource Cancellation { get; } = new();

    /// Source file (sending) or saved file (receiving, once done). Used by Open / Show in folder.
    public string? FilePath { get; set; }

    /// data: URL of the file's thumbnail or icon, filled in after the transfer starts.
    [ObservableProperty]
    public partial string? Thumbnail { get; set; }

    [ObservableProperty]
    public partial double Fraction { get; set; }

    /// Bytes per second, smoothed.
    [ObservableProperty]
    public partial double Speed { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(StatusText))]
    public partial TransferState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? Error { get; set; }

    public bool IsActive => State == TransferState.Active;
    public long Done => (long)(Fraction * Size);

    /// Seconds left at the current speed, or null while unknown.
    public double? Eta => IsActive && Speed > 1 && Size > 0 ? (Size - Done) / Speed : null;

    public string StatusText => State switch
    {
        TransferState.Done => IsSending ? $"Sent to {Peer}" : $"Received from {Peer}",
        TransferState.Failed => Error ?? "Failed",
        _ => "",
    };

    private long _lastBytes;
    private long _lastTicks = Environment.TickCount64;

    /// Called on the UI thread with the new fraction; updates the smoothed speed.
    public void Report(double fraction)
    {
        Fraction = fraction;
        var now = Environment.TickCount64;
        var dt = (now - _lastTicks) / 1000.0;
        if (dt < 0.25) return;
        var bytes = Done;
        var instant = (bytes - _lastBytes) / dt;
        Speed = Speed <= 0 ? instant : Speed * 0.7 + instant * 0.3;
        _lastBytes = bytes;
        _lastTicks = now;
    }

    public void Complete()
    {
        Fraction = 1;
        Speed = 0;
        State = TransferState.Done;
        Log.Info("transfer", $"{(IsSending ? "Sent" : "Received")} “{Name}” ({Size:N0} bytes) {(IsSending ? "to" : "from")} {Peer}");
    }

    /// The first reason wins (a cancel isn't replaced by "Connection closed").
    public void Fail(string message)
    {
        if (State == TransferState.Failed) return;
        Log.Warn("transfer", $"“{Name}” {(IsSending ? "to" : "from")} {Peer} failed: {message}");
        Error = message;
        Speed = 0;
        State = TransferState.Failed;
    }
}

/// One entry of the clipboard history (this PC's copies and text from devices). Kept in memory only.
public sealed class ClipEntry
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public required string Text { get; init; }
    public required string From { get; init; }
    public DateTime Time { get; init; } = DateTime.Now;
    public bool Pinned { get; set; }
}
