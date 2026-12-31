using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Drop;

/// Power commands from paired devices, and the info they need to wake this PC (Wake-on-LAN).
public static class PowerControl
{
    private static readonly string[] Known = ["shutdown", "restart", "sleep", "lock", "cancel", "speaker", "speakerOff"];

    /// "speaker" / "speakerOff": play the phone's audio on this PC (PhoneSpeaker), handled by the session, not Run().
    public static bool IsSpeaker(string action) => action is "speaker" or "speakerOff";

    public static bool IsKnown(string? action) => action is not null && Known.Contains(action);

    public static string Describe(string action) => action switch
    {
        "shutdown" => "Shut down",
        "restart" => "Restart",
        "sleep" => "Sleep",
        "lock" => "Lock",
        "cancel" => "Cancel shutdown",
        "speaker" => "Play phone audio on the PC",
        "speakerOff" => "Stop phone audio on the PC",
        _ => action,
    };

    /// Shutdown and restart wait 10 s, so a mistaken tap can still be cancelled ("cancel" or `shutdown /a`).
    public static void Run(string action)
    {
        switch (action)
        {
            case "shutdown": Shutdown("/s /t 10 /c \"Grim: shutting down from your iPhone\""); break;
            case "restart": Shutdown("/r /t 10 /c \"Grim: restarting from your iPhone\""); break;
            case "cancel": Shutdown("/a"); break;
            case "lock":
                if (!LockWorkStation()) throw new InvalidOperationException("Couldn't lock the PC.");
                break;
            case "sleep":
                // hibernate=false: sleep (S3/S0ix). Wake-on-LAN also wakes the PC from sleep.
                if (!SetSuspendState(false, false, false)) throw new InvalidOperationException("Couldn't put the PC to sleep.");
                break;
            default:
                throw new ArgumentException($"Unknown command: {action}");
        }
    }

    /// The shutdown timer's end, after its own warning. Without `force` an app that asks to save can stop it, as from the Start menu
    /// (Windows forces every shutdown with a wait, so there is none here). Sleep returns when the PC is awake again.
    public static void Now(string action, bool force)
    {
        if (action is not ("shutdown" or "restart")) { Run(action); return; }
        if (Shutdown($"{(action == "restart" ? "/r" : "/s")}{(force ? " /f" : "")} /t 0") is { } code and not 0)
            throw new InvalidOperationException($"Windows refused (code {code}).");
    }

    /// Windows' answer, or null when it takes longer.
    private static int? Shutdown(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("shutdown.exe", args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        });
        return p?.WaitForExit(5000) == true ? p.ExitCode : null;
    }

    /// MAC addresses of wired/Wi-Fi adapters that are up (the one with a gateway first), and the subnet broadcast.
    public static (List<string> Macs, string? Broadcast) WakeInfo()
    {
        var adapters = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                            or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.Wireless80211
                        && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                        && !n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
                        && !n.Description.Contains("Npcap", StringComparison.OrdinalIgnoreCase)
                        && !n.Description.Contains("VPN", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
            .ThenBy(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)   // wired first: Wi-Fi can't wake from off
            .ToList();

        var macs = adapters
            .Select(n => n.GetPhysicalAddress().GetAddressBytes())
            .Where(b => b.Length == 6 && b.Any(x => x != 0))
            .Select(b => string.Join(":", b.Select(x => x.ToString("X2"))))
            .Distinct()
            .ToList();

        string? broadcast = null;
        var main = adapters.FirstOrDefault();
        var v4 = main?.GetIPProperties().UnicastAddresses
            .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
        if (v4 is not null)
        {
            var ip = v4.Address.GetAddressBytes();
            var mask = v4.IPv4Mask.GetAddressBytes();
            var b = new byte[4];
            for (var i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
            broadcast = new IPAddress(b).ToString();
        }
        return (macs, broadcast);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}
