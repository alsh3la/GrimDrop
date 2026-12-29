using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Drop;

/// Grim's own entry point (instead of the XAML-generated one), so a failure before the window opens is not silent:
/// the error goes to %LOCALAPPDATA%\Grim\logs\startup-error.txt and a message box.
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // The part that measures the internet per app runs as administrator and has no window (NetMeter.cs).
        if (args is [NetMeter.Argument, var pipe]) return NetMeter.Run(pipe);
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(p =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                new App();
            });
            return 0;
        }
        catch (Exception ex)
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grim", "logs", "startup-error.txt");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} Grim {Log.Version}\nexe {Environment.ProcessPath}\nbase {AppContext.BaseDirectory}\n"
                    + $"MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY={Environment.GetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY")}\n\n{ex}");
            }
            catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
            MessageBox(IntPtr.Zero, $"Grim couldn't start.\n\n{ex.GetType().Name}: {ex.Message}\n\nDetails were saved to:\n{file}", "Grim", 0x10);
            return 1;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr hwnd, string text, string caption, uint type);
}
