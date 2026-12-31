using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace Drop;

/// The shutdown timer's warning: a small window over everything at the top of the screen, with the time left, Cancel and more time.
/// It never takes the keyboard, so typing goes on where it was and can't press a button by accident.
public sealed class PowerWarning : IDisposable
{
    private readonly PowerTimer _timer;
    private readonly Func<string> _accent;
    private Window? _window;
    private TextBlock? _title, _about;
    private Border? _line;
    private Button? _now;
    private bool _shown;

    public PowerWarning(PowerTimer timer, Func<string> accent)
    {
        (_timer, _accent) = (timer, accent);
        _timer.Changed += Update;
        _timer.Ticked += Update;
    }

    private void Update()
    {
        if (!_timer.Warning) { Hide(); return; }
        if (_window is null) Create();
        var left = Math.Max(0, (int)Math.Ceiling(_timer.Left.TotalSeconds));
        var (doing, now, about) = _timer.Settings.Action switch
        {
            "restart" => ("Restarting", "Restart now", "Save your work. Windows closes your apps."),
            "sleep" => ("Going to sleep", "Sleep now", "Your apps stay open."),
            "lock" => ("Locking", "Lock now", "Your apps stay open."),
            _ => ("Shutting down", "Shut down now", "Save your work. Windows closes your apps."),
        };
        _title!.Text = $"{doing} in {left / 60}:{left % 60:00}";
        _about!.Text = _timer.Settings.Force && _timer.Settings.Action is "shutdown" or "restart" ? "Save your work. Unsaved work in open apps is lost." : about;
        _now!.Content = now;
        if (!_shown) Show();
        else if (left == 10) Chime();
    }

    private void Show()
    {
        _shown = true;
        _line!.Background = new SolidColorBrush(Accents.Fill(_accent()));
        var app = _window!.AppWindow;
        GetCursorPos(out var cursor);
        var area = DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Nearest).WorkArea;
        app.Move(new PointInt32(area.X + area.Width / 2, area.Y + 20));               // on that screen first, for its scale
        var scale = GetDpiForWindow(WindowNative.GetWindowHandle(_window)) / 96.0;
        int w = (int)(440 * scale), h = (int)(162 * scale);
        app.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (int)(20 * scale), w, h));
        app.Show(activateWindow: false);
        Chime();
    }

    private void Hide()
    {
        if (!_shown) return;
        _shown = false;
        _window!.AppWindow.Hide();
    }

    private void Chime()
    {
        if (_timer.Settings.Sound) _ = Task.Run(() => { Beep(880, 140); Beep(660, 220); });
    }

    private void Create()
    {
        var root = new Grid { RequestedTheme = ElementTheme.Dark, Background = new SolidColorBrush(ColorHelper.FromArgb(255, 0x12, 0x11, 0x18)) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _line = new Border { Height = 3 };
        root.Children.Add(_line);

        var body = new StackPanel { Padding = new Thickness(20, 14, 20, 16), Spacing = 4 };
        _title = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold };
        AutomationProperties.SetLiveSetting(_title, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        _about = new TextBlock { Opacity = .7, TextTrimming = TextTrimming.CharacterEllipsis };
        body.Children.Add(_title);
        body.Children.Add(_about);

        var buttons = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 14, 0, 0) };
        Button Put(int column, string text, Action click)
        {
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, Height = 36 };
            b.Click += (_, _) => click();
            Grid.SetColumn(b, column);
            buttons.Children.Add(b);
            return b;
        }
        Put(0, "Cancel", _timer.Stop).FontWeight = FontWeights.SemiBold;
        Put(1, "10 more minutes", () => _timer.Add(10));
        _now = Put(2, "", _timer.Now);
        body.Children.Add(buttons);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        _window = new Window { Content = root, Title = "Grim shutdown timer" };
        var app = _window.AppWindow;
        app.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Grim.ico"));
        app.IsShownInSwitchers = false;
        if (app.Presenter is OverlappedPresenter p)
        {
            p.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            p.IsResizable = p.IsMaximizable = p.IsMinimizable = false;
            p.IsAlwaysOnTop = true;
        }
        // Closed some other way than with its buttons: the PC must not go down without a warning on the screen.
        app.Closing += (_, e) => { e.Cancel = true; _timer.Stop(); };
    }

    public void Dispose()
    {
        _timer.Changed -= Update;
        _timer.Ticked -= Update;
        Hide();
    }

    private struct Point { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("kernel32.dll")] private static extern bool Beep(uint frequency, uint duration);
}
