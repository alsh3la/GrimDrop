using System.Text.Json.Nodes;

namespace GrimPlugins;

/// What came of something Grim was asked to do, in plain words.
public sealed record GrimAnswer(string Text, bool Failed = false)
{
    public static GrimAnswer Wrong(string text) => new(text, true);
}

/// Everything Grim offers an add-on. Nothing else of Grim is meant to be used, so Grim can change without breaking add-ons.
/// All of it may be called from any thread.
public interface IGrim
{
    /// The add-on's own folder. It's deleted when the add-on is removed; what is in its "keep" folder goes along in backups (small text files).
    string Folder { get; }
    /// A folder that add-ons with the same word under "shares" in plugin.json have together.
    string Shared(string name);

    /// A message for the add-on's page, and for its part of Spotlight's window while that's open.
    void Show(object message);
    /// Runs it in Grim's own thread, where everything that the add-on remembers should be changed.
    void Run(Action what);
    /// Windows' notification; a click opens the add-on's page.
    void Notice(string title, string text);
    void Log(string text, Exception? problem = null);

    /// Somebody looks at Grim or at Spotlight's window.
    bool Watched { get; }
    bool GameRunning { get; }
    event Action? GameChanged;

    /// Opens or closes the add-on's part of Spotlight's window.
    void TogglePanel();
    /// A web page, in the browser.
    void OpenLink(string url);
    void Copy(string text);
    void ShowInFolder(string path);
    /// Windows' own windows to choose a file. Null when nothing was chosen.
    Task<string?> PickFileAsync(params string[] types);
    Task<string?> SaveFileAsync(string name);

    /// Something Grim can do, by its name: the list is in Plugins/README.md.
    Task<GrimAnswer> DoAsync(string what, JsonObject with, CancellationToken ct = default);
}

/// An add-on: one class like this in its plugin.dll. Made when it's turned on, and disposed when it's turned off.
public abstract class GrimPlugin : IDisposable
{
    public abstract void Start(IGrim grim);
    /// From the add-on's page or its part of Spotlight's window. Comes in Grim's own thread.
    public abstract Task OnMessageAsync(string what, JsonObject data);
    /// Its shortcut was pressed.
    public virtual void OnShortcut() { }
    /// What it is doing now, when Grim shouldn't restart because of it.
    public virtual string? Busy => null;
    public abstract void Dispose();
}
