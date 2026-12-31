using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;
using WinRT.Interop;

namespace Drop;

/// The small window with a translation or what a code says (Web\translate.html). Its page also runs the translator, so it exists, hidden, whenever something is translated.
internal sealed class TranslateWindow(string packs)
{
    private const int WidthDip = 500;

    private Window? _window;
    private WebView2? _web;
    private Task? _made;
    private bool _visible;
    private (int X, int Y, int W, int H) _about;       // what was chosen on the screen
    private PointInt32? _put;                          // where Grim put the window; elsewhere means it was moved by hand
    private int _heightDip = 130, _next;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<string[]>> _work = new();

    /// Stays when another window is clicked.
    public bool Stay { get; set; }
    public bool Visible => _visible;
    /// A button on the page.
    public event Action<string, JsonNode?>? Pressed;

    /// Shows it beside this part of the screen, with what the page should say.
    public async Task ShowAsync(Area about, object view)
    {
        await MakeAsync();
        _about = (about.X, about.Y, about.Width, about.Height);
        _put = null;
        Post(view);
        Place();
        _window!.AppWindow.Show();
        _window.Activate();
        SetForegroundWindow(WindowNative.GetWindowHandle(_window));
        _visible = true;
        _web!.Focus(FocusState.Programmatic);
    }

    public void Update(object view) { if (_visible) Post(view); }

    public void Hide()
    {
        if (!_visible) return;
        _visible = false;
        _window?.AppWindow.Hide();
    }

    /// `steps`: each one's name, such as "ar-en", and the address of its files.
    public async Task<string[]> TranslateAsync(IEnumerable<(string Pair, string Url)> steps, IEnumerable<string> texts)
    {
        await MakeAsync();
        var id = Interlocked.Increment(ref _next);
        var answer = _work[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Post(new { type = "work", id, steps = steps.Select(s => new { pair = s.Pair, url = s.Url }), texts });
            return await answer.Task.WaitAsync(TimeSpan.FromMinutes(2));
        }
        catch (TimeoutException) { throw new IOException("The translation took too long. Try a shorter text."); }
        finally { _work.TryRemove(id, out _); }
    }

    private Task MakeAsync() => _made is { IsFaulted: false } ? _made : _made = CreateAsync();

    private async Task CreateAsync()
    {
        _web = new WebView2 { DefaultBackgroundColor = Windows.UI.Color.FromArgb(255, 0x0C, 0x0C, 0x12) };
        _window = new Window { Content = _web, Title = "Grim Translate" };
        var app = _window.AppWindow;
        app.IsShownInSwitchers = false;
        app.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Grim.ico"));
        if (app.Presenter is OverlappedPresenter p)
        {
            p.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            p.IsResizable = p.IsMaximizable = p.IsMinimizable = false;
            p.IsAlwaysOnTop = true;
        }
        app.Closing += (_, e) => { e.Cancel = true; Hide(); };
        _window.Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated && !Stay) Hide(); };

        var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, AppPaths.File("WebView2"), new CoreWebView2EnvironmentOptions());
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = s.IsZoomControlEnabled = s.IsStatusBarEnabled = s.AreBrowserAcceleratorKeysEnabled = s.AreDevToolsEnabled = false;
        try { s.IsNonClientRegionSupportEnabled = true; } catch (Exception ex) { Log.Quiet(ex); }         // an older WebView2: it just can't be dragged
        core.SetVirtualHostNameToFolderMapping(WebBridge.Host, Path.Combine(AppContext.BaseDirectory, "Web"), CoreWebView2HostResourceAccessKind.DenyCors);
        Directory.CreateDirectory(packs);
        core.SetVirtualHostNameToFolderMapping(TranslatePacks.Host, packs, CoreWebView2HostResourceAccessKind.Allow);
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith($"https://{WebBridge.Host}/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += OnMessage;
        core.ProcessFailed += (_, e) =>
        {
            Log.Warn("translate", $"The page stopped: {e.ProcessFailedKind}");
            foreach (var w in _work.Values) w.TrySetException(new IOException("The translator stopped. Try again."));
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) core.Reload();
        };
        var loaded = new TaskCompletionSource();
        core.NavigationCompleted += (_, _) => loaded.TrySetResult();
        core.Navigate($"https://{WebBridge.Host}/translate.html");
        await Task.WhenAny(loaded.Task, Task.Delay(10000));
    }

    private void Post(object message)
    {
        try { _web?.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json)); } catch (Exception ex) { Log.Quiet(ex); }
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var msg = JsonNode.Parse(e.WebMessageAsJson);
            switch (msg?["cmd"]?.GetValue<string>())
            {
                case "done": if (_work.TryGetValue(msg["id"]!.GetValue<int>(), out var ok)) ok.TrySetResult([.. msg["texts"]!.AsArray().Select(t => t?.GetValue<string>() ?? "")]); break;
                case "failed":
                    Log.Warn("translate", "The translator failed");
                    if (_work.TryGetValue(msg["id"]!.GetValue<int>(), out var no)) no.TrySetException(new IOException(msg["error"]?.GetValue<string>() ?? "The translator failed."));
                    break;
                case "size": _heightDip = Math.Max(90, msg["h"]?.GetValue<int>() ?? 130); Place(); break;
                case "hide": Hide(); break;
                case { } cmd: Pressed?.Invoke(cmd, msg); break;
            }
        }
        catch (Exception ex) { Log.Error("translate", "Message failed", ex); }
    }

    private void Place()
    {
        if (_window is null) return;
        var app = _window.AppWindow;
        var middle = new PointInt32(_about.X + _about.W / 2, _about.Y + _about.H / 2);
        var work = DisplayArea.GetFromPoint(middle, DisplayAreaFallback.Nearest).WorkArea;
        var scale = Monitors.Scale(Monitors.At(middle.X, middle.Y).Handle);
        var size = new SizeInt32(Math.Min((int)(WidthDip * scale), work.Width), Math.Min((int)Math.Ceiling(_heightDip * scale) + 2 /* the frame */, work.Height * 6 / 10));
        // Moved by hand: it only changes its size.
        if (_put is { } at && _visible && app.Position != at) { app.Resize(size); return; }
        app.Resize(size);
        var (x, y) = TranslateRules.Place(_about, (work.X, work.Y, work.Width, work.Height), app.Size.Width, app.Size.Height, (int)(10 * scale));
        app.Move(new PointInt32(x, y));
        _put = app.Position;
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
}
