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
using SocketError = System.Net.Sockets.SocketError;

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
    /// The address each device was last dialed at by itself; a new address (Grim reopened there) dials again.
    private readonly Dictionary<string, IPEndPoint> _autoInvited = new();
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
        var settingsFile = Path.Combine(appData, "settings.json");
        var settings = LoadSettings(settingsFile);
        ClipboardSync = settings.ClipboardSync;
        AllowPowerControl = settings.AllowPowerControl;
        AllowScreenshots = settings.AllowScreenshots;
        TempAlert = settings.TempAlert;
        Notifications = settings.Notifications;
        Theme = settings.Theme is "black" ? "black" : "dark";
        Accent = Accents.Known(settings.Accent);
        Sidebar = SidebarLayout.Known(settings.Sidebar);
        Home = SidebarLayout.Known(settings.Home);
        ProfileName = settings.Name;
        AllowFiles = settings.AllowFiles;
        Onboarded = settings.Onboarded;
        FilesEverywhere = settings.FilesEverywhere;
        if (settings.ReceiveDirectory is { Length: > 0 } dir && Directory.Exists(dir)) ReceiveDirectory = dir;
        _settingsFile = settingsFile;   // only now: setting the values above calls SaveSettings, which would save a half-loaded state
        Boost = new GameBoost(ui);
        Countdowns = new Countdowns(run => ui.TryEnqueue(() => run()));
        SetUpCountdowns();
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

    /// The accent colour's name (Accents.cs, Web\accents.css). "violet" is the default.
    [ObservableProperty]
    public partial string Accent { get; set; }

    partial void OnAccentChanged(string value) => SaveSettings();

    /// The name in the account view. Null: never chosen, "": back to the Windows name, which other PCs get to know as well.
    [ObservableProperty]
    public partial string? ProfileName { get; set; }

    partial void OnProfileNameChanged(string? value) => SaveSettings();

    /// The sidebar's order and groups (SidebarLayout.cs). "" is the default order, without groups.
    [ObservableProperty]
    public partial string Sidebar { get; set; }

    partial void OnSidebarChanged(string value) => SaveSettings();

    /// Home's cards, in their order and with their sizes (Web\js\board.js). "" is the Home that Grim starts with.
    [ObservableProperty]
    public partial string Home { get; set; }

    partial void OnHomeChanged(string value) => SaveSettings();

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
    public Countdowns Countdowns { get; }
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
        Countdowns.Dispose();
        try { _watcher?.Stop(); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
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
            if (!Wire.Precedes(DeviceName, name)) continue;
            if (_autoInvited.TryGetValue(name, out var dialed) && dialed.Equals(found[name])) continue;
            _autoInvited[name] = found[name];
            Invite(peer, automatic: true);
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

    /// automatic: nobody pressed Connect, so an unreachable device is only logged.
    public void Invite(DropPeer peer, bool automatic = false) => _ = InviteAsync(peer, automatic);

    private const int DialAttempts = 4;

    /// Grim on the iPhone listens on a new port each time it opens, and Windows can keep the old one for a few
    /// seconds, which then refuses the connection. So a refused dial waits and tries the latest address again.
    private async Task<TcpClient?> DialAsync(DropPeer peer, IPEndPoint endpoint, CancellationToken token)
    {
        for (var attempt = 1; ; attempt++)
        {
            var client = new TcpClient(endpoint.AddressFamily) { NoDelay = true };
            try
            {
                await client.ConnectAsync(endpoint, token);
                return client;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused && attempt < DialAttempts)
            {
                client.Dispose();
            }
            catch { client.Dispose(); throw; }

            await Task.Delay(1500, token);
            if (_links.ContainsKey(peer.Name)) return null;           // it connected to this PC meanwhile
            if (_endpoints.TryGetValue(peer.Name, out var latest)) endpoint = latest;
        }
    }

    private async Task InviteAsync(DropPeer peer, bool automatic)
    {
        if (peer.IsConnected || peer.IsConnecting || !_endpoints.TryGetValue(peer.Name, out var endpoint)) return;
        peer.IsConnecting = true;
        DropLink? link = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            if (await DialAsync(peer, endpoint, timeout.Token) is not { } client) return;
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
            Report(ex, peer.Name, automatic);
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

    private void Report(Exception ex, string? dialedPeer, bool automatic = false)
    {
        switch (ex)
        {
            case DropDeclinedException or DropOutdatedException or DropTamperedException:
                LastError = ex.Message;
                break;
            case OperationCanceledException:
                break;
            case SocketException when dialedPeer is not null && automatic:
                Log.Warn("connect", $"{dialedPeer} is nearby but can't be reached: {ex.Message}");
                break;
            case SocketException { SocketErrorCode: SocketError.ConnectionRefused } when dialedPeer is not null:
                LastError = $"Grim isn't open on {dialedPeer}. Open it there, keep the screen on, and try again.";
                break;
            case SocketException { SocketErrorCode: SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable }
                when dialedPeer is not null:
                LastError = $"Can't reach {dialedPeer}. Check that both are on the same Wi-Fi and Grim is open there.";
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
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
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
        if (action == "cancel") _ui.TryEnqueue(() => ShutdownCancelled?.Invoke());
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
        try { File.Delete(path); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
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
        public string? Accent { get; set; }
        public string? Sidebar { get; set; }
        public string? Home { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Name { get; set; }
        public bool AllowFiles { get; set; }
        public bool Onboarded { get; set; }
        public bool FilesEverywhere { get; set; }
        public string? ReceiveDirectory { get; set; }
    }

    private static Settings LoadSettings(string file)
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(file)) ?? new(); }
        catch { return new(); }
    }

    private void SaveSettings()
    {
        if (_settingsFile is null) return;              // still loading, in the constructor
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsFile)!);
            File.WriteAllText(_settingsFile, JsonSerializer.Serialize(new Settings
            {
                ClipboardSync = ClipboardSync, AllowPowerControl = AllowPowerControl,
                AllowScreenshots = AllowScreenshots, TempAlert = TempAlert, Notifications = Notifications, Theme = Theme, Accent = Accent, Sidebar = Sidebar, Home = Home, Name = ProfileName, AllowFiles = AllowFiles, FilesEverywhere = FilesEverywhere, Onboarded = Onboarded,
                ReceiveDirectory = ReceiveDirectory == DefaultReceiveDirectory ? null : ReceiveDirectory,
            }));
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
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
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }
}
