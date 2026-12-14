using System.Runtime.InteropServices;
using System.Text.Json;

namespace Drop;

/// One physical monitor that answers DDC/CI (most external monitors; laptop panels don't).
public sealed class DisplayInfo
{
    public required string Id { get; init; }                  // "\\.\DISPLAY1#0"
    public required string Name { get; init; }
    public int Brightness { get; set; } = -1;                   // 0–100, -1 = not supported
    public int Contrast { get; set; } = -1;
    public int Input { get; set; } = -1;                       // VCP 0x60 value, -1 = unknown
    public bool Primary { get; init; }
}

/// Brightness, contrast and input of external monitors over DDC/CI (the monitor's own settings, like its buttons),
/// plus Night / Day / Game presets. DDC calls are slow (tens of ms), so they run off the UI thread.
public sealed class Displays
{
    private readonly string _file;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Presets _presets;
    private Dictionary<string, (int B, int C)>? _beforeGame;

    public sealed class Presets
    {
        public Dictionary<string, PresetValues> Values { get; set; } = new()
        {
            ["night"] = new() { Brightness = 15, Contrast = 45 },
            ["day"] = new() { Brightness = 60, Contrast = 50 },
            ["game"] = new() { Brightness = 90, Contrast = 60 },
        };
    }

    public sealed class PresetValues
    {
        public int Brightness { get; set; }
        public int Contrast { get; set; }
    }

    public Displays()
    {
        _file = AppPaths.File("displays.json");
        try { _presets = JsonSerializer.Deserialize<Presets>(File.ReadAllText(_file)) ?? new(); }
        catch { _presets = new(); }
    }

    public event Action? Changed;

    public IReadOnlyList<DisplayInfo> List { get; private set; } = [];
    public IReadOnlyDictionary<string, PresetValues> PresetValuesByName => _presets.Values;
    public string? Status { get; private set; }

    /// Common input codes (MCCS VCP 0x60). Monitors differ; these are the usual ones.
    public static readonly (int Code, string Name)[] Inputs =
        [(0x0F, "DisplayPort 1"), (0x10, "DisplayPort 2"), (0x11, "HDMI 1"), (0x12, "HDMI 2"), (0x1B, "USB-C")];

    public async Task RefreshAsync()
    {
        await _gate.WaitAsync();
        try
        {
            List = await Task.Run(Read);
            Status = List.Count == 0 ? "No monitor answered. Turn on DDC/CI in the monitor's own menu (often under System or Other)." : null;
        }
        catch (Exception ex) { Status = ex.Message; }
        finally { _gate.Release(); }
        Changed?.Invoke();
    }

    public async Task SetAsync(string id, string what, int value)
    {
        await _gate.WaitAsync();
        try
        {
            await Task.Run(() => WithMonitor(id, handle =>
            {
                var ok = what switch
                {
                    "brightness" => SetMonitorBrightness(handle, (uint)Math.Clamp(value, 0, 100)),
                    "contrast" => SetMonitorContrast(handle, (uint)Math.Clamp(value, 0, 100)),
                    "input" => SetVCPFeature(handle, 0x60, (uint)value),
                    _ => false,
                };
                if (!ok) Log.Warn("display", $"{id}: {what} = {value} was refused by the monitor");
            }));
            if (List.FirstOrDefault(d => d.Id == id) is { } d)
            {
                if (what == "brightness") d.Brightness = value;
                else if (what == "contrast") d.Contrast = value;
                else if (what == "input") d.Input = value;
            }
        }
        finally { _gate.Release(); }
        Changed?.Invoke();
    }

    /// Applies a preset to every monitor that supports it.
    public async Task ApplyPresetAsync(string name)
    {
        if (!_presets.Values.TryGetValue(name, out var p)) return;
        if (List.Count == 0) await RefreshAsync();
        foreach (var d in List.ToList())
        {
            if (d.Brightness >= 0) await SetAsync(d.Id, "brightness", p.Brightness);
            if (d.Contrast >= 0) await SetAsync(d.Id, "contrast", p.Contrast);
        }
        Log.Info("display", $"Preset {name}: brightness {p.Brightness}, contrast {p.Contrast}");
    }

    /// Saves the first monitor's current brightness and contrast as the preset.
    public void SavePreset(string name)
    {
        if (List.FirstOrDefault(d => d.Brightness >= 0) is not { } d) return;
        _presets.Values[name] = new PresetValues { Brightness = d.Brightness, Contrast = Math.Max(0, d.Contrast) };
        try { File.WriteAllText(_file, JsonSerializer.Serialize(_presets)); } catch { }
        Changed?.Invoke();
    }

    /// Game started: remember the current values and apply the preset. null: put them back.
    public async Task GamePresetAsync(string? preset)
    {
        if (preset is not null)
        {
            await RefreshAsync();
            _beforeGame = List.ToDictionary(d => d.Id, d => (d.Brightness, d.Contrast));
            await ApplyPresetAsync(preset);
        }
        else if (_beforeGame is { } before)
        {
            _beforeGame = null;
            foreach (var (id, (b, c)) in before)
            {
                if (b >= 0) await SetAsync(id, "brightness", b);
                if (c >= 0) await SetAsync(id, "contrast", c);
            }
        }
    }

    // MARK: DDC/CI

    private static List<DisplayInfo> Read()
    {
        var result = new List<DisplayInfo>();
        foreach (var (monitor, device, primary) in Monitors())
        {
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var count) || count == 0) continue;
            var physical = new PhysicalMonitor[count];
            if (!GetPhysicalMonitorsFromHMONITOR(monitor, count, physical)) continue;
            try
            {
                for (var i = 0; i < count; i++)
                {
                    var h = physical[i].Handle;
                    var info = new DisplayInfo
                    {
                        Id = $"{device}#{i}",
                        Name = Friendly(device, physical[i].Description),
                        Primary = primary,
                    };
                    if (GetMonitorBrightness(h, out _, out var b, out _)) info.Brightness = (int)b;
                    if (GetMonitorContrast(h, out _, out var c, out _)) info.Contrast = (int)c;
                    if (GetVCPFeatureAndVCPFeatureReply(h, 0x60, IntPtr.Zero, out var input, out _)) info.Input = (int)(input & 0xFF);
                    if (info.Brightness >= 0 || info.Contrast >= 0) result.Add(info);
                }
            }
            finally { DestroyPhysicalMonitors(count, physical); }
        }
        return result;
    }

    private static void WithMonitor(string id, Action<IntPtr> work)
    {
        var hash = id.LastIndexOf('#');
        var device = id[..hash];
        var index = int.Parse(id[(hash + 1)..]);
        foreach (var (monitor, dev, _) in Monitors())
        {
            if (dev != device) continue;
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var count) || index >= count) return;
            var physical = new PhysicalMonitor[count];
            if (!GetPhysicalMonitorsFromHMONITOR(monitor, count, physical)) return;
            try { work(physical[index].Handle); }
            finally { DestroyPhysicalMonitors(count, physical); }
            return;
        }
    }

    private static List<(IntPtr Monitor, string Device, bool Primary)> Monitors()
    {
        var list = new List<(IntPtr, string, bool)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) =>
        {
            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
            if (GetMonitorInfo(m, ref info)) list.Add((m, info.Device, (info.Flags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// "Generic PnP Monitor" isn't helpful; the adapter's monitor entry usually has the model name.
    private static string Friendly(string device, string description)
    {
        var dd = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        var number = device.Replace(@"\\.\DISPLAY", "Display ");
        if (EnumDisplayDevices(device, 0, ref dd, 0) && !string.IsNullOrWhiteSpace(dd.DeviceString)
            && !dd.DeviceString.Contains("Generic", StringComparison.OrdinalIgnoreCase))
            return $"{dd.DeviceString} · {number}";
        return string.IsNullOrWhiteSpace(description) || description.Contains("Generic", StringComparison.OrdinalIgnoreCase)
            ? number : $"{description} · {number}";
    }

    // MARK: Win32

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public int ML, MT, MR, MB, WL, WT, WR, WB;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice dd, uint flags);
    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll")] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] private static extern bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint current, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetMonitorBrightness(IntPtr monitor, uint value);
    [DllImport("dxva2.dll")] private static extern bool GetMonitorContrast(IntPtr monitor, out uint min, out uint current, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetMonitorContrast(IntPtr monitor, uint value);
    [DllImport("dxva2.dll")] private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr monitor, byte code, IntPtr type, out uint current, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetVCPFeature(IntPtr monitor, byte code, uint value);
}
