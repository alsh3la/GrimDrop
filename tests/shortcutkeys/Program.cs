using System.Diagnostics;
using System.Runtime.InteropServices;
using Drop;

// The text box is in a process of its own, because shortcuts don't work in Grim's own windows.
if (args is ["box", var shown])
{
    var thread = new Thread(() =>
    {
        var box = new TextBox { Multiline = true, Dock = DockStyle.Fill, AcceptsReturn = true };
        var form = new Form { Text = "grim box", Width = 600, Height = 300, TopMost = true, StartPosition = FormStartPosition.CenterScreen };
        form.Controls.Add(box);
        box.TextChanged += (_, _) => { try { File.WriteAllText(shown, box.Text, System.Text.Encoding.UTF8); } catch (IOException) { } };
        form.Shown += (_, _) => { form.Activate(); box.Focus(); File.WriteAllText(shown, ""); };
        Application.Run(form);
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();
    return;
}

var file = Path.Combine(Path.GetTempPath(), $"grim-box-{Guid.NewGuid():N}.txt");
using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["box", file]))!;
void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
    if (ok) return;
    process.Kill();
    Environment.Exit(1);
}
string Text() { try { return File.ReadAllText(file); } catch (IOException) { return "?"; } }
bool Wait(Func<bool> until) { for (var i = 0; i < 100; i++) { if (until()) return true; Thread.Sleep(50); } return false; }
void Shows(string text, string what) { var ok = Wait(() => Text() == text); if (!ok) Console.WriteLine($"     expected {text.Replace("\r\n", "⏎")}, got {Text().Replace("\r\n", "⏎")}"); Check(ok, what); }

[DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, nint extra);
[DllImport("user32.dll")] static extern short VkKeyScan(char c);
[DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
[DllImport("user32.dll")] static extern nint GetForegroundWindow();
void Tap(byte key) { keybd_event(key, 0, 0, 0); keybd_event(key, 0, 2, 0); Thread.Sleep(15); }
void Type(string text)
{
    foreach (var c in text)
    {
        var key = VkKeyScan(c);
        var shift = (key & 0x100) != 0;
        if (shift) keybd_event(0x10, 0, 0, 0);
        Tap((byte)key);
        if (shift) keybd_event(0x10, 0, 2, 0);
    }
}
void Clear() { keybd_event(0x11, 0, 0, 0); Tap((byte)'A'); keybd_event(0x11, 0, 2, 0); Tap(0x2E); Wait(() => Text() == ""); }

Check(Wait(() => File.Exists(file)), "the text box is open");
process.Refresh();
SetForegroundWindow(process.MainWindowHandle);
Check(Wait(() => GetForegroundWindow() == process.MainWindowHandle), "and in front");

var settings = Path.GetTempFileName();
var list = new TextShortcuts(settings);
using var keys = new TextShortcutKeys(list);
Type(";mail "); Shows(";mail ", "no shortcuts yet: everything arrives as typed"); Clear();
list.Put(null, ";mail", "rs@example.com");
list.Put(null, ";sig", "Best,\nRS");
list.Put(null, ";to", "Dear {cursor}, thanks 👍");
list.Put(null, ":W?", "Shift مرحبا");
Thread.Sleep(300);

Type("to ;mail now"); Shows("to rs@example.com now", "becomes its text, and typing goes on"); Clear();
Type(";sig"); Shows("Best,\r\nRS", "two lines"); Clear();
Type(";toRS"); Shows("Dear RS, thanks 👍", "the cursor goes to its place"); Clear();
Type(":W?ab"); Shows("Shift مرحباab", "with Shift still down, other letters"); Clear();
Type(";mai"); Tap(0x25); Type("l"); Shows(";mali", "an arrow in between: nothing"); Clear();
Type(";max"); Tap(8); Type("il"); Shows("rs@example.com", "a corrected letter"); Clear();
Type(";mai"); keybd_event(0x11, 0, 0, 0); Tap((byte)'A'); keybd_event(0x11, 0, 2, 0); Tap(0x23); Type("l"); Shows(";mail", "a command in between: nothing"); Clear();
GameGuard.SetGame(@"C:\game.exe"); Thread.Sleep(300);
Type(";mail"); Shows(";mail", "not while a game runs"); Clear();
GameGuard.SetGame(null); Thread.Sleep(300);
Type(";mail"); Shows("rs@example.com", "again after the game"); Clear();
list.On = false; Thread.Sleep(300);
Type(";mail"); Shows(";mail", "off"); Clear();
process.Kill();
File.Delete(settings);
Console.WriteLine("Text shortcut keys OK");
