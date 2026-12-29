using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Drop;

/// Text shortcuts on the keyboard: sees the keys, and replaces a finished shortcut with its text (TextShortcuts.cs).
/// Nothing that is typed is kept, logged or sent: only the last few letters are in memory, and they're forgotten when another
/// window, a click, Enter or an arrow comes in between.
/// Not in the way of games: while one runs the keyboard isn't looked at at all (GameGuard), and nothing is typed into a full screen.
/// Windows running as administrator don't show their keys to Grim, so shortcuts don't work in them.
internal sealed class TextShortcutKeys : IDisposable
{
    private readonly TextShortcuts _shortcuts;
    private readonly TextShortcuts.Typed _typed = new();
    private readonly ConcurrentQueue<TextShortcuts.Item> _toType = new();
    private readonly HookProc _hook;                       // kept here: Windows only has a pointer to it
    private readonly Thread _thread;
    private readonly HashSet<uint> _held = [];             // Shift, Ctrl and Alt keys that are down
    private uint _threadId;
    private IntPtr _installed, _window;
    private volatile bool _closing;
    private long _lastKey;

    /// Marks the keys Grim types itself.
    private const nint Ours = 0x4772696D;

    public TextShortcutKeys(TextShortcuts shortcuts)
    {
        _shortcuts = shortcuts;
        _hook = OnKey;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "Text shortcuts", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        ready.Wait();
        _shortcuts.Changed += Look;
        GameGuard.Changed += Look;
        Look();
    }

    /// Should the keyboard be looked at? Asked again when something changed.
    private void Look() => PostThreadMessage(_threadId, WmLook, 0, 0);

    private void Run(ManualResetEventSlim ready)
    {
        PeekMessage(out _, 0, 0, 0, 0);                    // makes the thread's message queue
        _threadId = GetCurrentThreadId();
        ready.Set();
        // Windows drops a hook without a word when the PC was too busy to answer once, so it's put in again now and then.
        SetTimer(0, 0, 5 * 60 * 1000, 0);
        while (!_closing && GetMessage(out var message, 0, 0, 0) > 0)
            try
            {
                switch (message.Id)
                {
                    case WmLook: case WmTimer: Install(); break;
                    case WmType:
                        while (_toType.TryDequeue(out var item))
                        {
                            // Which keys are held is asked right before: pressing one again that was just let go would leave it stuck.
                            var keys = Keys(item, _held.Where(Down).ToList());
                            if (SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>()) != keys.Length) Log.Warn("shortcuts", "Windows didn't take every key");
                        }
                        break;
                }
            }
            catch (Exception ex) { Log.Quiet(ex); }
        Uninstall();
    }

    private void Install()
    {
        Uninstall();
        if (_closing || !_shortcuts.On || _shortcuts.Items.Count == 0 || GameGuard.GameRunning) return;
        _installed = SetWindowsHookEx(WhKeyboardLl, _hook, GetModuleHandle(null), 0);
        if (_installed == 0) Log.Warn("shortcuts", $"Windows refused the keyboard: {Marshal.GetLastWin32Error()}");
    }

    private void Uninstall()
    {
        if (_installed != 0) UnhookWindowsHookEx(_installed);
        _installed = 0;
        _held.Clear();
        _typed.Forget();
    }

    private IntPtr OnKey(int code, IntPtr what, IntPtr data)
    {
        try
        {
            if (code == 0 && Marshal.PtrToStructure<KeyInfo>(data) is var key && key.Extra != Ours && Take(key, (uint)what is WmKeyDown or WmSysKeyDown))
                return 1;                                  // the last letter of a shortcut: its text comes instead
        }
        catch (Exception ex) { Log.Quiet(ex); }
        return CallNextHookEx(0, code, what, data);
    }

    /// True when the key finished a shortcut and shouldn't arrive.
    private bool Take(KeyInfo key, bool down)
    {
        if (key.Key is >= VkLShift and <= VkRMenu)
        {
            if (down) _held.Add(key.Key); else _held.Remove(key.Key);
            return false;
        }
        if (!down || key.Key == VkCapital) return false;

        var window = GetForegroundWindow();
        var now = Environment.TickCount64;
        if (window != _window || now - _lastKey > 10_000 || GetAsyncKeyState(VkLButton) != 0 || GetAsyncKeyState(VkRButton) != 0) _typed.Forget();
        _window = window;
        _lastKey = now;

        // Asked from Windows as well: a key that was down before Grim looked isn't in _held.
        bool ctrl = Down(VkControl), alt = Down(VkMenu), shift = Down(VkShift);
        if (ctrl != alt || Down(VkLWin) || Down(VkRWin)) { _typed.Forget(); return false; }     // a command. Ctrl and Alt together are AltGr: a letter
        if (key.Key == VkBack) { _typed.Back(); return false; }

        var thread = GetWindowThreadProcessId(window, out var process);
        TextShortcuts.Item? found = null;
        if (key.Key == VkPacket) found = _typed.Add((char)key.Scan, _shortcuts.Items);
        else
        {
            var state = new byte[256];
            if (shift) state[VkShift] = 0x80;
            if (ctrl) state[VkControl] = state[VkMenu] = 0x80;
            var letters = new char[8];
            // 4: leaves the keyboard as it is, or an accent typed before the letter would be lost.
            var count = ToUnicodeEx(key.Key, key.Scan, state, letters, letters.Length, 4, GetKeyboardLayout(thread));
            if (count < 0) return false;                   // an accent that waits for its letter
            if (count == 0) { _typed.Forget(); return false; }
            for (var i = 0; i < count; i++) found = _typed.Add(letters[i], _shortcuts.Items);
        }
        // In Grim's own window the shortcut is being written, not used.
        if (found is null || process == Environment.ProcessId || GameGuard.Active) return false;

        _toType.Enqueue(found);
        return PostThreadMessage(_threadId, WmType, 0, 0);
    }

    private static bool Down(uint key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    /// The shortcut's letters go, its text comes. The last letter never arrived, so there is one less to remove.
    private static Input[] Keys(TextShortcuts.Item item, List<uint> held)
    {
        var (text, back) = TextShortcuts.Expand(item.Text, DateTime.Now);
        var keys = new List<Input>(text.Length * 2 + 32);
        foreach (var key in held) keys.Add(Press(key, false));   // Shift is often still down; it would select instead of move
        void Tap(uint key) { keys.Add(Press(key, true)); keys.Add(Press(key, false)); }
        for (var i = 1; i < item.Keys.Length; i++) Tap(VkBack);
        foreach (var letter in text)
        {
            // Shift+Enter is a new line everywhere; Enter alone would send the message in a chat.
            if (letter == '\n') { keys.Add(Press(VkLShift, true)); Tap(VkReturn); keys.Add(Press(VkLShift, false)); continue; }
            keys.Add(Letter(letter, true));
            keys.Add(Letter(letter, false));
        }
        for (var i = 0; i < back; i++) Tap(VkLeft);
        foreach (var key in held) keys.Add(Press(key, true));
        return [.. keys];
    }

    private static Input Press(uint key, bool down) => new()
    {
        Type = 1, Key = (ushort)key, Extra = Ours, Scan = (ushort)MapVirtualKey(key, 0),
        Flags = (down ? 0 : KeyUp) | (key is VkLeft or VkRControl or VkRMenu ? ExtendedKey : 0),
    };

    private static Input Letter(char letter, bool down) => new() { Type = 1, Scan = letter, Extra = Ours, Flags = UnicodeKey | (down ? 0 : KeyUp) };

    public void Dispose()
    {
        _shortcuts.Changed -= Look;
        GameGuard.Changed -= Look;
        _closing = true;
        PostThreadMessage(_threadId, WmLook, 0, 0);
        _thread.Join(2000);
    }

    private const int WhKeyboardLl = 13;
    private const uint WmKeyDown = 0x100, WmSysKeyDown = 0x104, WmTimer = 0x113, WmLook = 0x8001, WmType = 0x8002;
    private const uint VkLButton = 1, VkRButton = 2, VkBack = 8, VkReturn = 13, VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12, VkCapital = 0x14,
        VkLeft = 0x25, VkLWin = 0x5B, VkRWin = 0x5C, VkLShift = 0xA0, VkRControl = 0xA3, VkRMenu = 0xA5, VkPacket = 0xE7;
    private const uint ExtendedKey = 1, KeyUp = 2, UnicodeKey = 4;

    private delegate IntPtr HookProc(int code, IntPtr what, IntPtr data);

    [StructLayout(LayoutKind.Sequential)] private struct KeyInfo { public uint Key, Scan, Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Message { public IntPtr Window; public uint Id; public IntPtr W, L; public uint Time; public int X, Y; }
    /// INPUT with a KEYBDINPUT in it, on 64-bit Windows.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
        [FieldOffset(24)] public nint Extra;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int kind, HookProc hook, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr what, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern int GetMessage(out Message message, IntPtr window, uint first, uint last);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Message message, IntPtr window, uint first, uint last, uint remove);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint id, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr window, IntPtr id, uint milliseconds, IntPtr call);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(uint key);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint kind);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint key, uint scan, byte[] state, [Out] char[] letters, int size, uint flags, IntPtr layout);
}
