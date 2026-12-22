using Microsoft.UI.Dispatching;
using System.Text.Json;
using Windows.Devices.Enumeration;
using Windows.Media.Audio;

namespace Drop;

/// Experimental: the PC becomes a Bluetooth speaker for a paired phone (Windows 10 2004+ "Audio Playback Connection").
/// The phone's media audio (music, videos, Discord) then plays through the PC's output, e.g. a headset on the PC,
/// mixed with the PC's own sound. Calls don't come through (that needs the phone-call Bluetooth profile, not this one).
/// The phone has to be paired with Windows once (Settings › Bluetooth & devices).
public sealed class PhoneSpeaker : IDisposable
{
    private readonly DispatcherQueue _ui;
    private readonly string _file = AppPaths.File("phone-speaker.json");
    private readonly DeviceWatcher? _watcher;
    private readonly Dictionary<string, string> _devices = new();       // id → name
    private AudioPlaybackConnection? _connection;
    private Config _config;

    public sealed class Config
    {
        public string? LastDevice { get; set; }
        public bool AutoConnect { get; set; }
    }

    public PhoneSpeaker(DispatcherQueue ui)
    {
        _ui = ui;
        try { _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(_file)) ?? new(); }
        catch { _config = new(); }
        try
        {
            _watcher = DeviceInformation.CreateWatcher(AudioPlaybackConnection.GetDeviceSelector());
            _watcher.Added += (w, d) => _ui.TryEnqueue(() =>
            {
                _devices[d.Id] = d.Name;
                Changed?.Invoke();
                if (_config.AutoConnect && d.Id == _config.LastDevice && _connection is null) _ = ConnectAsync(d.Id);
            });
            _watcher.Removed += (_, d) => _ui.TryEnqueue(() => { _devices.Remove(d.Id); Changed?.Invoke(); });
            _watcher.Updated += (_, d) => { };
            _watcher.Start();
            Supported = true;
        }
        catch (Exception ex)
        {
            Supported = false;
            Log.Warn("speaker", $"Audio Playback Connection isn't available: {ex.Message}");
        }
    }

    public event Action? Changed;
    public bool Supported { get; }
    public IReadOnlyDictionary<string, string> Devices => _devices;
    public string? ConnectedId { get; private set; }
    public string? ConnectedName => ConnectedId is { } id && _devices.TryGetValue(id, out var n) ? n : null;
    public string? Status { get; private set; }
    public bool Busy { get; private set; }
    public string? LastDevice => _config.LastDevice;
    public bool AutoConnect
    {
        get => _config.AutoConnect;
        set { _config.AutoConnect = value; Save(); Changed?.Invoke(); }
    }

    /// Asked from the iPhone: the paired Bluetooth device whose name matches the Grim device, else the last one used.
    public Task ConnectByNameAsync(string peer)
    {
        var id = _devices.FirstOrDefault(d => string.Equals(d.Value, peer, StringComparison.OrdinalIgnoreCase)).Key
                 ?? _devices.FirstOrDefault(d => d.Value.Contains(peer, StringComparison.OrdinalIgnoreCase) || peer.Contains(d.Value, StringComparison.OrdinalIgnoreCase)).Key
                 ?? (_config.LastDevice is { } last && _devices.ContainsKey(last) ? last : null)
                 ?? (_devices.Count == 1 ? _devices.Keys.First() : null);
        if (id is null)
        {
            Set($"Pair “{peer}” with Windows first: Settings › Bluetooth & devices › Add device.");
            return Task.CompletedTask;
        }
        return ConnectAsync(id);
    }

    public async Task ConnectAsync(string id)
    {
        if (Busy) return;
        Disconnect(quiet: true);
        Busy = true;
        Set("Connecting…");
        try
        {
            var connection = AudioPlaybackConnection.TryCreateFromId(id)
                             ?? throw new InvalidOperationException("Windows couldn't use this device as an audio source.");
            connection.StateChanged += (c, _) => _ui.TryEnqueue(() =>
            {
                if (c.State == AudioPlaybackConnectionState.Closed && ReferenceEquals(c, _connection))
                {
                    Disconnect(quiet: true);
                    Set("Disconnected.");
                }
            });
            await connection.StartAsync();
            var result = await connection.OpenAsync();
            if (result.Status != AudioPlaybackConnectionOpenResultStatus.Success)
            {
                connection.Dispose();
                throw new InvalidOperationException(result.Status switch
                {
                    AudioPlaybackConnectionOpenResultStatus.RequestTimedOut => "The phone didn't answer. Turn on its Bluetooth and keep it near the PC.",
                    AudioPlaybackConnectionOpenResultStatus.DeniedBySystem => "Windows refused the connection (Bluetooth off or busy).",
                    _ => $"Couldn't connect ({result.Status}).",
                });
            }
            _connection = connection;
            ConnectedId = id;
            _config.LastDevice = id;
            Save();
            Set($"Playing {ConnectedName ?? "the phone"}'s audio on this PC.");
            Log.Info("speaker", $"Connected to {ConnectedName}");
        }
        catch (Exception ex)
        {
            Set(ex.Message);
            Log.Warn("speaker", ex.Message);
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
    }

    public void Disconnect(bool quiet = false)
    {
        if (_connection is null) return;
        try { _connection.Dispose(); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        _connection = null;
        ConnectedId = null;
        if (!quiet) Set("Stopped.");
        Changed?.Invoke();
    }

    private void Set(string status)
    {
        Status = status;
        Changed?.Invoke();
    }

    private void Save()
    {
        try { File.WriteAllText(_file, JsonSerializer.Serialize(_config)); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    public void Dispose()
    {
        Disconnect(quiet: true);
        try { _watcher?.Stop(); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }
}
