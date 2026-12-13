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

public partial class DropTransfer(string name, string peer, bool sending) : ObservableObject
{
    public string Name { get; } = name;
    public string Peer { get; } = peer;
    public bool IsSending { get; } = sending;
    public string Glyph => IsSending ? "" : "";   // Upload / Download

    [ObservableProperty]
    public partial double Fraction { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(StatusText))]
    public partial TransferState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? Error { get; set; }

    public bool IsActive => State == TransferState.Active;

    public string StatusText => State switch
    {
        TransferState.Done => IsSending ? $"Sent to {Peer}" : $"Received from {Peer}",
        TransferState.Failed => Error ?? "Failed",
        _ => "",
    };

    public void Complete()
    {
        Fraction = 1;
        State = TransferState.Done;
    }

    public void Fail(string message)
    {
        Error = message;
        State = TransferState.Failed;
    }
}
