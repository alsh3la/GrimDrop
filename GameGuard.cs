using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Drop;

/// Keeps Grim out of a game's way, so kernel anti-cheats (Ricochet, Vanguard, EAC, BattlEye…) see nothing odd:
/// while a game runs (or any app is full screen) Grim shows no click-through overlays, polls no input,
/// and never opens the game's process.
internal static class GameGuard
{
    private static volatile bool _gameRunning;

    /// Set by Game Boost when it detects a game starting and quitting.
    public static bool GameRunning => _gameRunning;

    /// Raised (on any thread) when GameRunning changes.
    public static event Action? Changed;

    internal static void SetGameRunning(bool running)
    {
        if (_gameRunning == running) return;
        _gameRunning = running;
        Changed?.Invoke();
    }

    /// A detected game is running, or the window in front covers its whole monitor.
    public static bool Active => _gameRunning || ForegroundFullScreen();

    /// Games with kernel-level anti-cheat: Grim never changes their process (no priority, no handles).
    private static readonly string[] ProtectedFolders =
    [
        "\\call of duty\\", "\\riot games\\", "\\valorant\\", "\\fortnite\\", "\\apex legends\\", "\\apex\\",
        "\\battlefield", "\\rainbow six", "\\tom clancy's rainbow six", "\\pubg\\", "\\escape from tarkov\\",
        "\\destiny 2\\", "\\counter-strike global offensive\\", "\\counter-strike 2\\", "\\overwatch\\",
        "\\xdefiant\\", "\\the finals\\", "\\delta force\\", "\\marvel rivals\\", "\\warzone\\",
    ];

    private static readonly string[] AntiCheatProcesses =
    [
        "easyanticheat", "easyanticheat_eos", "beservice", "bedaisy", "vgc", "vgtray", "faceitclient", "faceit",
        "eaanticheat.gameservice", "xigncode", "gameguard", "ace-tray", "nprotect", "randgrid",
    ];

    /// Path of the game Game Boost detected, while it runs.
    public static string? GamePath { get; private set; }

    internal static void SetGame(string? path)
    {
        GamePath = path;
        SetGameRunning(path is not null);
    }

    /// True for a game with kernel anti-cheat, by folder or because an anti-cheat service is running.
    public static bool IsProtected(string path) => IsProtectedFolder(path) || AntiCheatRunning();

    public static bool IsProtectedFolder(string path)
    {
        var id = path.ToLowerInvariant();
        return ProtectedFolders.Any(id.Contains);
    }

    public static bool AntiCheatRunning()
    {
        try
        {
            var found = false;
            foreach (var p in Process.GetProcesses())        // names come from the system snapshot; no handles
                using (p)
                    if (!found && AntiCheatProcesses.Contains(p.ProcessName.ToLowerInvariant())) found = true;
            return found;
        }
        catch { return false; }
    }

    public static bool ForegroundFullScreen()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero || hwnd == GetShellWindow()) return false;
            var cls = new System.Text.StringBuilder(64);
            GetClassName(hwnd, cls, cls.Capacity);
            if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == Environment.ProcessId) return false;
            if (!GetWindowRect(hwnd, out var r)) return false;
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info)) return false;
            var m = info.Monitor;
            return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
        }
        catch { return false; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}

/// Process facts read from the kernel's process list without opening any process (no OpenProcess,
/// no handles, no memory reads), so anti-cheats never see Grim touching a game.
internal static class ProcessPaths
{
    /// Full path of a process's exe (e.g. C:\Games\x.exe), or null.
    public static string? ImagePath(int pid)
    {
        if (pid <= 4) return null;
        var size = 1024;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var info = new ProcessIdInfo
                {
                    ProcessId = (IntPtr)pid,
                    ImageName = new UnicodeString { Length = 0, MaximumLength = (ushort)size, Buffer = buffer },
                };
                var status = NtQuerySystemInformation(SystemProcessIdInformation, ref info, Marshal.SizeOf<ProcessIdInfo>(), out _);
                if (status == StatusInfoLengthMismatch && info.ImageName.MaximumLength > size) { size = info.ImageName.MaximumLength; continue; }
                if (status != 0 || info.ImageName.Length == 0) return null;
                return ToDosPath(Marshal.PtrToStringUni(buffer, info.ImageName.Length / 2));
            }
            catch { return null; }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return null;
    }

    /// Is the process still in the list (same pid and exe name)? No handle is opened.
    public static bool IsRunning(int pid, string? exeName)
    {
        try
        {
            var found = false;
            foreach (var p in Process.GetProcesses())
                using (p)
                    if (!found && p.Id == pid
                        && (exeName is null || string.Equals(p.ProcessName, exeName, StringComparison.OrdinalIgnoreCase)))
                        found = true;
            return found;
        }
        catch { return false; }
    }

    // \Device\HarddiskVolume3\Games\x.exe → C:\Games\x.exe
    private static Dictionary<string, string>? _devices;

    internal static string? ToDosPath(string nt)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            _devices ??= Devices();
            foreach (var (device, drive) in _devices)
                if (nt.StartsWith(device + "\\", StringComparison.OrdinalIgnoreCase))
                    return drive + nt[device.Length..];
            _devices = null;                                   // a drive was added since; read again once
        }
        return nt.StartsWith("\\??\\") ? nt[4..] : null;
    }

    private static Dictionary<string, string> Devices()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var target = new char[1024];
        for (var c = 'A'; c <= 'Z'; c++)
        {
            var drive = $"{c}:";
            var n = QueryDosDevice(drive, target, target.Length);
            if (n == 0) continue;
            var device = new string(target, 0, Array.IndexOf(target, '\0') is var z && z >= 0 ? z : (int)n);
            if (device.Length > 0) map[device] = drive;
        }
        return map;
    }

    private const int SystemProcessIdInformation = 0x58;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString { public ushort Length, MaximumLength; public IntPtr Buffer; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessIdInfo { public IntPtr ProcessId; public UnicodeString ImageName; }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, ref ProcessIdInfo info, int length, out int returned);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string device, char[] target, int max);
}
