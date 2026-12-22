using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Dispatching;

namespace Drop;

/// Mutes and unmutes the microphones for every app (Windows' own mute on the recording device), from a global
/// shortcut you choose, the tray menu or the Home page. Shows a badge on screen while muted.
public sealed class Microphone : IDisposable
{
    private const int HotkeyId = 0x4701;
    private const uint WmHotkey = 0x0312, ModNoRepeat = 0x4000;

    private readonly DispatcherQueue _ui;
    private readonly IntPtr _hwnd;
    private readonly string _file;
    private readonly SubclassProc _proc;               // kept alive for the native callback
    private readonly DispatcherQueueTimer _poll;
    private readonly MicOverlay _overlay = new();
    private Config _config;
    private bool _registered;

    public sealed class Config
    {
        public uint Modifiers { get; set; } = 0x1 | 0x2;     // Alt + Ctrl
        public uint Key { get; set; } = 0x4D;                // M
        public string? Label { get; set; } = "Ctrl + Alt + M";
        public bool AllMics { get; set; } = true;
        public bool Badge { get; set; } = true;
        public string BadgePosition { get; set; } = "top";
        public bool Sound { get; set; } = true;
    }

    public Microphone(DispatcherQueue ui, IntPtr hwnd)
    {
        _ui = ui;
        _hwnd = hwnd;
        _file = AppPaths.File("mic.json");
        try { _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(_file)) ?? new(); }
        catch { _config = new(); }

        _proc = WndProc;
        SetWindowSubclass(_hwnd, _proc, 3, IntPtr.Zero);
        Register();

        // Notices mute changes made elsewhere (Discord, Windows settings, a headset button).
        _poll = ui.CreateTimer();
        _poll.Interval = TimeSpan.FromSeconds(1.5);
        _poll.IsRepeating = true;
        _poll.Tick += (_, _) => Refresh();
        _poll.Start();
        Refresh(initial: true);
    }

    public event Action? Changed;

    public Config Settings => _config;
    public bool IsMuted { get; private set; }
    public int Count { get; private set; }
    public string? HotkeyError { get; private set; }

    // MARK: Mute

    public void Toggle() => SetMuted(!IsMuted);

    public void SetMuted(bool mute)
    {
        try
        {
            var count = 0;
            foreach (var volume in Endpoints())
            {
                var ctx = Guid.Empty;
                volume.SetMute(mute, ref ctx);
                count++;
                Marshal.ReleaseComObject(volume);
            }
            if (count == 0) { Count = 0; Changed?.Invoke(); return; }
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        Refresh();
        // In a game the on-screen badge is off (it's a click-through window over the game), so always beep there.
        var inGame = GameGuard.Active;
        if (_config.Sound || (inGame && _config.Badge))
            _ = Task.Run(() => { if (mute) { Beep(660, 70); Beep(440, 90); } else { Beep(440, 70); Beep(660, 90); } });
        if (!mute && _config.Badge && !inGame) _overlay.Flash("Mic on", _config.BadgePosition);
    }

    private void Refresh(bool initial = false)
    {
        bool muted = false;
        var count = 0;
        try
        {
            var all = true;
            foreach (var volume in Endpoints())
            {
                volume.GetMute(out var m);
                all &= m;
                count++;
                Marshal.ReleaseComObject(volume);
            }
            muted = count > 0 && all;
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        var changed = muted != IsMuted || count != Count;
        IsMuted = muted;
        Count = count;
        UpdateBadge();
        if (changed || initial) Changed?.Invoke();
    }

    private void UpdateBadge()
    {
        // No overlay over a game or full-screen app: anti-cheats flag topmost click-through windows (ESP-style).
        if (_config.Badge && IsMuted && !GameGuard.Active) _overlay.Show("Mic muted", _config.BadgePosition);
        else _overlay.HideMuted();
    }

    /// Volume controls of the default microphone, or of every active one.
    private IEnumerable<IAudioEndpointVolume> Endpoints()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        var devices = new List<IMMDevice>();
        try
        {
            if (_config.AllMics)
            {
                enumerator.EnumAudioEndpoints(1 /* capture */, 1 /* active */, out var collection);
                collection.GetCount(out var n);
                for (uint i = 0; i < n; i++) { collection.Item(i, out var d); devices.Add(d); }
                Marshal.ReleaseComObject(collection);
            }
            else
            {
                enumerator.GetDefaultAudioEndpoint(1 /* capture */, 2 /* communications */, out var d);
                devices.Add(d);
            }
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        finally { Marshal.ReleaseComObject(enumerator); }

        foreach (var device in devices)
        {
            IAudioEndpointVolume? volume = null;
            try
            {
                var iid = typeof(IAudioEndpointVolume).GUID;
                device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var obj);
                volume = (IAudioEndpointVolume)obj;
            }
            catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
            Marshal.ReleaseComObject(device);
            if (volume is not null) yield return volume;
        }
    }

    // MARK: Settings

    /// New shortcut (Win32 modifier flags + virtual key). Returns false when another app already uses it.
    public bool SetHotkey(uint modifiers, uint key, string label)
    {
        var old = (_config.Modifiers, _config.Key, _config.Label);
        _config.Modifiers = modifiers;
        _config.Key = key;
        _config.Label = label;
        if (!Register())
        {
            (_config.Modifiers, _config.Key, _config.Label) = old;
            Register();
            HotkeyError = $"{label} is already taken (by Grim or another app). Pick another shortcut.";
            Log.Warn("shortcut", HotkeyError);
            Changed?.Invoke();
            return false;
        }
        HotkeyError = null;
        Save();
        Changed?.Invoke();
        return true;
    }

    public void ClearHotkey()
    {
        _config.Key = 0;
        _config.Label = null;
        HotkeyError = null;
        Register();
        Save();
        Changed?.Invoke();
    }

    /// While the page records a new shortcut, the current one is released so its keys reach the page.
    public void Pause(bool paused)
    {
        if (paused) { UnregisterHotKey(_hwnd, HotkeyId); _registered = false; }
        else Register();
    }

    public void Set(string key, JsonElementLike value)
    {
        switch (key)
        {
            case "allMics": _config.AllMics = value.Bool; break;
            case "badge": _config.Badge = value.Bool; break;
            case "sound": _config.Sound = value.Bool; break;
            case "badgePosition": _config.BadgePosition = value.Text is "top" or "top-left" or "top-right" or "bottom-left" or "bottom-right" ? value.Text : "top"; break;
        }
        Save();
        Refresh(initial: true);
    }

    private bool Register()
    {
        if (_registered) { UnregisterHotKey(_hwnd, HotkeyId); _registered = false; }
        if (_config.Key == 0) return true;
        _registered = RegisterHotKey(_hwnd, HotkeyId, _config.Modifiers | ModNoRepeat, _config.Key);
        return _registered;
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            _ui.TryEnqueue(Toggle);
            return IntPtr.Zero;
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private void Save()
    {
        try { File.WriteAllText(_file, JsonSerializer.Serialize(_config)); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    public void Dispose()
    {
        _poll.Stop();
        if (_registered) UnregisterHotKey(_hwnd, HotkeyId);
        RemoveWindowSubclass(_hwnd, _proc, 3);
        _overlay.Dispose();
    }

    // MARK: Core Audio (COM)

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr notify);
        void UnregisterControlChangeNotify(IntPtr notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float level, ref Guid context);
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float level);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float level, ref Guid context);
        void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        void GetChannelVolumeLevel(uint channel, out float level);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    // MARK: Win32

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData);

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("kernel32.dll")] private static extern bool Beep(uint frequency, uint duration);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id, IntPtr refData);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}

/// A bool or a string from the page, without tying Microphone to System.Text.Json.Nodes.
public readonly record struct JsonElementLike(bool Bool, string Text);
