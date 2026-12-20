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

/// Windows port of DropSession.swift: Bonjour (DNS-SD) discovery, encrypted TCP, pairing codes,
/// heartbeat, free-space check and SHA-256 verification. Public members are used on the UI thread.
public sealed partial class DropSession : ObservableObject, IDisposable
{
    private const string DnssdProtocolId = "{4526e8c1-8aac-4153-9b16-55e86ada0e54}";
    private const string InstanceNameKey = "System.Devices.Dnssd.InstanceName";
    private const string PortKey = "System.Devices.Dnssd.PortNumber";
    private const string IpKey = "System.Devices.IpAddress";
    private const long SpaceMargin = 50_000_000;

    private readonly DispatcherQueue _ui;
    private readonly Dictionary<string, DeviceInformation> _services = new();
    private readonly Dictionary<string, DropLink> _links = new();
    private readonly Dictionary<string, Task> _sendQueues = new();
    private readonly HashSet<string> _autoInvited = new();
    private readonly Dictionary<string, string> _paired;           // fingerprint → device name
    private readonly string _pairedFile;
    private readonly ECDiffieHellman _identity;
    private readonly byte[] _identityPublic;
    private Dictionary<string, IPEndPoint> _endpoints = new();
    private StreamSocketListener? _listener;
    private DnssdServiceInstance? _service;
    private DeviceWatcher? _watcher;
    private readonly string _settingsFile;
    private (string Text, long Ts)? _localClip;     // last text copied on this PC, sent to devices that connect
    private string? _justWritten;                   // text we put on the clipboard ourselves (don't echo it back)
    private const int MaxClipBytes = 200_000;
    private readonly Timer _alertTimer;
    private DateTime _lastTempAlert = DateTime.MinValue;

    public DropSession(DispatcherQueue ui)
    {
        _ui = ui;
        DeviceName = Environment.MachineName;
        ReceiveDirectory = DefaultReceiveDirectory;

        var appData = AppPaths.Data;
        _identity = DropCrypto.LoadIdentity(Path.Combine(appData, "identity.bin"));
        _identityPublic = DropCrypto.PublicBytes(_identity);
        _pairedFile = Path.Combine(appData, "paired.json");
        _paired = LoadPaired();
        _settingsFile = Path.Combine(appData, "settings.json");
        var settings = LoadSettings();
        ClipboardSync = settings.ClipboardSync;
        AllowPowerControl = settings.AllowPowerControl;
        AllowScreenshots = settings.AllowScreenshots;
        TempAlert = settings.TempAlert;
        Notifications = settings.Notifications;
        Theme = settings.Theme is "black" ? "black" : "dark";
        AllowFiles = settings.AllowFiles;
        Onboarded = settings.Onboarded;
        FilesEverywhere = settings.FilesEverywhere;
        if (settings.ReceiveDirectory is { Length: > 0 } dir && Directory.Exists(dir)) ReceiveDirectory = dir;
        Boost = new GameBoost(ui);
        _alertTimer = new Timer(OnAlertTick, null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(10));

        Devices.CollectionChanged += (_, _) => Refresh();
        Transfers.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasTransfers));
    }

    // MARK: State for the UI

    public string DeviceName { get; }
    public string ReceiveDirectory { get; private set; }
    public static string DefaultReceiveDirectory =>
        AppPaths.DefaultReceive;

    /// Where received files go. null = Downloads\Grim.
    public void SetReceiveDirectory(string? path)
    {
        ReceiveDirectory = string.IsNullOrEmpty(path) ? DefaultReceiveDirectory : path;
        SaveSettings();
        OnPropertyChanged(nameof(ReceiveDirectory));
    }

    /// Windows notifications (next to the clock) for received files and text, while the window isn't in front.
    [ObservableProperty]
    public partial bool Notifications { get; set; }

    partial void OnNotificationsChanged(bool value) => SaveSettings();

    /// "dark" (default) or "black" (pure black, for OLED screens).
    [ObservableProperty]
    public partial string Theme { get; set; }

    partial void OnThemeChanged(string value) => SaveSettings();

    /// Paired devices may browse and download this PC's files (user folders, or every drive with FilesEverywhere).
    [ObservableProperty]
    public partial bool AllowFiles { get; set; }

    partial void OnAllowFilesChanged(bool value) => SaveSettings();

    /// The setup guide was finished or skipped (it opens by itself only until then).
    [ObservableProperty]
    public partial bool Onboarded { get; set; }

    partial void OnOnboardedChanged(bool value) => SaveSettings();

    [ObservableProperty]
    public partial bool FilesEverywhere { get; set; }

    partial void OnFilesEverywhereChanged(bool value) => SaveSettings();

    /// Text copied here or received from devices, newest first. Pinned entries stay; others are capped at 20.
    public ObservableCollection<ClipEntry> ClipHistory { get; } = new();

    /// Game Boost (also reachable from paired devices with Power control on).
    public GameBoost Boost { get; }

    /// The iPhone as this PC's microphone (PhoneMic.cs).
    public PhoneMic Mic { get; } = new();
    public ObservableCollection<DropPeer> Devices { get; } = new();
    public ObservableCollection<DropTransfer> Transfers { get; } = new();

    /// Shows the pairing prompt (device name, code). Called on the UI thread.
    public Func<string, string, Task<InviteAnswer>>? InviteRequested { get; set; }
    /// Raised on the UI thread after a file was saved (path, device name).
    public event Action<string, string>? FileReceived;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? LastError { get; set; }

    partial void OnLastErrorChanged(string? value)
    {
        if (!string.IsNullOrEmpty(value)) Log.Warn("session", value);
    }

    /// Text you copy on this PC goes to connected devices; text they send lands on this PC's clipboard.
    [ObservableProperty]
    public partial bool ClipboardSync { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastClip))]
    public partial string? LastClipText { get; set; }

    [ObservableProperty]
    public partial string? LastClipCaption { get; set; }

    public bool HasLastClip => !string.IsNullOrEmpty(LastClipText);

    /// Raised on the UI thread after clipboard text arrived (device name, text).
    public event Action<string, string>? ClipReceived;

    partial void OnClipboardSyncChanged(bool value) => SaveSettings();

    /// Paired devices may shut down, restart, sleep or lock this PC.
    [ObservableProperty]
    public partial bool AllowPowerControl { get; set; }

    partial void OnAllowPowerControlChanged(bool value) => SaveSettings();

    /// Paired devices may ask for a screenshot of this PC.
    [ObservableProperty]
    public partial bool AllowScreenshots { get; set; }

    partial void OnAllowScreenshotsChanged(bool value) => SaveSettings();

    /// Paired devices get an alert when the GPU reaches this temperature (°C). 0 = off.
    [ObservableProperty]
    public partial int TempAlert { get; set; }

    partial void OnTempAlertChanged(int value) => SaveSettings();

    /// Last power command, shown in the window.
    [ObservableProperty]
    public partial string? LastPowerCommand { get; set; }

    public bool HasError => !string.IsNullOrEmpty(LastError);
    public bool HasDevices => Devices.Count > 0;
    public bool HasNoDevices => Devices.Count == 0;
    public bool HasTransfers => Transfers.Count > 0;
    public bool IsReady => _links.Count > 0;

    private volatile bool _quiet;
    /// Slows pings on every link while Bluetooth audio from a phone is playing.
    public void SetQuiet(bool on)
    {
        _quiet = on;
        foreach (var link in _links.Values.ToArray()) link.Quiet = on;
    }
    public string DropTitle => IsReady ? "Drop files here" : "Connect to a device first";
    public string DropHint => IsReady ? "Drag from File Explorer, or pick below" : "Files can be sent once a device shows “Connected”";
    public double DropOpacity => IsReady ? 1 : 0.6;

    private void Refresh()
    {
        OnPropertyChanged(nameof(HasDevices));
        OnPropertyChanged(nameof(HasNoDevices));
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(DropTitle));
        OnPropertyChanged(nameof(DropHint));
        OnPropertyChanged(nameof(DropOpacity));
    }

    // MARK: Lifecycle

    public async Task StartAsync()
    {
        Directory.CreateDirectory(ReceiveDirectory);
        Clipboard.ContentChanged += OnClipboardChanged;

        try
        {
            _listener = new StreamSocketListener();
            _listener.Control.KeepAlive = true;
            _listener.ConnectionReceived += OnConnectionReceived;
            await _listener.BindServiceNameAsync("");
            var port = ushort.Parse(_listener.Information.LocalPort);
            _service = new DnssdServiceInstance($"{DeviceName}.{Wire.ServiceType}.local",
                                                new HostName($"{Environment.MachineName}.local"), port);
            var result = await _service.RegisterStreamSocketListenerAsync(_listener);
            if (result.Status != DnssdRegistrationStatus.Success)
                LastError = $"Couldn't advertise this PC ({result.Status}). You can still connect to other devices from here.";
        }
        catch (Exception ex)
        {
            LastError = $"Couldn't start listening: {ex.Message}";
        }

        var aqs = $"System.Devices.AepService.ProtocolId:=\"{DnssdProtocolId}\" AND " +
                  $"System.Devices.Dnssd.Domain:=\"local\" AND " +
                  $"System.Devices.Dnssd.ServiceName:=\"{Wire.ServiceType}\"";
        _watcher = DeviceInformation.CreateWatcher(aqs,
            [InstanceNameKey, PortKey, IpKey, "System.Devices.Dnssd.HostName"],
            DeviceInformationKind.AssociationEndpointService);
        _watcher.Added += (_, info) => _ui.TryEnqueue(() => { _services[info.Id] = info; UpdateNearby(); });
        _watcher.Updated += (_, update) => _ui.TryEnqueue(() =>
        {
            if (_services.TryGetValue(update.Id, out var info)) { info.Update(update); UpdateNearby(); }
        });
        _watcher.Removed += (_, update) => _ui.TryEnqueue(() => { if (_services.Remove(update.Id)) UpdateNearby(); });
        _watcher.Start();
    }

    public void Dispose()
    {
        Clipboard.ContentChanged -= OnClipboardChanged;
        _alertTimer.Dispose();
        try { _watcher?.Stop(); } catch { }
        _service = null;
        _listener?.Dispose();
        foreach (var link in _links.Values) link.Dispose();
        _links.Clear();
    }

    public void ClearFinished()
    {
        foreach (var t in Transfers.Where(t => !t.IsActive).ToList()) Transfers.Remove(t);
    }

    /// Names of devices paired with "Always Allow".
    public IReadOnlySet<string> PairedNames
    {
        get { lock (_paired) return _paired.Values.ToHashSet(); }
    }

    /// This device will ask for the pairing code again next time.
    public void ForgetDevice(string name)
    {
        lock (_paired)
            foreach (var fp in _paired.Where(p => p.Value == name).Select(p => p.Key).ToList()) _paired.Remove(fp);
        SavePaired();
        OnPropertyChanged(nameof(PairedNames));
    }

    public void Disconnect(string name)
    {
        if (_links.TryGetValue(name, out var link)) Detach(link, name);
    }

    /// Every device will ask for the pairing code again.
    public void ForgetPairedDevices()
    {
        lock (_paired) _paired.Clear();
        SavePaired();
        OnPropertyChanged(nameof(PairedNames));
    }

    // MARK: Discovery

    private void UpdateNearby()
    {
        var found = new Dictionary<string, IPEndPoint>();
        foreach (var info in _services.Values)
        {
            var name = info.Properties.TryGetValue(InstanceNameKey, out var n) && n is string s && s.Length > 0 ? s : info.Name;
            if (string.IsNullOrEmpty(name) || name == DeviceName) continue;
            if (!info.Properties.TryGetValue(PortKey, out var p) || p is null) continue;
            if (!info.Properties.TryGetValue(IpKey, out var ips) || ips is not string[] list) continue;

            var address = list
                .Select(a => IPAddress.TryParse(a, out var ip) ? ip : null)
                .OfType<IPAddress>()
                .OrderBy(ip => ip.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                .FirstOrDefault();
            if (address is null) continue;

            if (!found.TryGetValue(name, out var existing) || existing.AddressFamily != AddressFamily.InterNetwork)
                found[name] = new IPEndPoint(address, Convert.ToUInt16(p));
        }
        _endpoints = found;

        foreach (var peer in Devices.ToList())
        {
            peer.IsNearby = found.ContainsKey(peer.Name);
            if (!peer.IsNearby) _autoInvited.Remove(peer.Name);
            Prune(peer);
        }
        foreach (var name in found.Keys.Order(StringComparer.CurrentCultureIgnoreCase))
        {
            var peer = Peer(name);
            peer.IsNearby = true;
            if (Wire.Precedes(DeviceName, name) && _autoInvited.Add(name)) Invite(peer);
        }
    }

    private DropPeer Peer(string name)
    {
        var peer = Devices.FirstOrDefault(p => p.Name == name);
        if (peer is null)
        {
            peer = new DropPeer(name);
            Devices.Add(peer);
        }
        return peer;
    }

    private void Prune(DropPeer peer)
    {
        if (!peer.IsNearby && !peer.IsConnected && !peer.IsConnecting) Devices.Remove(peer);
    }

    // MARK: Connecting

    public void Invite(DropPeer peer) => _ = InviteAsync(peer);

    private async Task InviteAsync(DropPeer peer)
    {
        if (peer.IsConnected || peer.IsConnecting || !_endpoints.TryGetValue(peer.Name, out var endpoint)) return;
        peer.IsConnecting = true;
        DropLink? link = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            var client = new TcpClient(endpoint.AddressFamily) { NoDelay = true };
            try { await client.ConnectAsync(endpoint, timeout.Token); }
            catch { client.Dispose(); throw; }

            link = DropLink.FromTcp(client);
            var connection = link;
            using (timeout.Token.Register(connection.Dispose))
            {
                var handshake = await link.HandshakeAsync(_identity, _identityPublic, DeviceName, timeout.Token);
                await ConfirmAsync(link, handshake);
            }
            Attach(link, peer.Name);
        }
        catch (Exception ex)
        {
            link?.Dispose();
            Report(ex, peer.Name);
        }
        finally
        {
            peer.IsConnecting = false;
            Prune(peer);
            Refresh();
        }
    }

    private async void OnConnectionReceived(StreamSocketListener sender, StreamSocketListenerConnectionReceivedEventArgs args)
    {
        var link = DropLink.FromSocket(args.Socket);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            Handshake handshake;
            using (timeout.Token.Register(link.Dispose))
            {
                handshake = await link.HandshakeAsync(_identity, _identityPublic, DeviceName, timeout.Token);
                await ConfirmAsync(link, handshake);
            }
            _ui.TryEnqueue(() => Attach(link, handshake.PeerName));
        }
        catch (Exception ex)
        {
            link.Dispose();
            _ui.TryEnqueue(() => Report(ex, null));
        }
    }

    /// Paired devices connect silently. Otherwise both users compare the code and allow.
    private async Task ConfirmAsync(DropLink link, Handshake handshake)
    {
        var answer = IsPaired(handshake.Fingerprint)
            ? InviteAnswer.AllowOnce
            : await OnUiAsync(() => InviteRequested is { } ask ? ask(handshake.PeerName, handshake.Code) : Task.FromResult(InviteAnswer.Decline));

        await link.SendAsync(answer == InviteAnswer.Decline ? FrameKind.Decline : FrameKind.Accept);
        if (answer == InviteAnswer.Decline) throw new OperationCanceledException();

        var reply = await link.ReadMessageAsync();
        if (reply.Kind != FrameKind.Accept) throw new DropDeclinedException(handshake.PeerName);
        if (answer == InviteAnswer.AlwaysAllow) Pair(handshake.Fingerprint, handshake.PeerName);
    }

    private void Report(Exception ex, string? dialedPeer)
    {
        switch (ex)
        {
            case DropDeclinedException or DropOutdatedException or DropTamperedException:
                LastError = ex.Message;
                break;
            case OperationCanceledException:
                break;
            default:
                if (dialedPeer is not null) LastError = $"Couldn't connect to {dialedPeer}: {ex.Message}";
                else Log.Warn("connect", $"Incoming connection failed: {ex.Message}");
                break;
        }
    }

    private void Attach(DropLink link, string name)
    {
        if (_links.TryGetValue(name, out var old) && old != link)
        {
            // Both sides dialed at once: keep the connection opened by the lower name.
            var iShouldDial = Wire.Precedes(DeviceName, name);
            if (link.IsOutgoing != iShouldDial && old.IsOutgoing == iShouldDial)
            {
                link.Dispose();
                return;
            }
            old.Dispose();
        }
        _links[name] = link;
        Log.Info("connect", $"{name} connected ({(link.IsOutgoing ? "dialed" : "incoming")}, " +
                            $"{(link.Fingerprint is { } f && IsPaired(f) ? "paired" : "allowed once")}, " +
                            $"supports: {(link.PeerCaps is { } c ? string.Join(",", c) : "unknown (older version)")})");
        var peer = Peer(name);
        peer.IsConnecting = false;
        peer.IsConnected = true;
        Refresh();
        _ = Task.Run(() => ReadLoopAsync(link, name));
        link.Quiet = _quiet;
        _ = Task.Run(link.HeartbeatAsync);
        // A device that just connected gets the last text copied here (it ignores copies it already has).
        if (ClipboardSync && _localClip is { } clip) _ = SendClipAsync(link, clip.Text, clip.Ts);
        // Paired devices learn this PC's MAC address, so they can wake it later.
        if (link.Fingerprint is { } fp && IsPaired(fp) && link.Supports("info")) _ = SendInfoAsync(link);
    }

    private async Task SendInfoAsync(DropLink link)
    {
        try
        {
            var (macs, bcast) = PowerControl.WakeInfo();
            await link.SendAsync(FrameKind.Info, new WireHeader { Name = DeviceName, Macs = macs, Bcast = bcast });
        }
        catch { }
    }

    private async Task HandlePowerAsync(DropLink link, string peer, WireHeader h)
    {
        var id = h.Id;
        string? refusal =
            link.Fingerprint is not { } fp || !IsPaired(fp) ? "Pair this device with “Always Allow” first."
            : !AllowPowerControl ? $"Power control is off on {DeviceName}. Turn it on in Grim › Settings."
            : !PowerControl.IsKnown(h.Name) ? $"Unknown command “{h.Name}”."
            : null;

        if (refusal is not null)
        {
            if (id is not null) await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = refusal });
            return;
        }

        var action = h.Name!;
        if (id is not null) await link.SendAsync(FrameKind.Done, new WireHeader { Id = id });
        if (PowerControl.IsSpeaker(action))
        {
            Log.Info("remote", $"{PowerControl.Describe(action)} requested by {peer}");
            _ui.TryEnqueue(() => SpeakerRequested?.Invoke(peer, action == "speaker"));
            return;
        }
        _ui.TryEnqueue(() => LastPowerCommand = $"{PowerControl.Describe(action)} · from {peer} · {DateTime.Now:t}");
        Log.Info("remote", $"{PowerControl.Describe(action)} requested by {peer}");
        // Give the reply time to leave before the PC goes down.
        await Task.Delay(1500);
        try { PowerControl.Run(action); }
        catch (Exception ex) { _ui.TryEnqueue(() => LastError = $"{PowerControl.Describe(action)} failed: {ex.Message}"); }
    }

    private bool IsTrusted(DropLink link) => link.Fingerprint is { } fp && IsPaired(fp);

    /// iPhone as this PC's microphone (PhoneMic.cs): start opens the virtual cable, stop closes it.
    private async Task HandleMicAsync(DropLink link, string peer, WireHeader h)
    {
        string? refusal;
        if (!IsTrusted(link)) refusal = "Pair this iPhone with “Always Allow” on the PC first.";
        else if (h.Name == "start") refusal = h.Rate is null or PhoneMic.SampleRate
            ? await Mic.StartAsync(peer, DeviceName)
            : $"Unsupported sample rate {h.Rate}. Update Grim on the iPhone.";
        else if (h.Name == "stop") { Mic.Stop(peer); refusal = null; }
        else refusal = $"Unknown command “{h.Name}”.";

        if (h.Id is not { } id) return;
        await link.SendAsync(refusal is null ? FrameKind.Done : FrameKind.Failed, new WireHeader { Id = id, Reason = refusal });
    }

    // MARK: Monitoring

    private async Task HandleStatsAsync(DropLink link, WireHeader h)
    {
        if (h.Id is not { } id) return;
        if (!IsTrusted(link))
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = "Pair this device with “Always Allow” first." });
            return;
        }
        var stats = await Task.Run(SystemMonitor.Read);
        await link.SendAsync(FrameKind.Done, new WireHeader { Id = id, Stats = stats });
    }

    private async Task HandleShotAsync(DropLink link, string peer, WireHeader h)
    {
        if (h.Id is not { } id) return;
        string? refusal =
            !IsTrusted(link) ? "Pair this device with “Always Allow” first."
            : !AllowScreenshots ? $"Screenshots are off on {DeviceName}. Turn them on in Grim › Settings."
            : ScreenCapture.IsLocked() ? $"{DeviceName} is locked. Unlock it first."
            : null;

        string path;
        if (refusal is null)
        {
            try { path = await ScreenCapture.CaptureAsync(); }
            catch (Exception ex) { refusal = ex.Message; path = ""; }
        }
        else path = "";

        if (refusal is not null)
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = refusal });
            return;
        }

        await link.SendAsync(FrameKind.Done, new WireHeader { Id = id, Name = Path.GetFileName(path) });
        Log.Info("remote", $"Screenshot sent to {peer}");
        _ui.TryEnqueue(async () =>
        {
            try { await Enqueue(peer, () => SendFileAsync(path, peer)); }
            finally { TryDelete(path); }
        });
    }

    private async Task HandleBoostAsync(DropLink link, WireHeader h)
    {
        if (h.Id is not { } id) return;
        string? refusal =
            !IsTrusted(link) ? "Pair this device with “Always Allow” first."
            : !AllowPowerControl ? $"Power control is off on {DeviceName}. Turn it on in Grim › Settings."
            : h.Name is not ("boost" or "reopen") ? $"Unknown Game Boost command “{h.Name}”."
            : null;
        if (refusal is not null)
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = refusal });
            return;
        }

        string result;
        try
        {
            result = await OnUiAsync(async () =>
            {
                if (h.Name == "boost") return await Boost.BoostNowAsync();
                var count = Boost.Closed.Count(c => c.CanReopen);
                await Boost.ReopenAsync();
                return Boost.Result ?? (count == 0 ? "Nothing to reopen." : "Done.");
            });
        }
        catch (Exception ex)
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = ex.Message });
            return;
        }
        await link.SendAsync(FrameKind.Done, new WireHeader { Id = id, Text = result });
        Log.Info("remote", $"Game Boost “{h.Name}” from a paired device: {result}");
    }

    // MARK: Browsing this PC's files

    private string? FilesRefusal(DropLink link) =>
        !IsTrusted(link) ? "Pair this device with “Always Allow” first."
        : !AllowFiles ? $"File access is off on {DeviceName}. Turn it on in Grim › Settings."
        : null;

    // MARK: Phone status (cached, so it shows after the phone leaves)

    private Dictionary<string, PhoneStatus>? _statuses;
    private Dictionary<string, PhoneStatus> Statuses => _statuses ??= LoadStatuses();

    /// Raised on the UI thread when a phone's status arrives.
    public event Action? StatusChanged;

    /// A phone running Grim in the background started ringing (name of the phone).
    public event Action<string>? IncomingCall;

    /// The phone asked to play (true) or stop (false) its audio through this PC.
    public event Action<string, bool>? SpeakerRequested;

    public IReadOnlyDictionary<string, PhoneStatus> PhoneStatuses => Statuses;

    private void SetStatus(string peer, PhoneStatus status)
    {
        status.Seen = DateTime.Now;
        _ui.TryEnqueue(() =>
        {
            var before = Statuses.TryGetValue(peer, out var old) ? old.Call : null;
            if (status.Call == "ringing" && before != "ringing") IncomingCall?.Invoke(peer);
            Statuses[peer] = status;
            SaveStatuses();
            StatusChanged?.Invoke();
        });
    }

    public void ForgetStatus(string peer)
    {
        if (Statuses.Remove(peer)) { SaveStatuses(); StatusChanged?.Invoke(); }
    }

    private static Dictionary<string, PhoneStatus> LoadStatuses()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, PhoneStatus>>(File.ReadAllText(AppPaths.File("device-status.json"))) ?? []; }
        catch { return []; }
    }

    private void SaveStatuses()
    {
        try { File.WriteAllText(AppPaths.File("device-status.json"), JsonSerializer.Serialize(Statuses)); } catch { }
    }

    // MARK: Searching a phone (Spotlight)

    public IEnumerable<string> SearchablePeers => _links.Where(l => l.Value.Knows("search")).Select(l => l.Key).ToList();

    /// Files in the phone's Library whose name contains the query (paths in Entry.Path).
    public async Task<List<FsEntry>> SearchRemoteAsync(string peer, string query, TimeSpan timeout)
    {
        var reply = await RequestAsync(peer, FrameKind.Search, new WireHeader { Name = query }, timeout);
        return reply.Entries ?? [];
    }

    // MARK: Browsing a phone's files (Grim on iPhone answers list / fetch)

    /// True when the connected device lets this PC browse its files (its hello lists "list").
    public bool CanBrowse(string peer) => _links.TryGetValue(peer, out var l) && l.PeerCaps?.Contains("list") == true;

    /// Lists a folder on the device ("" = where it starts). Paths use "/".
    public async Task<(string Path, List<FsEntry> Entries, string? Note)> ListRemoteAsync(string peer, string path)
    {
        var reply = await RequestAsync(peer, FrameKind.List, new WireHeader { Name = path }, TimeSpan.FromSeconds(20));
        return (reply.Path ?? path, reply.Entries ?? [], reply.Text);
    }

    /// Asks the device to send a file (folders come as .zip). It arrives like any received file.
    public async Task FetchRemoteAsync(string peer, string path)
    {
        await RequestAsync(peer, FrameKind.Fetch, new WireHeader { Name = path }, TimeSpan.FromSeconds(20));
        Log.Info("remote", $"Downloading “{path}” from {peer}");
    }

    /// Sends a request and waits for done (returned) or failed (thrown with the device's reason).
    private async Task<WireHeader> RequestAsync(string peer, FrameKind kind, WireHeader header, TimeSpan timeout)
    {
        if (!_links.TryGetValue(peer, out var link)) throw new InvalidOperationException($"{peer} isn't connected.");
        var id = Guid.NewGuid().ToString("N");
        header.Id = id;
        var reply = link.ExpectReply(id);
        await link.SendAsync(kind, header);
        if (await Task.WhenAny(reply, Task.Delay(timeout)) != reply)
        {
            link.Deliver(id, FrameKind.Failed, new WireHeader());          // drop the waiting slot
            throw new TimeoutException($"{peer} didn't answer. Update Grim on it.");
        }
        var (k, answer) = await reply;
        if (k != FrameKind.Done) throw new InvalidOperationException(answer.Reason ?? $"{peer} refused.");
        return answer;
    }

    private async Task HandleListAsync(DropLink link, WireHeader h)
    {
        if (h.Id is not { } id) return;
        if (FilesRefusal(link) is { } refusal)
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = refusal });
            return;
        }
        try
        {
            var roots = PcFiles.Roots(FilesEverywhere, ReceiveDirectory);
            if (string.IsNullOrEmpty(h.Name))
            {
                await link.SendAsync(FrameKind.Done, new WireHeader { Id = id, Path = "", Entries = roots });
                return;
            }
            if (PcFiles.Resolve(h.Name, roots) is not { } folder || !Directory.Exists(folder))
            {
                await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = "That folder isn't available." });
                return;
            }
            var (entries, note) = await Task.Run(() => PcFiles.List(folder));
            await link.SendAsync(FrameKind.Done, new WireHeader { Id = id, Path = folder, Entries = entries, Text = note });
        }
        catch (Exception ex)
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = ex.Message });
        }
    }

    private async Task HandleFetchAsync(DropLink link, string peer, WireHeader h)
    {
        if (h.Id is not { } id) return;
        var refusal = FilesRefusal(link);
        string? path = null;
        if (refusal is null)
        {
            path = PcFiles.Resolve(h.Name, PcFiles.Roots(FilesEverywhere, ReceiveDirectory));
            if (path is null || !(File.Exists(path) || Directory.Exists(path))) refusal = "That file isn't available.";
        }
        if (refusal is not null)
        {
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = id, Reason = refusal });
            return;
        }
        await link.SendAsync(FrameKind.Done, new WireHeader { Id = id, Name = System.IO.Path.GetFileName(path) });
        Log.Info("remote", $"File “{System.IO.Path.GetFileName(path)}” downloaded by {peer}");
        var target = path!;
        _ui.TryEnqueue(() => _ = SendPathAsync(target, [peer]));     // folders are zipped first
    }

    /// Every 10 s: if the GPU is at or above the alert temperature, tell paired devices (at most every 10 min).
    private void OnAlertTick(object? _)
    {
        var limit = TempAlert;
        if (limit <= 0 || DateTime.UtcNow - _lastTempAlert < TimeSpan.FromMinutes(10)) return;
        if (SystemMonitor.GpuTemperature() is not { } temp || temp < limit) return;
        _ui.TryEnqueue(() =>
        {
            var targets = _links.Values.Where(l => IsTrusted(l) && l.Supports("alert")).ToList();
            if (targets.Count == 0) return;
            _lastTempAlert = DateTime.UtcNow;
            Log.Info("alert", $"GPU at {temp:0}°C, alert sent to {targets.Count} device(s)");
            var alert = new WireHeader { Name = "GPU is hot", Text = $"{DeviceName}: GPU at {temp:0}°C (alert at {limit}°C)." };
            foreach (var target in targets) _ = SendQuietlyAsync(target, FrameKind.Alert, alert);
        });
    }

    private static async Task SendQuietlyAsync(DropLink link, FrameKind kind, WireHeader header)
    {
        try { await link.SendAsync(kind, header); } catch { }
    }

    private void Detach(DropLink link, string name)
    {
        link.Dispose();
        if (!_links.TryGetValue(name, out var current) || current != link) return;
        Mic.Stop(name);
        Log.Info("connect", $"{name} disconnected");
        _links.Remove(name);
        _sendQueues.Remove(name);
        var peer = Devices.FirstOrDefault(p => p.Name == name);
        if (peer is not null)
        {
            peer.IsConnected = false;
            Prune(peer);
        }
        Refresh();
    }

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
        catch { }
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

    // MARK: Sending

    public void Send(IEnumerable<string> paths)
    {
        var peers = _links.Keys.ToList();
        if (peers.Count == 0)
        {
            LastError = "No device is connected. Open Grim on the other device and wait for “Connected”.";
            return;
        }
        foreach (var path in paths) _ = SendPathAsync(path, peers);
    }

    /// Files go as they are; folders are zipped first and the temp zip is removed afterwards.
    private async Task SendPathAsync(string path, List<string> peers)
    {
        if (!Directory.Exists(path))
        {
            await Task.WhenAll(peers.Select(p => Enqueue(p, () => SendFileAsync(path, p))));
            return;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"Drop-{Guid.NewGuid():N}");
        var zip = Path.Combine(tempDir, Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) + ".zip");
        try
        {
            Directory.CreateDirectory(tempDir);
            await Task.Run(() => ZipFile.CreateFromDirectory(path, zip, CompressionLevel.Fastest, includeBaseDirectory: true));
            await Task.WhenAll(peers.Select(p => Enqueue(p, () => SendFileAsync(zip, p))));
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    /// Files to the same device go one after another.
    private Task Enqueue(string peer, Func<Task> job)
    {
        var previous = _sendQueues.GetValueOrDefault(peer) ?? Task.CompletedTask;
        var next = RunAfter(previous, job);
        _sendQueues[peer] = next;
        return next;

        static async Task RunAfter(Task previous, Func<Task> job)
        {
            try { await previous; } catch { }
            await job();
        }
    }

    private async Task SendFileAsync(string path, string peer)
    {
        long size = 0;
        try { size = new FileInfo(path).Length; } catch { }
        var transfer = new DropTransfer(Path.GetFileName(path), peer, sending: true, size) { FilePath = path };
        Transfers.Insert(0, transfer);
        _ = LoadThumbnailAsync(transfer, path);

        if (!_links.TryGetValue(peer, out var link)) { transfer.Fail("Not connected."); return; }

        FileStream file;
        try { file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, Wire.ChunkSize, useAsync: true); }
        catch (Exception ex) { transfer.Fail(ex is FileNotFoundException ? "File not found." : ex.Message); return; }

        try
        {
            await using (file)
                await Task.Run(() => StreamAsync(link, file, transfer));
            transfer.Complete();
        }
        catch (DropRejectedException ex)
        {
            transfer.Fail(ex.Message);                // the connection is still fine
        }
        catch (Exception ex)
        {
            transfer.Fail(transfer.Cancellation.IsCancellationRequested ? "Cancelled." : ex.Message);
            Detach(link, peer);
        }
    }

    /// Stops a transfer. The protocol has no cancel message, so the connection is closed (the other side
    /// discards the partial file) and opened again right away; paired devices reconnect silently.
    public void CancelTransfer(DropTransfer transfer)
    {
        if (!transfer.IsActive) return;
        transfer.Cancellation.Cancel();
        transfer.Fail("Cancelled.");
        if (_links.TryGetValue(transfer.Peer, out var link)) Detach(link, transfer.Peer);
        _ = ReconnectAsync(transfer.Peer);
    }

    private async Task ReconnectAsync(string name)
    {
        await Task.Delay(1000);
        if (!_links.ContainsKey(name) && _endpoints.ContainsKey(name)) Invite(Peer(name));
    }

    private static async Task LoadThumbnailAsync(DropTransfer transfer, string path)
    {
        if (await Thumbnails.ForFileAsync(path) is { } thumb) transfer.Thumbnail = thumb;
    }

    /// offer → ready/reject → data… → end(sha256) → done/failed
    private async Task StreamAsync(DropLink link, FileStream file, DropTransfer transfer)
    {
        var id = Guid.NewGuid().ToString();
        var size = file.Length;

        var offerReply = link.ExpectReply(id);
        await link.SendAsync(FrameKind.Offer, new WireHeader { Name = transfer.Name, Size = size, Id = id });
        var (answer, answerHeader) = await offerReply;
        if (answer != FrameKind.Ready) throw new DropRejectedException(answerHeader.Reason ?? "The other device refused the file.");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[Wire.ChunkSize];
        long sent = 0;
        var clock = Stopwatch.StartNew();
        long lastReport = -1000;
        while (sent < size)
        {
            transfer.Cancellation.Token.ThrowIfCancellationRequested();
            var n = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, size - sent)));
            if (n == 0) throw new EndOfStreamException("The file got shorter while sending.");
            hash.AppendData(buffer, 0, n);
            await link.SendDataAsync(buffer.AsMemory(0, n));
            sent += n;
            if (clock.ElapsedMilliseconds - lastReport >= 100)
            {
                lastReport = clock.ElapsedMilliseconds;
                var f = (double)sent / size;
                _ui.TryEnqueue(() => transfer.Report(f));
            }
        }

        var endReply = link.ExpectReply(id);
        await link.SendAsync(FrameKind.End, new WireHeader { Id = id, Sha = Convert.ToHexStringLower(hash.GetHashAndReset()) });
        var (result, resultHeader) = await endReply;
        if (result != FrameKind.Done) throw new DropRejectedException(resultHeader.Reason ?? "The other device couldn't save the file.");
    }

    // MARK: Receiving (background)

    private sealed class Incoming(string id, string name, long size, DropTransfer transfer, string part, FileStream file)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public long Size { get; } = size;
        public DropTransfer Transfer { get; } = transfer;
        public string Part { get; } = part;
        public FileStream File { get; } = file;
        public IncrementalHash Hash { get; } = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public long Received { get; set; }
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public long LastReport { get; set; } = -1000;
    }

    private async Task ReadLoopAsync(DropLink link, string peer)
    {
        Incoming? incoming = null;
        try
        {
            while (true)
            {
                var message = await link.ReadMessageAsync();
                switch (message.Kind)
                {
                    case FrameKind.Offer:
                    {
                        var h = message.Header;
                        if (incoming is not null || h.Id is not { Length: > 0 } id || h.Name is not { Length: > 0 } name
                            || h.Size is not long size || size < 0)
                            throw new InvalidDataException("Bad offer.");
                        incoming = await BeginReceivingAsync(link, id, name, size, peer);
                        break;
                    }

                    case FrameKind.Data:
                    {
                        if (incoming is null) throw new InvalidDataException("Unexpected data.");
                        incoming.Received += message.Data.Length;
                        if (incoming.Received > incoming.Size) throw new InvalidDataException("Too much data.");
                        await incoming.File.WriteAsync(message.Data);
                        incoming.Hash.AppendData(message.Data.Span);
                        if (incoming.Clock.ElapsedMilliseconds - incoming.LastReport >= 100)
                        {
                            incoming.LastReport = incoming.Clock.ElapsedMilliseconds;
                            var f = (double)incoming.Received / Math.Max(incoming.Size, 1);
                            var t = incoming.Transfer;
                            _ui.TryEnqueue(() => t.Report(f));
                        }
                        break;
                    }

                    case FrameKind.End:
                    {
                        if (incoming is null || message.Header.Id != incoming.Id) throw new InvalidDataException("Unexpected end.");
                        var file = incoming;
                        incoming = null;
                        await EndReceivingAsync(link, file, message.Header.Sha);
                        break;
                    }

                    case FrameKind.Clip:
                    {
                        if (message.Header.Text is not { } clipText) throw new InvalidDataException("Bad clip.");
                        var clipTs = message.Header.Ts;
                        _ui.TryEnqueue(() => ReceiveClip(clipText, peer, clipTs));
                        if (message.Header.Id is { } clipId) await link.SendAsync(FrameKind.Done, new WireHeader { Id = clipId });
                        break;
                    }

                    case FrameKind.Power:
                        await HandlePowerAsync(link, peer, message.Header);
                        break;

                    case FrameKind.Stats:
                        await HandleStatsAsync(link, message.Header);
                        break;

                    case FrameKind.Shot:
                        await HandleShotAsync(link, peer, message.Header);
                        break;

                    case FrameKind.Boost:
                        await HandleBoostAsync(link, message.Header);
                        break;

                    case FrameKind.List:
                        await HandleListAsync(link, message.Header);
                        break;

                    case FrameKind.Fetch:
                        await HandleFetchAsync(link, peer, message.Header);
                        break;

                    case FrameKind.Status:
                        if (message.Header.Phone is { } status) SetStatus(peer, status);
                        break;

                    case FrameKind.Mic:
                        await HandleMicAsync(link, peer, message.Header);
                        break;

                    case FrameKind.Audio:
                        Mic.Feed(peer, message.Data.Span);
                        break;

                    case FrameKind.Ready or FrameKind.Reject or FrameKind.Done or FrameKind.Failed:
                        if (message.Header.Id is { } replyId) link.Deliver(replyId, message.Kind, message.Header);
                        break;

                    default:
                        break;                                  // ping and anything unknown
                }
            }
        }
        catch (Exception ex)
        {
            if (incoming is not null)
            {
                await incoming.File.DisposeAsync();
                incoming.Hash.Dispose();
                TryDelete(incoming.Part);
                var t = incoming.Transfer;
                var message = ex.Message;
                _ui.TryEnqueue(() => t.Fail(message));
            }
        }
        _ui.TryEnqueue(() => Detach(link, peer));
    }

    private async Task<Incoming?> BeginReceivingAsync(DropLink link, string id, string name, long size, string peer)
    {
        Directory.CreateDirectory(ReceiveDirectory);
        if (!HasRoom(size))
        {
            await link.SendAsync(FrameKind.Reject, new WireHeader { Id = id, Reason = $"Not enough free space on {DeviceName}." });
            _ui.TryEnqueue(() =>
            {
                var t = new DropTransfer(name, peer, sending: false, size);
                Transfers.Insert(0, t);
                t.Fail("Not enough free space.");
            });
            return null;
        }

        var part = Path.Combine(ReceiveDirectory, $".drop-{Guid.NewGuid():N}.part");
        FileStream stream;
        try { stream = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true); }
        catch (Exception ex)
        {
            await link.SendAsync(FrameKind.Reject, new WireHeader { Id = id, Reason = $"{DeviceName} couldn't create the file: {ex.Message}" });
            return null;
        }

        var transfer = await OnUiAsync(() =>
        {
            var t = new DropTransfer(name, peer, sending: false, size);
            Transfers.Insert(0, t);
            return Task.FromResult(t);
        });
        await link.SendAsync(FrameKind.Ready, new WireHeader { Id = id });
        return new Incoming(id, name, size, transfer, part, stream);
    }

    private async Task EndReceivingAsync(DropLink link, Incoming file, string? sha)
    {
        await file.File.DisposeAsync();
        var digest = Convert.ToHexStringLower(file.Hash.GetHashAndReset());
        file.Hash.Dispose();

        string? failure = null;
        string? saved = null;
        if (file.Received != file.Size || !string.Equals(digest, sha, StringComparison.OrdinalIgnoreCase))
            failure = "The file was damaged in transit.";
        else
            try { saved = Store(file.Part, file.Name, ReceiveDirectory); }
            catch (Exception ex) { failure = ex.Message; }

        if (failure is not null)
        {
            TryDelete(file.Part);
            _ui.TryEnqueue(() => file.Transfer.Fail(failure));
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = file.Id, Reason = $"{DeviceName}: {failure}" });
        }
        else
        {
            _ui.TryEnqueue(() =>
            {
                file.Transfer.FilePath = saved;
                file.Transfer.Complete();
                _ = LoadThumbnailAsync(file.Transfer, saved!);
                FileReceived?.Invoke(saved!, file.Transfer.Peer);
            });
            await link.SendAsync(FrameKind.Done, new WireHeader { Id = file.Id });
        }
    }

    private bool HasRoom(long size)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(ReceiveDirectory));
            return root is null || new DriveInfo(root).AvailableFreeSpace > size + SpaceMargin;
        }
        catch { return true; }
    }

    /// Moves a received temp file into `dir`, never overwriting.
    private static string Store(string part, string rawName, string dir)
    {
        var name = rawName.Replace('\\', '/').Split('/').Last();
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
        name = name.Trim().TrimEnd('.');
        if (name.Length == 0) name = "file";

        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        var dest = Path.Combine(dir, name);
        for (var n = 2; File.Exists(dest) || Directory.Exists(dest); n++)
            dest = Path.Combine(dir, $"{stem} {n}{ext}");
        File.Move(part, dest);
        return dest;
    }

    // MARK: Helpers

    private Task<T> OnUiAsync<T>(Func<Task<T>> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = _ui.TryEnqueue(async () =>
        {
            try { tcs.SetResult(await work()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        if (!queued) tcs.SetException(new InvalidOperationException("The window is closed."));
        return tcs.Task;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }

    private bool IsPaired(string fingerprint)
    {
        lock (_paired) return _paired.ContainsKey(fingerprint);
    }

    private void Pair(string fingerprint, string name)
    {
        lock (_paired) _paired[fingerprint] = name;
        SavePaired();
    }

    private sealed class Settings
    {
        public bool ClipboardSync { get; set; } = true;
        public bool AllowPowerControl { get; set; }
        public bool AllowScreenshots { get; set; }
        public int TempAlert { get; set; } = 85;
        public bool Notifications { get; set; } = true;
        public string? Theme { get; set; }
        public bool AllowFiles { get; set; }
        public bool Onboarded { get; set; }
        public bool FilesEverywhere { get; set; }
        public string? ReceiveDirectory { get; set; }
    }

    private Settings LoadSettings()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(_settingsFile)) ?? new(); }
        catch { return new(); }
    }

    private void SaveSettings()
    {
        if (_settingsFile is null) return;              // still inside the constructor
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsFile)!);
            File.WriteAllText(_settingsFile, JsonSerializer.Serialize(new Settings
            {
                ClipboardSync = ClipboardSync, AllowPowerControl = AllowPowerControl,
                AllowScreenshots = AllowScreenshots, TempAlert = TempAlert, Notifications = Notifications, Theme = Theme, AllowFiles = AllowFiles, FilesEverywhere = FilesEverywhere, Onboarded = Onboarded,
                ReceiveDirectory = ReceiveDirectory == DefaultReceiveDirectory ? null : ReceiveDirectory,
            }));
        }
        catch { }
    }

    private Dictionary<string, string> LoadPaired()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_pairedFile)) ?? new(); }
        catch { return new(); }
    }

    private void SavePaired()
    {
        try
        {
            string json;
            lock (_paired) json = JsonSerializer.Serialize(_paired);
            Directory.CreateDirectory(Path.GetDirectoryName(_pairedFile)!);
            File.WriteAllText(_pairedFile, json);
        }
        catch { }
    }
}
