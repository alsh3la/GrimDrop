using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Drop;

/// Grim's own entry point (instead of the XAML-generated one).
/// A one-file Grim.exe unpacks its native DLLs (Microsoft.ui.xaml.dll, WebView2Loader.dll…) into
/// %TEMP%\.net\Grim\<id>\, but Windows looks for them next to Grim.exe, so WinUI failed to start with
/// FileNotFoundException 0x8007007E. Adding the unpack folder to the DLL search path fixes that.
/// If starting still fails, the details go to %LOCALAPPDATA%\Grim\logs\startup-error.txt and a message box.
public static class Program
{
    private static readonly StringBuilder Trace = new();

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var baseDir = AppContext.BaseDirectory.TrimEnd('\\');
            var exeDir = Path.GetDirectoryName(Environment.ProcessPath)?.TrimEnd('\\');
            Note($"Grim {Log.Version} · exe {Environment.ProcessPath} · base {baseDir} · {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}");
            if (!string.Equals(baseDir, exeDir, StringComparison.OrdinalIgnoreCase))
            {
                Note($"One-file: SetDllDirectory {SetDllDirectory(baseDir)} ({Marshal.GetLastWin32Error()}), AddDllDirectory {AddDllDirectory(baseDir) != IntPtr.Zero}");
                // Load the WinUI DLLs from the unpack folder by full path, so later loads by name find them already in memory.
                foreach (var dll in new[] { "Microsoft.WindowsAppRuntime.dll", "Microsoft.ui.xaml.dll", "Microsoft.UI.Xaml.Controls.dll" })
                {
                    var path = Path.Combine(baseDir, dll);
                    var handle = LoadLibraryEx(path, IntPtr.Zero, 0x00000008 /* LOAD_WITH_ALTERED_SEARCH_PATH */);
                    Note($"{dll}: {(File.Exists(path) ? "found" : "MISSING")}, load {(handle != IntPtr.Zero ? "ok" : $"failed {Marshal.GetLastWin32Error()}")}");
                }
            }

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
            Note(ex.ToString());
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grim", "logs", "startup-error.txt");
            try { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, Trace.ToString()); } catch { }
            MessageBox(IntPtr.Zero, $"Grim couldn't start.\n\n{ex.GetType().Name}: {ex.Message}\n\nDetails were saved to:\n{file}", "Grim", 0x10);
            return 1;
        }
    }

    private static void Note(string line) => Trace.AppendLine($"{DateTime.Now:HH:mm:ss.fff} {line}");

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr AddDllDirectory(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr hwnd, string text, string caption, uint type);
}
