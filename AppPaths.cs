using System.Runtime.InteropServices;

namespace Drop;

/// Where Grim keeps its data. The app used to be called Drop: its folders are moved to the new names once.
public static class AppPaths
{
    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string Downloads =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// %LOCALAPPDATA%\Grim: identity key, paired devices, settings, WebView2 data.
    public static string Data { get; } = Migrate(Path.Combine(LocalAppData, "Drop"), Path.Combine(LocalAppData, "Grim"));

    /// Downloads\Grim: the default folder for received files.
    public static string DefaultReceive { get; } = Migrate(Path.Combine(Downloads, "Drop"), Path.Combine(Downloads, "Grim"), create: false);

    /// Downloads, also when it was moved to another drive (Environment.SpecialFolder doesn't know it).
    public static string UserDownloads
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return Downloads;
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            try { return SHGetKnownFolderPath(id, 0, IntPtr.Zero) is { Length: > 0 } path ? path : Downloads; }
            catch (Exception ignoredEx) { Log.Quiet(ignoredEx); return Downloads; }
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern string SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token);

    public static string File(string name) => Path.Combine(Data, name);

    private static string Migrate(string old, string current, bool create = true)
    {
        try
        {
            if (!Directory.Exists(current) && Directory.Exists(old))
            {
                try { Directory.Move(old, current); }
                catch { Copy(old, current); }              // e.g. another drive or a file in use: copy what we can
            }
            if (create) Directory.CreateDirectory(current);
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        return current;
    }

    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
            try { System.IO.File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: false); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        foreach (var dir in Directory.EnumerateDirectories(from))
            Copy(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
