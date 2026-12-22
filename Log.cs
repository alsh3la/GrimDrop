using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Drop;

/// A small local log: %LOCALAPPDATA%\Grim\logs\grim-YYYY-MM-DD.log, kept 7 days. Never contains clipboard text,
/// OCR text, file contents or keys — only what happened (connections, errors, actions from other devices).
public static class Log
{
    private static readonly object Gate = new();
    private static string Folder => AppPaths.File("logs");
    private static DateOnly _pruned;

    public static void Info(string area, string message) => Write("INFO", area, message);
    public static void Warn(string area, string message) => Write("WARN", area, message);

    public static void Error(string area, string message, Exception? ex = null) =>
        Write("ERROR", area, ex is null ? message : $"{message}\n{ex}");

    private static readonly Dictionary<string, (DateTime At, int Skipped)> Quieted = [];

    /// An error the code carries on from. Only its type, code and place are logged: messages can hold file names.
    /// The same place is logged at most every 10 minutes.
    public static void Quiet(Exception ex, [CallerFilePath] string file = "", [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
    {
        if (ex is OperationCanceledException or ObjectDisposedException) return;     // normal when something is closed
        var where = $"{file[(file.LastIndexOfAny(['\\', '/']) + 1)..]}:{line} {member}";
        var skipped = 0;
        lock (Quieted)
        {
            if (Quieted.TryGetValue(where, out var last))
            {
                if (DateTime.Now - last.At < TimeSpan.FromMinutes(10)) { Quieted[where] = (last.At, last.Skipped + 1); return; }
                skipped = last.Skipped;
            }
            Quieted[where] = (DateTime.Now, 0);
        }
        Write("QUIET", "ignored", $"{where}: {ex.GetType().Name} 0x{ex.HResult:X8}{(skipped > 0 ? $" ({skipped} more since the last line)" : "")}");
    }

    private static void Write(string level, string area, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var today = DateOnly.FromDateTime(DateTime.Now);
                File.AppendAllText(Path.Combine(Folder, $"grim-{today:yyyy-MM-dd}.log"),
                    $"{DateTime.Now:HH:mm:ss.fff} {level,-5} [{area}] {message.ReplaceLineEndings("\n  ")}\n", Encoding.UTF8);
                if (_pruned != today) Prune(today);
            }
        }
        catch { }                                      // logging must never break the app
    }

    private static void Prune(DateOnly today)
    {
        _pruned = today;
        foreach (var file in Directory.EnumerateFiles(Folder, "grim-*.log"))
            try { if (File.GetLastWriteTime(file) < DateTime.Now.AddDays(-7)) File.Delete(file); } catch { }
    }

    public static string FolderPath
    {
        get { Directory.CreateDirectory(Folder); return Folder; }
    }

    /// The last `count` lines from the newest log files.
    public static string Recent(int count = 300)
    {
        try
        {
            lock (Gate)
            {
                var lines = new List<string>();
                foreach (var file in Directory.EnumerateFiles(Folder, "grim-*.log").OrderByDescending(f => f))
                {
                    lines.InsertRange(0, File.ReadAllLines(file));
                    if (lines.Count >= count) break;
                }
                return string.Join("\n", lines.TakeLast(count));
            }
        }
        catch { return "(no log yet)"; }
    }

    public static string Version =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "?";

    /// Everything useful for a bug report, ready to paste.
    public static string Diagnostics(string? webView, string? gpu)
    {
        bool admin;
        try { using var id = WindowsIdentity.GetCurrent(); admin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
        catch { admin = false; }
        var sb = new StringBuilder();
        sb.AppendLine($"Grim {Version} ({RuntimeInformation.ProcessArchitecture})");
        sb.AppendLine($"Windows: {RuntimeInformation.OSDescription}");
        sb.AppendLine($".NET: {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"WebView2: {webView ?? "?"}");
        sb.AppendLine($"GPU: {gpu ?? "?"}");
        sb.AppendLine($"Administrator: {(admin ? "yes" : "no")}");
        sb.AppendLine($"Data: {AppPaths.Data}");
        sb.AppendLine();
        sb.AppendLine("--- Recent log ---");
        sb.AppendLine(Recent());
        return sb.ToString();
    }
}
