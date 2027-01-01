using System.Runtime.CompilerServices;

namespace Drop;

/// Grim's log, as the shared files know it. An add-on sets where it goes.
public static class Log
{
    public static Action<string, Exception?> To { get; set; } = (_, _) => { };
    public static void Info(string area, string text) => To(text, null);
    public static void Warn(string area, string text) => To(text, null);
    public static void Error(string area, string text, Exception? ex = null) => To(text, ex);
    public static void Quiet(Exception ex, [CallerMemberName] string member = "") { if (ex is not (OperationCanceledException or ObjectDisposedException)) To($"{member}: {ex.GetType().Name}", null); }
}
