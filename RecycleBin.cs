using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace Drop;

/// Where deleted things go, so they can come back. A stand-in is used in the tests off Windows.
public interface IRecycleBin
{
    /// Why this can't go to the bin, or null when it can. Nothing is ever deleted for good instead.
    string? WhyNot(string path, long size);
    /// Moves a file or folder to the bin. Gives back where it is now, or null when the bin doesn't say. Throws IOException when it didn't work.
    string? Put(string path);
    /// Where something that was at this path is in the bin, the last one if there were more.
    string? Find(string path);
    void Restore(string token, string to);
}

/// Windows' Recycle Bin.
public sealed class RecycleBin : IRecycleBin
{
    public static readonly RecycleBin Windows = new();

    public string? WhyNot(string path, long size)
    {
        const string never = "Grim never deletes anything for good.";
        var root = Path.GetPathRoot(path) ?? "";
        if (path.Length > 258) return "Its path is too long for the Recycle Bin.";
        try { if (new DriveInfo(root).DriveType != DriveType.Fixed) return $"This drive has no Recycle Bin. {never}"; }
        catch { return $"This place has no Recycle Bin. {never}"; }            // a network folder
        try
        {
            // The user can turn the bin off, or it can be too small: Windows would delete the file at once.
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                using (var policy = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer"))
                    if (policy?.GetValue("NoRecycleFiles") is int and not 0) return $"The Recycle Bin is turned off on this PC. {never}";
            var volume = new StringBuilder(60);
            if (!GetVolumeNameForVolumeMountPoint(root, volume, 60)) return null;
            var id = volume.ToString() is var v && v.IndexOf('{') is >= 0 and var a ? v[a..(v.IndexOf('}') + 1)] : "";
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{id}");
            if (key?.GetValue("NukeOnDelete") is int and not 0) return $"The Recycle Bin is turned off for this drive. {never}";
            if (key?.GetValue("MaxCapacity") is int mb && size > (long)(uint)mb << 20) return $"It is larger than the Recycle Bin. {never}";
        }
        catch (Exception ex) { Log.Quiet(ex); }
        return null;
    }

    public string? Put(string path)
    {
        var folder = Directory.Exists(path);
        var op = new ShFileOp
        {
            Func = 3,                                                          // FO_DELETE
            From = path + "\0\0",
            Flags = 0x40 | 0x10 | 0x400 | 0x4 | 0x4000,                        // ALLOWUNDO | NOCONFIRMATION | NOERRORUI | SILENT | WANTNUKEWARNING: Windows asks before it would delete for good
        };
        var code = SHFileOperation(ref op);
        if (code != 0 || op.Aborted || (folder ? Directory.Exists(path) : File.Exists(path)))
            throw new IOException(code is 0x20 or 0x21 ? "It is open in another program." : code is 5 or 0x78 ? "Windows doesn't let you delete it." : "It couldn't be moved to the Recycle Bin. It may be open in another program.");
        // Windows or a virus scanner can hold the bin's note about it for a moment. Without it there is no undo, so that is waited out.
        for (var tries = 0; ; tries++)
        {
            if (Find(path) is { } token) return token;
            if (tries == 20) { Log.Warn("files", "The Recycle Bin doesn't say where a deleted file is"); return null; }
            Thread.Sleep(100);
        }
    }

    /// The bin keeps two files for each deleted one: $R… is the thing itself, $I… says where it was and when it was deleted.
    public string? Find(string path)
    {
        try
        {
            using var me = WindowsIdentity.GetCurrent();
            var bin = Path.Combine(Path.GetPathRoot(path)!, "$Recycle.Bin", me.User!.Value);
            (string Thing, long When)? best = null;
            foreach (var about in Directory.EnumerateFiles(bin, "$I*"))
                try
                {
                    using var note = new FileStream(about, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var b = new byte[note.Length];
                    note.ReadExactly(b);
                    if (b.Length < 28) continue;
                    var version = BitConverter.ToInt64(b, 0);
                    var when = BitConverter.ToInt64(b, 16);
                    var was = version == 2 ? Encoding.Unicode.GetString(b, 28, Math.Min(BitConverter.ToInt32(b, 24) * 2, b.Length - 28)) : Encoding.Unicode.GetString(b, 24, b.Length - 24);
                    if (!was.Split('\0')[0].Equals(path, StringComparison.OrdinalIgnoreCase) || best?.When >= when) continue;
                    var thing = Path.Combine(bin, "$R" + Path.GetFileName(about)[2..]);
                    if (File.Exists(thing) || Directory.Exists(thing)) best = (thing, when);
                }
                catch (IOException) { }
            return best?.Thing;
        }
        catch (Exception ex) { Log.Quiet(ex); return null; }
    }

    public void Restore(string token, string to)
    {
        var folder = Directory.Exists(token);
        if (!folder && !File.Exists(token)) throw new IOException("It isn't in the Recycle Bin any more.");
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (folder) Directory.Move(token, to); else File.Move(token, to);
        try { File.Delete(Path.Combine(Path.GetDirectoryName(token)!, "$I" + Path.GetFileName(token)[2..])); } catch (Exception ex) { Log.Quiet(ex); }
        SHChangeNotify(0x0800_0000, 0, IntPtr.Zero, IntPtr.Zero);              // the bin's icon on the desktop
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOp
    {
        public IntPtr Hwnd;
        public uint Func;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref ShFileOp op);
    [DllImport("shell32.dll")] private static extern void SHChangeNotify(uint what, uint flags, IntPtr a, IntPtr b);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetVolumeNameForVolumeMountPoint(string mount, StringBuilder name, uint size);
}
