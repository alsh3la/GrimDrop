using System.Text.Json;

namespace Drop;

/// The Remote page: this PC's screen in a browser, such as on the iPhone. TailRemote.cs does it; this is when it is on, for how long and who is told.
public sealed class RemoteControl : IDisposable
{
    public sealed record Guest(string Id, string Name, bool Direct, bool Relayed, DateTime Since);

    private readonly string _file, _folder;
    private readonly Action<Action> _ui;
    private readonly TailRemote _host = new();
    private readonly SemaphoreSlim _one = new(1, 1), _wake = new(0, 1);
    private readonly CancellationTokenSource _end = new();
    private readonly RemoteRules.Config _config;
    private Dictionary<string, string> _names = [];
    private DateTime _alone = DateTime.Now;
    private DateTime? _lockAt;
    private bool _paused, _shown;
    private string _last = "";

    /// Everything happens on the thread `ui` runs things on; only the waiting is elsewhere.
    public RemoteControl(string file, string folder, Action<Action> ui)
    {
        (_file, _folder, _ui) = (file, folder, ui);
        try { _config = JsonSerializer.Deserialize<RemoteRules.Config>(File.ReadAllText(file)) ?? new(); }
        catch { _config = new(); }
        if (!RemoteRules.PortAllowed(_config.Port)) _config.Port = RemoteRules.DefaultPort;
    }

    public event Action? Changed;
    public event Action<string, string>? Notice;
    public Func<bool>? Game { get; set; }
    public Action? Lock { get; set; }

    public RemoteRules.Config Settings => _config;
    public string? Version { get; private set; }
    public bool Installed => Version is not null;
    /// null while it's off.
    public RemoteRules.Status? Status { get; private set; }
    public bool On => Status is not null;
    public IReadOnlyList<Guest> Guests { get; private set; } = [];
    public List<RemoteRules.Trusted> Trusted { get; private set; } = [];
    /// "fetching", "installing", "on", "off" or "changing" while it works.
    public string? Busy { get; private set; }
    public double Progress { get; private set; }
    public string? Problem { get; private set; }
    public string? Update { get; private set; }
    public bool Paused => _paused;
    /// When it turns off by itself, if nobody connects before.
    public DateTime? OffAt => On && !Status!.Service && Guests.Count == 0 && _config.OffAfter > 0 ? _alone.AddMinutes(_config.OffAfter) : null;

    public void Start() => _ = LoopAsync();

    /// The page is open: look more often.
    public void Show(bool shown)
    {
        _shown = shown;
        if (shown) { Look(); _ = LookForUpdateAsync(); }
    }

    private void Look() { if (_wake.CurrentCount == 0) try { _wake.Release(); } catch (SemaphoreFullException) { } }

    private async Task LoopAsync()
    {
        try
        {
            await RefreshAsync();
            if (_config.WithGrim && Installed && !On) await TurnAsync(true);
            while (!_end.IsCancellationRequested)
            {
                await _wake.WaitAsync(TimeSpan.FromSeconds(On || _shown || _paused ? 3 : 30), _end.Token);
                if (Busy is not null) continue;
                await RefreshAsync();
                await DecideAsync();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("remote", "The remote control stopped looking", ex); }
    }

    // MARK: How it is

    public async Task RefreshAsync()
    {
        var found = await Task.Run(TailRemote.Find);
        var status = found is null ? null : await _host.StatusAsync();
        if (status is { Guests.Count: > 0 } && status.Guests.Any(g => g.Peer != "" && !_names.ContainsKey(g.Peer)))
        {
            _names = await Task.Run(TailRemote.NamesAsync);
            foreach (var g in status.Guests) if (g.Peer != "") _names.TryAdd(g.Peer, "");      // asked once
        }
        var trusted = _shown && status is { Wifi.On: true } ? await _host.TrustedAsync() : status is { Wifi.On: true } ? Trusted : [];
        if (_end.IsCancellationRequested) return;
        _ui(() =>
        {
            Version = found?.Version;
            var (was, wasOn) = (Guests, On);
            Status = status;
            Trusted = trusted;
            if (Busy is null && status is not null && (_config.Wifi != status.Wifi.On || _config.Port != status.Wifi.Port))      // changed in TailRemote's own window
            {
                (_config.Wifi, _config.Port) = (status.Wifi.On, status.Wifi.Port);
                Save();
            }
            Guests = [.. (status?.Guests ?? []).Select(g => new Guest(g.Id, NameOf(g), g.Direct, g.Relayed, was.FirstOrDefault(w => w.Id == g.Id)?.Since ?? DateTime.Now))];
            if (Guests.Count > 0 || !wasOn) _alone = DateTime.Now;
            Tell(was);
            Raise();
        });
    }

    private string NameOf(RemoteRules.Guest g) => g.Direct ? "A device on your Wi-Fi" : _names.GetValueOrDefault(g.Peer) is { Length: > 0 } name ? name : "A device in your Tailscale";

    private void Tell(IReadOnlyList<Guest> was)
    {
        foreach (var g in Guests.Where(g => was.All(w => w.Id != g.Id)))
        {
            Log.Info("remote", g.Direct ? "A device on the home network connected" : "A device connected");
            // A browser that lost the connection for a moment comes back as a new one.
            if (_config.Tell && !_gone.Remove(g.Name)) Notice?.Invoke($"{g.Name} is connected", "It sees this PC's screen and can control it.");
        }
        foreach (var w in was.Where(w => Guests.All(g => g.Id != w.Id)))
        {
            Log.Info("remote", "A device left");
            _gone[w.Name] = DateTime.Now;
        }
        if (was.Count > 0 && Guests.Count == 0 && On) _lockAt = DateTime.Now.AddSeconds(10);
        if (Guests.Count > 0) _lockAt = null;
        foreach (var (name, at) in _gone.ToList())
            if (Guests.Any(g => g.Name == name)) _gone.Remove(name);
            else if (DateTime.Now - at > TimeSpan.FromSeconds(10))
            {
                _gone.Remove(name);
                if (_config.Tell) Notice?.Invoke($"{name} left", "It no longer sees this PC's screen.");
            }
    }

    private readonly Dictionary<string, DateTime> _gone = [];

    private async Task DecideAsync()
    {
        if (_lockAt is { } at && DateTime.Now >= at)
        {
            _lockAt = null;
            if (_config.LockAfter && Guests.Count == 0) { Log.Info("remote", "Locked after the last device left"); Lock?.Invoke(); }
        }
        switch (RemoteRules.Next(_config, On, Status?.Service == true, Guests.Count, Game?.Invoke() == true, _paused, DateTime.Now - _alone))
        {
            case RemoteRules.Do.TurnOff: await TurnAsync(false); _alone = DateTime.Now; if (!On) Notice?.Invoke("Remote control is off", "Nobody was connected for a while."); break;
            case RemoteRules.Do.Pause: await TurnAsync(false); _paused = !On; Raise(); break;
            case RemoteRules.Do.Resume: await TurnAsync(true); break;
        }
    }

    /// Only when something on the page changes, not at every look.
    private void Raise()
    {
        var now = JsonSerializer.Serialize(new { Version, Status, Guests, Trusted, Busy, Progress = (int)(Progress * 50), Problem, Update, _paused, OffAt, _config });
        if (now == _last) return;
        _last = now;
        Changed?.Invoke();
    }

    // MARK: What the page asks for

    /// One thing at a time. A problem is shown on the page, and Windows' question answered with No is none.
    private async Task WorkAsync(string busy, Func<Task> work)
    {
        if (!await _one.WaitAsync(0)) return;
        try
        {
            (Busy, Problem, Progress) = (busy, null, 0);
            Raise();
            await Task.Run(work);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Warn("remote", $"{busy}: {ex.GetType().Name}");
            Problem = ex is System.Net.Http.HttpRequestException ? "GitHub can't be reached right now. Check the internet and try again." : ex.Message;
        }
        finally
        {
            Busy = null;
            _one.Release();
            await RefreshAsync();
            _ui(Raise);
        }
    }

    /// Also updates it. Afterwards it is as it was: a first install stays off.
    public Task InstallAsync()
    {
        var (first, on, service) = (!Installed, On, Status?.Service == true);
        return WorkAsync("fetching", async () =>
        {
            await TailRemote.InstallAsync(_folder, service, p => _ui(() => { Progress = p; Raise(); }), () => _ui(() => { Busy = "installing"; Raise(); }), _end.Token);
            Update = null;
            // The installer starts it. Without Tailscale it would open to the home network, which nobody asked for.
            if (first && _config.Wifi is null) _config.Wifi = false;
            Save();
            if (_config.Wifi == false) await TailRemote.CommandAsync("direct", "off");
            if (service || on) { await TailRemote.CommandAsync("start"); return; }
            for (var i = 0; i < 20 && await _host.StatusAsync() is null; i++) await Task.Delay(500);
            await TailRemote.CommandAsync("stop");
        });
    }

    public Task TurnAsync(bool on)
    {
        _paused = false;
        return WorkAsync(on ? "on" : "off", async () =>
        {
            if (on)
            {
                if (_config.Wifi is { } wifi) await TailRemote.CommandAsync(wifi ? ["direct", "on", "--port", _config.Port.ToString()] : ["direct", "off"]);
                await TailRemote.CommandAsync("start");
            }
            else await TailRemote.CommandAsync("stop");
            Log.Info("remote", on ? "Turned on" : "Turned off");
        });
    }

    /// The paired iPhone asks (DropSession.Remote.cs). The work goes on after the answer.
    public (string? State, string? Refusal) FromPhone(string wish)
    {
        if (RemoteRules.PhoneRefusal(wish, _config, Installed, Status) is { } refusal) return (null, refusal);
        if (wish != "state" && Busy is null && On != (wish == "on"))
        {
            Log.Info("remote", $"The iPhone turns it {wish}");
            _ = TurnAsync(wish == "on");
        }
        else Look();
        return (RemoteRules.ForPhone(Installed, Status, Busy, Problem), null);
    }

    public Task ToggleAsync() => Installed ? TurnAsync(!On) : Task.CompletedTask;

    public Task WifiAsync(bool on, int port)
    {
        if (!RemoteRules.PortAllowed(port)) { Problem = "The port must be a number from 1024 to 65535, and not 7443 or 17581."; Raise(); return Task.CompletedTask; }
        return WorkAsync("changing", async () =>
        {
            await TailRemote.CommandAsync(on ? ["direct", "on", "--port", port.ToString()] : ["direct", "off"]);
            (_config.Wifi, _config.Port) = (on, port);
            Save();
        });
    }

    /// The old code stops working, and whoever used it is out.
    public Task NewCodeAsync() => WorkAsync("changing", () => TailRemote.CommandAsync("direct", "rotate-token"));
    public Task ForgetAsync(string id) => WorkAsync("changing", () => _host.ForgetAsync(id));

    public Task ServiceAsync(bool on)
    {
        var stay = On;
        return WorkAsync("changing", async () =>
        {
            await TailRemote.ServiceAsync(on);
            if (on || stay) await TailRemote.CommandAsync("start");
        });
    }

    public void Set(string key, bool on, int number)
    {
        switch (key)
        {
            case "withGrim": _config.WithGrim = on; break;
            case "offWithGrim": _config.OffWithGrim = on; break;
            case "pauseInGames": _config.PauseInGames = on; break;
            case "tell": _config.Tell = on; break;
            case "lockAfter": _config.LockAfter = on; break;
            case "awake": _config.Awake = on; break;
            case "phone": _config.Phone = on; break;
            case "offAfter" when RemoteRules.OffAfterChoices.Contains(number): _config.OffAfter = number; _alone = DateTime.Now; break;
            default: return;
        }
        Save();
        Raise();
        Look();
    }

    private DateTime _looked;

    private async Task LookForUpdateAsync()
    {
        if (!Installed || DateTime.Now - _looked < TimeSpan.FromHours(6)) return;
        _looked = DateTime.Now;
        try
        {
            var newest = await TailRemote.NewestAsync(_end.Token);
            _ui(() => { Update = RemoteRules.Newer(newest.Version, Version) ? newest.Version : null; Raise(); });
        }
        catch (Exception ex) { Log.Quiet(ex); }                  // offline: the next time the page opens
    }

    private void Save()
    {
        try { File.WriteAllText(_file, JsonSerializer.Serialize(_config)); } catch (Exception ex) { Log.Quiet(ex); }
    }

    /// Grim is quit. When it only restarts for an update, whoever is away from home stays connected.
    public void Closing(bool restarts)
    {
        if (restarts || !_config.OffWithGrim || !On || Status!.Service) return;
        try { Task.Run(() => TailRemote.CommandAsync("stop")).Wait(TimeSpan.FromSeconds(5)); } catch (Exception ex) { Log.Quiet(ex); }
    }

    public void Dispose()
    {
        _end.Cancel();
        _host.Dispose();
    }
}
