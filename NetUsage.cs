using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Networking.Connectivity;

namespace Drop;

/// Which apps use the internet and how much.
///   Today, 7 and 30 days: Windows' own record, the one behind its Data usage page. No permission needed; it runs behind by up to an hour or so.
///   Connected: programs with an open connection to an address on the internet.
///   Right now, per app: NetMeter.cs, after Windows asked.
/// Grim writes none of it down.
public sealed class NetUsage(Action<Action> ui) : IDisposable
{
    public sealed class App
    {
        public required string Key { get; init; }           // the program's path, or Windows' name for a Store app
        public required string Name { get; set; }
        public string? Path { get; init; }
        public string? Icon { get; set; }
        public long Received { get; set; }
        public long Sent { get; set; }
        public long NowReceived { get; set; }
        public long NowSent { get; set; }
    }

    public static readonly int[] Spans = [1, 7, 30];

    private readonly Dictionary<string, App> _live = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (string Name, string? Icon)> _known = new(StringComparer.OrdinalIgnoreCase);
    private NamedPipeServerStream? _pipe;
    private Timer? _speedTimer;
    private (long Received, long Sent, long At)? _last;
    private int _asked;

    public event Action? Changed;
    /// Raised every second while the page is open or the meter runs. On any thread.
    public event Action<long, long>? Speed;

    public int Days { get; private set; } = 1;
    public bool Busy { get; private set; }
    public string? Problem { get; private set; }
    public string? Network { get; private set; }
    public IReadOnlyList<App> Used { get; private set; } = [];
    public IReadOnlySet<string> Connected { get; private set; } = new HashSet<string>();
    /// "starting", "on" or null.
    public string? Live { get; private set; }
    public string? LiveProblem { get; private set; }
    public DateTime? LiveSince { get; private set; }
    public IReadOnlyList<App> LiveApps => [.. _live.Values];

    // ---- Windows' record -----------------------------------------------------------------------------------

    public async Task LookAsync(int days)
    {
        if (!Spans.Contains(days)) days = 1;
        var mine = ++_asked;
        ui(() => { Days = days; Busy = true; Problem = null; Changed?.Invoke(); });
        List<App> apps = [];
        string? problem = null, network = null;
        try
        {
            var profile = await Task.Run(NetworkInformation.GetInternetConnectionProfile);
            if (profile is null) problem = "This PC isn't connected to the internet.";
            else
            {
                network = profile.ProfileName;
                var from = new DateTimeOffset(DateTime.Today.AddDays(1 - days));
                var states = new NetworkUsageStates { Roaming = TriStates.DoNotCare, Shared = TriStates.DoNotCare };
                // It can take very long when Windows' record has grown out of hand.
                var record = await profile.GetAttributedNetworkUsageAsync(from, DateTimeOffset.Now, states).AsTask().WaitAsync(TimeSpan.FromSeconds(30));
                apps = Sum(record.Select(r => (r.AttributionId, r.AttributionName, (long)r.BytesReceived, (long)r.BytesSent)));
            }
        }
        catch (TimeoutException) { problem = "Windows took too long to look up its record. Try again."; }
        catch (Exception ex)
        {
            Log.Warn("internet", $"Windows' record can't be read: {ex.GetType().Name} 0x{ex.HResult:X8}");
            problem = "Windows didn't share its record of data use on this PC. Measuring live still works.";
        }
        if (mine != _asked) return;                         // another span was chosen meanwhile
        var connected = await Task.Run(ConnectedNow);
        await NameAsync(apps);
        ui(() => { Busy = false; Problem = problem; Network = network; Used = apps; Connected = connected; Changed?.Invoke(); });
    }

    /// What the whole PC used on each of the last seven days, today last. Null: Windows doesn't say.
    public static async Task<List<(DateTime Day, long Received, long Sent)>?> WeekAsync()
    {
        try
        {
            if (await Task.Run(NetworkInformation.GetInternetConnectionProfile) is not { } profile) return null;
            var from = DateTime.Today.AddDays(-6);
            var states = new NetworkUsageStates { Roaming = TriStates.DoNotCare, Shared = TriStates.DoNotCare };
            var days = await profile.GetNetworkUsageAsync(new DateTimeOffset(from), DateTimeOffset.Now, DataUsageGranularity.PerDay, states).AsTask().WaitAsync(TimeSpan.FromSeconds(30));
            return [.. days.Take(7).Select((d, i) => (from.AddDays(i), (long)d.BytesReceived, (long)d.BytesSent))];
        }
        catch (Exception ex) { Log.Quiet(ex); return null; }
    }

    /// Windows lists a program several times (per user, per service); one row each here. Its names look like
    /// "\Device\HarddiskVolume3\Program Files\x.exe" for a program and "Name_publisher" for a Store app.
    internal static List<App> Sum(IEnumerable<(string Id, string Name, long Received, long Sent)> record)
    {
        var apps = new Dictionary<string, App>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name, received, sent) in record)
        {
            if (received <= 0 && sent <= 0) continue;
            var path = PathIn(id);
            var key = path ?? (string.IsNullOrWhiteSpace(id) ? "System" : id);
            if (!apps.TryGetValue(key, out var app))
                apps[key] = app = new App { Key = key, Path = path, Name = string.IsNullOrWhiteSpace(name) || name == id ? Short(path ?? key) : name };
            app.Received += Math.Max(0, received);
            app.Sent += Math.Max(0, sent);
        }
        return [.. apps.Values];
    }

    private static string? PathIn(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var end = id.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (end < 0) return null;
        var path = id[..(end + 4)];
        if (path.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase)) return ProcessPaths.ToDosPath(path);
        return path.Length > 3 && path[1] == ':' && path[2] == '\\' ? path : null;
    }

    /// "C:\…\chrome.exe" → "chrome", "Microsoft.WindowsStore_8wekyb3d8bbwe" → "Microsoft.WindowsStore".
    private static string Short(string key)
    {
        var name = key[(key.LastIndexOf('\\') + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return name[..^4];
        var cut = name.IndexOf('_');
        return cut > 0 ? name[..cut] : name;
    }

    /// The names and pictures people know, from the program itself. Never from a running game: only its file is read, and only when none runs.
    private async Task NameAsync(IReadOnlyCollection<App> apps)
    {
        foreach (var app in apps)
        {
            if (app.Path is not { } path || !_known.ContainsKey(path) && GameGuard.GameRunning) continue;
            if (!_known.TryGetValue(path, out var known))
            {
                var name = await Task.Run(() =>
                {
                    try { return File.Exists(path) && FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() is { Length: > 1 and < 80 } text ? text : Short(path); }
                    catch (Exception ex) { Log.Quiet(ex); return Short(path); }
                });
                string? icon = null;
                try { icon = File.Exists(path) ? await Thumbnails.ForFileAsync(path, 32) : null; } catch (Exception ex) { Log.Quiet(ex); }
                _known[path] = known = (name, icon);
            }
            (app.Name, app.Icon) = known;
        }
    }

    // ---- open connections ----------------------------------------------------------------------------------

    /// Programs with an open connection to the internet, by path. Asks the network, opens no process.
    private static HashSet<string> ConnectedNow()
    {
        var pids = new HashSet<int>();
        Collect(2, 24, 12, 4, 20);                          // MIB_TCPROW_OWNER_PID: state, local, port, remote, port, pid
        Collect(23, 56, 24, 16, 52);                        // MIB_TCP6ROW_OWNER_PID
        return pids.Select(ProcessPaths.ImagePath).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

        void Collect(int family, int row, int remote, int length, int pid)
        {
            var size = 0;
            GetExtendedTcpTable(0, ref size, false, family, 4, 0);          // 4: connections, with their process
            for (var attempt = 0; attempt < 4; attempt++)
            {
                size += 4096;                                                // more may have opened since
                var table = Marshal.AllocHGlobal(size);
                try
                {
                    var error = GetExtendedTcpTable(table, ref size, false, family, 4, 0);
                    if (error == 122) continue;                              // still too small
                    if (error != 0) return;
                    var address = new byte[length];
                    for (int i = 0, count = Marshal.ReadInt32(table); i < count; i++)
                    {
                        Marshal.Copy(table + 4 + i * row + remote, address, 0, length);
                        var state = Marshal.ReadInt32(table + 4 + i * row + (family == 2 ? 0 : 48));
                        if (state == 5 && NetMeter.Public(address)) pids.Add(Marshal.ReadInt32(table + 4 + i * row + pid));
                    }
                    return;
                }
                finally { Marshal.FreeHGlobal(table); }
            }
        }
    }

    // ---- the speed of the whole PC -------------------------------------------------------------------------

    /// While the page is open.
    public void Watch(bool on)
    {
        _speedTimer?.Dispose();
        _speedTimer = null;
        _last = null;
        if (on) _speedTimer = new Timer(_ => Measure(), null, 0, 1000);
    }

    private void Measure()
    {
        try
        {
            long received = 0, sent = 0;
            // Only what leads out of the house: a virtual switch would count everything twice.
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (!n.GetIPProperties().GatewayAddresses.Any(g => g.Address.GetAddressBytes().Any(b => b != 0))) continue;
                var s = n.GetIPStatistics();
                received += s.BytesReceived;
                sent += s.BytesSent;
            }
            var now = Environment.TickCount64;
            if (_last is var (r, s0, at) && now > at)
                Speed?.Invoke(Math.Max(0, received - r) * 1000 / (now - at), Math.Max(0, sent - s0) * 1000 / (now - at));
            _last = (received, sent, now);
        }
        catch (Exception ex) { Log.Quiet(ex); }
    }

    // ---- live, per app -------------------------------------------------------------------------------------

    /// Starts the meter. Windows asks first.
    public async Task StartLiveAsync()
    {
        if (Live is not null) return;
        ui(() => { Live = "starting"; LiveProblem = null; _live.Clear(); Changed?.Invoke(); });
        string? problem = null;
        try
        {
            var name = $"grim-net-{Guid.NewGuid():N}";
            var pipe = _pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var meter = await Task.Run(() => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{NetMeter.Argument} {name}") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }));
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await pipe.WaitForConnectionAsync(limit.Token);
            using var lines = new StreamReader(pipe, Encoding.UTF8);
            if (await lines.ReadLineAsync(limit.Token) != "ready") throw new IOException("The meter ended at once.");
            ui(() => { Live = "on"; LiveSince = DateTime.Now; Changed?.Invoke(); });
            Log.Info("internet", "Live meter on");
            var second = new List<(string Path, long Received, long Sent)>();
            while (await lines.ReadLineAsync() is { } line)
            {
                if (line != ".") { if (Parse(line) is { } app) second.Add(app); continue; }
                Tell(second);
                second = [];
            }
            if (_pipe is not null) problem = "Measuring stopped by itself. Start it again.";
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { problem = "Cancelled."; }
        catch (Exception ex) when (_pipe is null) { Log.Quiet(ex); }                        // stopped here
        catch (OperationCanceledException) { problem = "The meter didn't start. Try again."; }
        catch (Exception ex) { Log.Error("internet", "The live meter failed", ex); problem = "The meter didn't start. The log says why (Settings, Diagnostics)."; }
        var last = _pipe;
        _pipe = null;
        last?.Dispose();
        ui(() => { Live = null; LiveProblem = problem; foreach (var app in _live.Values) app.NowReceived = app.NowSent = 0; Changed?.Invoke(); });
    }

    internal static (string Path, long Received, long Sent)? Parse(string line)
    {
        var parts = line.Split('\t');
        return parts.Length == 4 && long.TryParse(parts[0], out var received) && long.TryParse(parts[1], out var sent) && received >= 0 && sent >= 0
            ? (parts[3] is { Length: > 0 } path ? path : "Closed programs", received, sent) : null;
    }

    private void Tell(List<(string Path, long Received, long Sent)> second) => ui(() =>
    {
        foreach (var app in _live.Values) app.NowReceived = app.NowSent = 0;
        var fresh = new List<App>();
        foreach (var (path, received, sent) in second)
        {
            if (!_live.TryGetValue(path, out var app))
                fresh.Add(_live[path] = app = new App { Key = path, Path = path.Contains('\\') ? path : null, Name = Short(path) });
            app.NowReceived += received; app.NowSent += sent;
            app.Received += received; app.Sent += sent;
        }
        Changed?.Invoke();
        // Not waited for: the next second comes meanwhile.
        if (fresh.Count > 0) _ = NameAsync(fresh);
    });

    public void StopLive()
    {
        var pipe = _pipe;
        _pipe = null;
        pipe?.Dispose();                                    // the meter notices and ends
    }

    public void Dispose() { Watch(false); StopLive(); }

    [DllImport("iphlpapi.dll")]
    private static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool sorted, int family, int kind, int reserved);
}
