using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace Drop;

/// What a paired device sees in its PC card. Nulls are left out of the JSON.
public sealed class PcStats
{
    [JsonPropertyName("cpu")] public double? Cpu { get; set; }              // %
    [JsonPropertyName("ram")] public long? Ram { get; set; }                // bytes in use
    [JsonPropertyName("ramTotal")] public long? RamTotal { get; set; }
    [JsonPropertyName("gpuName")] public string? GpuName { get; set; }
    [JsonPropertyName("gpu")] public double? Gpu { get; set; }              // %
    [JsonPropertyName("gpuTemp")] public double? GpuTemp { get; set; }      // °C
    [JsonPropertyName("gpuPower")] public double? GpuPower { get; set; }    // W
    [JsonPropertyName("fan")] public double? Fan { get; set; }              // %
    [JsonPropertyName("vram")] public long? Vram { get; set; }              // bytes in use
    [JsonPropertyName("vramTotal")] public long? VramTotal { get; set; }
    [JsonPropertyName("uptime")] public long? Uptime { get; set; }          // seconds
}

/// CPU and RAM from Windows; GPU from NVIDIA's NVML (nvml.dll ships with the driver).
/// Windows has no CPU temperature API without a kernel driver, so CPU temperature is left out.
public static class SystemMonitor
{
    private static readonly object Gate = new();
    private static (ulong Idle, ulong Total)? _lastCpu;
    private static bool _nvmlTried;
    private static IntPtr _gpu;
    private static string? _gpuName;

    public static PcStats Read()
    {
        var stats = new PcStats { Uptime = Environment.TickCount64 / 1000 };
        lock (Gate)
        {
            stats.Cpu = CpuPercent();
            ReadGpu(stats);
        }
        var (used, total) = Memory();
        if (total > 0)
        {
            stats.RamTotal = total;
            stats.Ram = used;
        }
        return stats;
    }

    /// Physical memory in use and installed, in bytes (0, 0 if Windows doesn't answer).
    public static (long Used, long Total) Memory()
    {
        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref mem) ? ((long)(mem.TotalPhys - mem.AvailPhys), (long)mem.TotalPhys) : (0, 0);
    }

    /// GPU (SM) use per process in the last few seconds, from NVML. Empty without an NVIDIA GPU.
    public static Dictionary<int, int> GpuUseByProcess()
    {
        var result = new Dictionary<int, int>();
        lock (Gate)
        {
            if (!OpenGpu()) return result;
            try
            {
                var since = (ulong)DateTimeOffset.UtcNow.AddSeconds(-5).ToUnixTimeMilliseconds() * 1000;   // µs
                uint count = 0;
                var rc = nvmlDeviceGetProcessUtilization(_gpu, null, ref count, since);
                if (rc != 7 /* insufficient size */ || count == 0) return result;
                var samples = new NvProcessSample[count];
                if (nvmlDeviceGetProcessUtilization(_gpu, samples, ref count, since) != 0) return result;
                for (var i = 0; i < count; i++)
                {
                    var s = samples[i];
                    result[(int)s.Pid] = Math.Max(result.GetValueOrDefault((int)s.Pid), (int)s.SmUtil);
                }
            }
            catch (EntryPointNotFoundException) { }
        }
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvProcessSample { public uint Pid; public ulong TimeStamp; public uint SmUtil, MemUtil, EncUtil, DecUtil; }

    [DllImport("nvml.dll")]
    private static extern int nvmlDeviceGetProcessUtilization(IntPtr device, [In, Out] NvProcessSample[]? samples, ref uint count, ulong lastSeen);

    public static double? GpuTemperature()
    {
        lock (Gate)
        {
            if (!OpenGpu()) return null;
            return nvmlDeviceGetTemperature(_gpu, 0, out var t) == 0 ? t : null;
        }
    }

    // MARK: CPU

    /// Busy share since the previous call; the first call measures over 250 ms.
    private static double? CpuPercent()
    {
        if (!Sample(out var now)) return null;
        if (_lastCpu is not { } last)
        {
            Thread.Sleep(250);
            last = now;
            if (!Sample(out now)) return null;
        }
        _lastCpu = now;
        var total = now.Total - last.Total;
        if (total == 0) return 0;
        var idle = now.Idle - last.Idle;
        return Math.Round(Math.Clamp(100.0 * (total - idle) / total, 0, 100), 1);

        static bool Sample(out (ulong Idle, ulong Total) sample)
        {
            // Kernel time already includes idle time.
            if (!GetSystemTimes(out var idle, out var kernel, out var user)) { sample = default; return false; }
            sample = (idle, kernel + user);
            return true;
        }
    }

    // MARK: GPU (NVML)

    private static bool OpenGpu()
    {
        if (_gpu != IntPtr.Zero) return true;
        if (_nvmlTried) return false;
        _nvmlTried = true;
        try
        {
            if (nvmlInit_v2() != 0 || nvmlDeviceGetHandleByIndex_v2(0, out _gpu) != 0) { _gpu = IntPtr.Zero; return false; }
            var name = new byte[96];
            if (nvmlDeviceGetName(_gpu, name, (uint)name.Length) == 0)
                _gpuName = System.Text.Encoding.ASCII.GetString(name).TrimEnd('\0');
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _gpu = IntPtr.Zero;                 // no NVIDIA driver
            return false;
        }
    }

    private static void ReadGpu(PcStats stats)
    {
        if (!OpenGpu()) return;
        stats.GpuName = _gpuName;
        if (nvmlDeviceGetTemperature(_gpu, 0, out var temp) == 0) stats.GpuTemp = temp;
        if (nvmlDeviceGetUtilizationRates(_gpu, out var util) == 0) stats.Gpu = util.Gpu;
        if (nvmlDeviceGetMemoryInfo(_gpu, out var mem) == 0)
        {
            stats.VramTotal = (long)mem.Total;
            stats.Vram = (long)mem.Used;
        }
        if (nvmlDeviceGetPowerUsage(_gpu, out var milliwatts) == 0) stats.GpuPower = Math.Round(milliwatts / 1000.0);
        if (nvmlDeviceGetFanSpeed(_gpu, out var fan) == 0) stats.Fan = fan;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NvUtilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct NvMemory { public ulong Total, Free, Used; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvUtilization utilization);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvMemory memory);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
}
