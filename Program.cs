using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Drop;

/// Grim's own entry point (instead of the XAML-generated one).
/// A one-file Grim.exe unpacks its native DLLs (Microsoft.ui.xaml.dll, WebView2Loader.dll…) into
/// %TEMP%\.net\Grim\<id>\, but Windows looks for them next to Grim.exe, so WinUI failed to start with
/// FileNotFoundException 0x8007007E. Adding the unpack folder to the DLL search path fixes that.
/// In a normal folder build both folders are the same and nothing changes.
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd('\\');
        var exeDir = Path.GetDirectoryName(Environment.ProcessPath)?.TrimEnd('\\');
        if (!string.Equals(baseDir, exeDir, StringComparison.OrdinalIgnoreCase))
        {
            SetDllDirectory(baseDir);
            AddDllDirectory(baseDir);
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
        return 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr AddDllDirectory(string path);
}
