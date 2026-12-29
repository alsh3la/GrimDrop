using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.FileProperties;
using WinRT.Interop;

namespace Drop;

/// One thing on the Shelf: a file or folder (text and pictures dropped on it are saved as files first).
public sealed class ShelfItem
{
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\')) is { Length: > 0 } n ? n : Path;
    public bool IsFolder => Directory.Exists(Path);
    public IStorageItem? Storage { get; set; }
}

/// Shelf: a small window on the side of the screen to collect files while you work, then drag them all out at once,
/// send them to your iPhone, zip them or copy their paths. Drag something to the right edge of the screen to open it.
public sealed class Shelf : IDisposable
{
    private readonly MainWindow _main;
    private readonly DispatcherQueue _ui;
    private readonly string _folder = AppPaths.File("shelf");          // text and pictures dropped on the Shelf
    private readonly string _file = AppPaths.File("shelf.json");
    private readonly ObservableCollection<ShelfItem> _items = [];
    private readonly EdgeDropZone _edge;
    private Config _config;
    private Window? _window;
    private ListView? _list;
    private TextBlock? _count, _empty, _status;
    private Border? _dragAll;
    private bool _draggingOut, _visible;

    public sealed class Config
    {
        public List<string> Items { get; set; } = [];
        public bool EdgeZone { get; set; } = true;
    }

    public Shelf(MainWindow main, DispatcherQueue ui)
    {
        _main = main;
        _ui = ui;
        try { _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(_file)) ?? new(); }
        catch { _config = new(); }
        foreach (var path in _config.Items.Where(p => File.Exists(p) || Directory.Exists(p))) _items.Add(new ShelfItem { Path = path });
        _items.CollectionChanged += (_, _) => { Save(); Changed?.Invoke(); };
        _edge = new EdgeDropZone(ui, paths => { Add(paths); Show(); }, () => Accents.Fill(_main.Session.Accent));
        _edge.Enabled = _config.EdgeZone;
        _main.Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DropSession.Accent) && _dragAll is not null) _dragAll.Background = AccentBrush();
        };
    }

    /// The accent colour, see-through, for "Drag all".
    private SolidColorBrush AccentBrush()
    {
        var fill = Accents.Fill(_main.Session.Accent);
        return new SolidColorBrush(ColorHelper.FromArgb(0x55, fill.R, fill.G, fill.B));
    }

    public event Action? Changed;
    public int Count => _items.Count;
    public bool EdgeZone
    {
        get => _config.EdgeZone;
        set { _config.EdgeZone = value; _edge.Enabled = value; Save(); Changed?.Invoke(); }
    }

    // MARK: Items

    public void Add(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            var full = System.IO.Path.GetFullPath(path);
            if (_items.Any(i => string.Equals(i.Path, full, StringComparison.OrdinalIgnoreCase))) continue;
            if (!File.Exists(full) && !Directory.Exists(full)) continue;
            _items.Add(new ShelfItem { Path = full });
        }
        Render();
    }

    /// Clipboard text or picture → a file on the Shelf.
    public async Task AddClipboardAsync()
    {
        var view = Clipboard.GetContent();
        await AddFromAsync(view);
        Show();
    }

    private async Task AddFromAsync(DataPackageView view)
    {
        try
        {
            if (view.Contains(StandardDataFormats.StorageItems))
            {
                var items = await view.GetStorageItemsAsync();
                Add(items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)));
            }
            else if (view.Contains(StandardDataFormats.Bitmap))
            {
                var stream = await (await view.GetBitmapAsync()).OpenReadAsync();
                var path = NewFile("Picture", ".png");
                await using (var target = File.Create(path))
                    await stream.AsStreamForRead().CopyToAsync(target);
                Add([path]);
            }
            else if (view.Contains(StandardDataFormats.Text))
            {
                var text = await view.GetTextAsync();
                if (string.IsNullOrWhiteSpace(text)) return;
                var path = NewFile("Text", ".txt");
                await File.WriteAllTextAsync(path, text);
                Add([path]);
            }
        }
        catch (Exception ex) { SetStatus($"Couldn't add that: {ex.Message}"); }
    }

    private string NewFile(string kind, string ext)
    {
        Directory.CreateDirectory(_folder);
        return System.IO.Path.Combine(_folder, $"{kind} {DateTime.Now:yyyy-MM-dd HHmmss}{ext}");
    }

    private void Remove(ShelfItem item)
    {
        _items.Remove(item);
        DeleteIfOurs(item.Path);
        Render();
    }

    public void Clear()
    {
        foreach (var item in _items.ToList()) DeleteIfOurs(item.Path);
        _items.Clear();
        Render();
    }

    /// Text, pictures and zips the Shelf made itself are deleted with it; your own files never are.
    private void DeleteIfOurs(string path)
    {
        try { if (path.StartsWith(_folder + "\\", StringComparison.OrdinalIgnoreCase) && File.Exists(path)) File.Delete(path); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    private void Save()
    {
        _config.Items = _items.Select(i => i.Path).ToList();
        try { File.WriteAllText(_file, JsonSerializer.Serialize(_config)); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    // MARK: Actions

    private IEnumerable<ShelfItem> Chosen()
    {
        var selected = _list?.SelectedItems.OfType<FrameworkElement>().Select(e => e.Tag).OfType<ShelfItem>().ToList() ?? [];
        return selected.Count > 0 ? selected : _items.ToList();
    }

    private void SendToDevices()
    {
        var paths = Chosen().Select(i => i.Path).ToList();
        if (paths.Count == 0) return;
        if (!_main.Session.Devices.Any(d => d.IsConnected)) { SetStatus("Connect your iPhone or Mac first (Grim › Devices)."); return; }
        _main.Session.Send(paths);
        SetStatus($"Sending {paths.Count} item{(paths.Count == 1 ? "" : "s")}…");
    }

    private async Task ZipAsync()
    {
        var items = Chosen().ToList();
        if (items.Count == 0) return;
        SetStatus("Zipping…");
        try
        {
            var zip = NewFile("Shelf", ".zip");
            await Task.Run(() =>
            {
                using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
                foreach (var item in items)
                {
                    if (Directory.Exists(item.Path))
                    {
                        var root = System.IO.Path.GetDirectoryName(item.Path.TrimEnd('\\'))!;
                        foreach (var file in Directory.EnumerateFiles(item.Path, "*", SearchOption.AllDirectories))
                            archive.CreateEntryFromFile(file, System.IO.Path.GetRelativePath(root, file).Replace('\\', '/'), CompressionLevel.Optimal);
                    }
                    else if (File.Exists(item.Path)) archive.CreateEntryFromFile(item.Path, item.Name, CompressionLevel.Optimal);
                }
            });
            Add([zip]);
            SetStatus($"Made {System.IO.Path.GetFileName(zip)} · {SpotlightSearch.SizeText(new FileInfo(zip).Length)}");
        }
        catch (Exception ex) { SetStatus($"Couldn't zip: {ex.Message}"); }
    }

    private async Task CopyFilesAsync()
    {
        var storage = await StorageItemsAsync(Chosen());
        if (storage.Count == 0) return;
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetStorageItems(storage);
        Clipboard.SetContent(package);
        Clipboard.Flush();
        SetStatus($"Copied {storage.Count} item{(storage.Count == 1 ? "" : "s")}: paste in a folder.");
    }

    private void CopyPaths()
    {
        var text = string.Join(Environment.NewLine, Chosen().Select(i => i.Path));
        if (text.Length == 0) return;
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
        SetStatus("Paths copied.");
    }

    private static async Task<List<IStorageItem>> StorageItemsAsync(IEnumerable<ShelfItem> items)
    {
        var list = new List<IStorageItem>();
        foreach (var item in items)
        {
            try
            {
                item.Storage ??= Directory.Exists(item.Path)
                    ? await StorageFolder.GetFolderFromPathAsync(item.Path)
                    : await StorageFile.GetFileFromPathAsync(item.Path);
                list.Add(item.Storage);
            }
            catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        }
        return list;
    }

    // MARK: Window

    public void Toggle() { if (_visible) Hide(); else Show(); }

    public void Show()
    {
        if (_window is null) Create();
        var app = _window!.AppWindow;
        var hwnd = WindowNative.GetWindowHandle(_window);
        var scale = GetDpiForWindow(hwnd) / 96.0;
        GetCursorPos(out var cursor);
        var area = DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Nearest).WorkArea;
        int w = (int)(330 * scale), h = (int)(470 * scale), margin = (int)(14 * scale);
        app.MoveAndResize(new RectInt32(area.X + area.Width - w - margin, area.Y + (area.Height - h) / 2, w, h));
        app.Show();
        _window.Activate();
        _visible = true;
        Render();
        _ = LoadStorageAsync();
    }

    public void Hide()
    {
        if (_window is null) return;
        _window.AppWindow.Hide();
        _visible = false;
    }

    private async Task LoadStorageAsync() => await StorageItemsAsync(_items.Where(i => i.Storage is null).ToList());

    private void Create()
    {
        var root = new Grid { RequestedTheme = ElementTheme.Dark, Padding = new Thickness(14), RowSpacing = 10, AllowDrop = true };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header: title, count, "drag all", close.
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = "Shelf", FontSize = 20, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _count = new TextBlock { Opacity = .6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 3, 0, 0) };
        _dragAll = new Border
        {
            CanDrag = true, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 4, 10, 4),
            Background = AccentBrush(),
            Child = new TextBlock { Text = "⠿ Drag all", FontSize = 12 },
        };
        ToolTipService.SetToolTip(_dragAll, "Drag everything on the Shelf into a folder or app");
        _dragAll.DragStarting += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            _draggingOut = true;
            var storage = await StorageItemsAsync(_items);
            e.Data.RequestedOperation = DataPackageOperation.Copy;
            e.Data.SetStorageItems(storage);
            deferral.Complete();
        };
        _dragAll.DropCompleted += (_, _) => _draggingOut = false;
        var close = IconButton("", "Close (Esc)", Hide);
        Grid.SetColumn(_count, 1);
        Grid.SetColumn(_dragAll, 2);
        Grid.SetColumn(close, 3);
        header.Children.Add(title);
        header.Children.Add(_count);
        header.Children.Add(_dragAll);
        header.Children.Add(close);
        root.Children.Add(header);

        // The list: drag items out, double-click opens, right-click for more.
        _list = new ListView { SelectionMode = ListViewSelectionMode.Extended, CanDragItems = true, IsDoubleTapEnabled = true };
        _list.DragItemsStarting += (_, e) =>
        {
            _draggingOut = true;
            var items = e.Items.OfType<FrameworkElement>().Select(x => x.Tag).OfType<ShelfItem>().ToList();
            var storage = items.Select(i => i.Storage).OfType<IStorageItem>().ToList();
            if (storage.Count == 0) { e.Cancel = true; _draggingOut = false; _ = LoadStorageAsync(); return; }
            e.Data.RequestedOperation = DataPackageOperation.Copy;
            e.Data.SetStorageItems(storage);
        };
        _list.DragItemsCompleted += (_, _) => _draggingOut = false;
        _list.DoubleTapped += (_, e) => { if (Find(e.OriginalSource) is { } item) Open(item); };
        Grid.SetRow(_list, 1);
        root.Children.Add(_list);

        _empty = new TextBlock
        {
            Text = "Drag files, folders, text or pictures here.\nThen drag them out all at once, send them to your iPhone or zip them.\n\nTip: drag anything to the right edge of the screen to open the Shelf.",
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = .55,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 18, 0), IsHitTestVisible = false,
        };
        Grid.SetRow(_empty, 1);
        root.Children.Add(_empty);

        // Actions.
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        actions.Children.Add(IconButton("", "Send to iPhone / Mac", SendToDevices, "Send"));
        actions.Children.Add(IconButton("", "Zip into one file", () => _ = ZipAsync(), "Zip"));
        actions.Children.Add(IconButton("", "Copy (paste in a folder)", () => _ = CopyFilesAsync(), "Copy"));
        actions.Children.Add(IconButton("", "Copy paths", CopyPaths, "Paths"));
        actions.Children.Add(IconButton("", "Clear the Shelf", Clear, "Clear"));
        Grid.SetRow(actions, 2);
        root.Children.Add(actions);

        _status = new TextBlock { FontSize = 12, Opacity = .6, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
        Grid.SetRow(_status, 3);
        root.Children.Add(_status);

        // Dropping in.
        root.DragOver += (_, e) =>
        {
            if (_draggingOut) return;
            var v = e.DataView;
            if (v.Contains(StandardDataFormats.StorageItems) || v.Contains(StandardDataFormats.Text) || v.Contains(StandardDataFormats.Bitmap))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.DragUIOverride.Caption = "Add to Shelf";
            }
        };
        root.Drop += async (_, e) =>
        {
            if (_draggingOut) return;
            var deferral = e.GetDeferral();
            await AddFromAsync(e.DataView);
            deferral.Complete();
        };
        root.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape) Hide();
            else if (e.Key == Windows.System.VirtualKey.Delete && _list.SelectedItems.Count > 0)
                foreach (var item in _list.SelectedItems.OfType<FrameworkElement>().Select(x => x.Tag).OfType<ShelfItem>().ToList()) Remove(item);
        };

        _window = new Window { Content = root, Title = "Grim Shelf", SystemBackdrop = new DesktopAcrylicBackdrop() };
        var app = _window.AppWindow;
        app.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Grim.ico"));
        app.IsShownInSwitchers = false;
        if (app.Presenter is OverlappedPresenter p)
        {
            p.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            p.IsMaximizable = false;
            p.IsMinimizable = false;
            p.IsAlwaysOnTop = true;
        }
        app.Closing += (_, e) => { e.Cancel = true; Hide(); };
    }

    private ShelfItem? Find(object source)
    {
        for (var d = source as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is FrameworkElement { Tag: ShelfItem item }) return item;
        return null;
    }

    private static void Open(ShelfItem item)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.Path) { UseShellExecute = true })?.Dispose(); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    private static Button IconButton(string glyph, string tip, Action click, string? label = null)
    {
        var content = new StackPanel { Spacing = 2 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16 });
        if (label is not null) content.Children.Add(new TextBlock { Text = label, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center });
        var button = new Button
        {
            Content = content, Padding = new Thickness(label is null ? 8 : 10, 6, label is null ? 8 : 10, 6),
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    private void SetStatus(string text) { if (_status is not null) _status.Text = text; }

    /// Rebuilds the rows (a Shelf holds a handful of things, so this stays cheap).
    private void Render()
    {
        if (_list is null) { Changed?.Invoke(); return; }
        _list.Items.Clear();
        foreach (var item in _items) _list.Items.Add(Row(item));
        _count!.Text = _items.Count == 0 ? "" : $"{_items.Count} item{(_items.Count == 1 ? "" : "s")}";
        _empty!.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _dragAll!.Visibility = _items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private FrameworkElement Row(ShelfItem item)
    {
        var grid = new Grid { Tag = item, ColumnSpacing = 10, Padding = new Thickness(0, 6, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var image = new Image { Width = 36, Height = 36, Stretch = Stretch.Uniform };
        var thumb = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(ColorHelper.FromArgb(0x22, 0xff, 0xff, 0xff)), Child = image,
        };
        _ = LoadThumbAsync(item, image);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = item.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 });
        text.Children.Add(new TextBlock { Text = Describe(item), Opacity = .55, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        grid.Children.Add(thumb);
        grid.Children.Add(text);
        ToolTipService.SetToolTip(grid, item.Path);

        var menu = new MenuFlyout();
        void Add(string label, Action act) { var m = new MenuFlyoutItem { Text = label }; m.Click += (_, _) => act(); menu.Items.Add(m); }
        Add("Open", () => Open(item));
        Add("Show in folder", () => MainWindow.ShowInFolder(item.Path));
        Add("Remove from Shelf", () => Remove(item));
        grid.ContextFlyout = menu;
        return grid;
    }

    private static string Describe(ShelfItem item)
    {
        try
        {
            if (Directory.Exists(item.Path)) return "Folder · " + System.IO.Path.GetDirectoryName(item.Path);
            var info = new FileInfo(item.Path);
            return $"{SpotlightSearch.SizeText(info.Length)} · {info.DirectoryName}";
        }
        catch { return item.Path; }
    }

    private static async Task LoadThumbAsync(ShelfItem item, Image image)
    {
        try
        {
            item.Storage ??= Directory.Exists(item.Path)
                ? await StorageFolder.GetFolderFromPathAsync(item.Path)
                : await StorageFile.GetFileFromPathAsync(item.Path);
            var thumb = item.Storage switch
            {
                StorageFile f => await f.GetThumbnailAsync(ThumbnailMode.SingleItem, 64, ThumbnailOptions.UseCurrentScale),
                StorageFolder d => await d.GetThumbnailAsync(ThumbnailMode.SingleItem, 64, ThumbnailOptions.UseCurrentScale),
                _ => null,
            };
            if (thumb is null) return;
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(thumb);
            image.Source = bitmap;
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    public void Dispose() => _edge.Dispose();

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
}

/// A drop target that slides in on the right edge of the screen while you drag a file there. Plain Win32; files dropped
/// on it go to the Shelf. A file drag is told apart from moving a window (Windows reports a move/size loop) and from
/// selecting text (the app holds the mouse in a visible window; a drag holds it in a hidden one), and the pointer has to
/// rest at the edge for a moment. Not shown over full-screen apps.
internal sealed class EdgeDropZone : IDisposable
{
    private const string ClassName = "GrimShelfEdge";
    private static WndProc? _proc;
    private static readonly Dictionary<IntPtr, EdgeDropZone> Instances = new();
    private readonly DispatcherQueue _ui;
    private readonly Action<List<string>> _dropped;
    private readonly Func<Windows.UI.Color> _accent;
    private readonly Timer _timer;
    private IntPtr _hwnd;
    private volatile bool _shown, _showing;
    private long _edgeSince;                                     // when the pointer reached the edge, Environment.TickCount64
    private bool _enabled;
    private int _fontPx = 14;

    /// The window lives on the UI thread (it needs its message loop); the timer only reads the pointer.
    public EdgeDropZone(DispatcherQueue ui, Action<List<string>> dropped, Func<Windows.UI.Color> accent)
    {
        _ui = ui;
        _dropped = dropped;
        _accent = accent;
        _timer = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool Enabled
    {
        get => _enabled;
        set { _enabled = value; _timer.Change(value ? 0 : Timeout.Infinite, value ? 120 : Timeout.Infinite); if (!value) Hide(); }
    }

    /// Runs on a timer thread: only reads the pointer position and the left button.
    private void Tick()
    {
        try
        {
            // Never poll the mouse while a game is running or an app is full screen (anti-cheats watch input polling).
            if (GameGuard.Active)
            {
                _edgeSince = 0;
                if (_shown) _ui.TryEnqueue(Hide);
                return;
            }
            var held = (GetAsyncKeyState(0x01 /* VK_LBUTTON */) & 0x8000) != 0;
            GetCursorPos(out var p);
            var monitor = MonitorFromPoint(p, 2);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            GetMonitorInfo(monitor, ref info);
            var atEdge = p.X >= info.Monitor.Right - 3;
            if (!held || !atEdge) _edgeSince = 0;
            else if (_edgeSince == 0) _edgeSince = Environment.TickCount64;
            var rested = _edgeSince != 0 && Environment.TickCount64 - _edgeSince >= 350;
            if (held && atEdge && rested && !_shown && !_showing && IsFileDrag() && !ForegroundIsFullScreen(info.Monitor))
            {
                _showing = true;
                _ui.TryEnqueue(() => { Show(info); _showing = false; });
            }
            else if (!held && _shown) _ui.TryEnqueue(Hide);
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    /// True for a drag-and-drop, false for moving or resizing a window or selecting text.
    private static bool IsFileDrag()
    {
        var thread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var gui = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(thread, ref gui)) return true;                 // can't tell: the pause at the edge decides
        if ((gui.Flags & 0x2 /* GUI_INMOVESIZE */) != 0 || (gui.Flags & 0x4 /* GUI_INMENUMODE */) != 0) return false;
        if (gui.Capture == IntPtr.Zero) return true;
        return !IsWindowVisible(gui.Capture);                               // drag-and-drop captures with a hidden window
    }

    private static bool ForegroundIsFullScreen(Rect monitor)
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == GetShellWindow() || fg == GetDesktopWindow()) return false;
        GetWindowRect(fg, out var r);
        return r.Left <= monitor.Left && r.Top <= monitor.Top && r.Right >= monitor.Right && r.Bottom >= monitor.Bottom;
    }

    private void Show(MonitorInfo info)
    {
        if (_hwnd == IntPtr.Zero && !Create()) return;
        GetDpiForMonitor(MonitorFromPoint(new Point { X = info.Monitor.Left + 1, Y = info.Monitor.Top + 1 }, 2), 0, out var dpi, out _);
        var scale = (dpi == 0 ? 96 : dpi) / 96.0;
        int w = (int)(96 * scale), h = (int)(260 * scale);
        var area = info.Work;
        _fontPx = (int)(14 * scale);
        var region = CreateRoundRectRgn(0, 0, w + (int)(20 * scale), h + 1, (int)(22 * scale), (int)(22 * scale));
        SetWindowRgn(_hwnd, region, true);
        SetWindowPos(_hwnd, new IntPtr(-1), area.Right - w, area.Top + (area.Bottom - area.Top - h) / 2, w, h, 0x0010 | 0x0040);
        _shown = true;
    }

    private void Hide()
    {
        if (_hwnd != IntPtr.Zero) ShowWindow(_hwnd, 0);
        _shown = false;
    }

    private bool Create()
    {
        var instance = GetModuleHandle(null);
        if (_proc is null)
        {
            _proc = Proc;
            var wc = new WndClassEx
            {
                Size = (uint)Marshal.SizeOf<WndClassEx>(), WndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                Instance = instance, ClassName = ClassName, Cursor = LoadCursor(IntPtr.Zero, 32512),
            };
            RegisterClassEx(ref wc);
        }
        const uint exStyle = 0x00000008 /* TOPMOST */ | 0x00000080 /* TOOLWINDOW */ | 0x00080000 /* LAYERED */
                           | 0x08000000 /* NOACTIVATE */ | 0x00000010 /* ACCEPTFILES */;
        _hwnd = CreateWindowEx(exStyle, ClassName, "Grim Shelf drop zone", 0x80000000 /* POPUP */, 0, 0, 10, 10,
                               IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) return false;
        SetLayeredWindowAttributes(_hwnd, 0, 235, 0x2);
        DragAcceptFiles(_hwnd, true);
        lock (Instances) Instances[_hwnd] = this;
        return true;
    }

    private static IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        EdgeDropZone? self;
        lock (Instances) Instances.TryGetValue(hwnd, out self);
        switch (msg)
        {
            case 0x0233 when self is not null:                          // WM_DROPFILES
                var paths = new List<string>();
                var count = DragQueryFile(wParam, 0xFFFFFFFF, null, 0);
                for (uint i = 0; i < count; i++)
                {
                    var length = DragQueryFile(wParam, i, null, 0);
                    var buffer = new char[length + 1];
                    DragQueryFile(wParam, i, buffer, (uint)buffer.Length);
                    paths.Add(new string(buffer, 0, (int)length));
                }
                DragFinish(wParam);
                self.Hide();
                if (paths.Count > 0) self._dropped(paths);
                return IntPtr.Zero;
            case 0x000F when self is not null:                          // WM_PAINT
                self.Paint(hwnd);
                return IntPtr.Zero;
            case 0x0014: return new IntPtr(1);                          // WM_ERASEBKGND
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void Paint(IntPtr hwnd)
    {
        var dc = BeginPaint(hwnd, out var ps);
        GetClientRect(hwnd, out var rc);
        var accent = _accent();
        var brush = CreateSolidBrush((uint)(accent.B << 16 | accent.G << 8 | accent.R));      // 0x00BBGGRR
        FillRect(dc, ref rc, brush);
        DeleteObject(brush);
        var font = CreateFont(-_fontPx, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        var old = SelectObject(dc, font);
        SetBkMode(dc, 1);
        SetTextColor(dc, 0x00FFFFFF);
        var line = (int)(_fontPx * 1.4);
        rc.Top += (rc.Bottom - rc.Top - line * 3) / 2;
        DrawText(dc, "+\nDrop on\nShelf", -1, ref rc, 0x1 /* center */);
        SelectObject(dc, old);
        DeleteObject(font);
        EndPaint(hwnd, ref ps);
    }

    public void Dispose()
    {
        _timer.Dispose();
        if (_hwnd != IntPtr.Zero)
        {
            lock (Instances) Instances.Remove(_hwnd);
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size, Style;
        public IntPtr WndProc;
        public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public IntPtr Dc;
        public bool Erase;
        public Rect Paint;
        public bool Restore, IncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rect CaretRect;
    }

    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WndClassEx wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h,
                                                IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, out PaintStruct ps);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hwnd, ref PaintStruct ps);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr dc, ref Rect rect, IntPtr brush);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawText(IntPtr dc, string text, int count, ref Rect rect, uint format);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr instance, int name);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline,
                                            uint strike, uint charset, uint outPrecision, uint clipPrecision, uint quality, uint pitch, string face);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("shell32.dll")] private static extern void DragAcceptFiles(IntPtr hwnd, bool accept);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFile(IntPtr drop, uint index, char[]? file, uint size);
    [DllImport("shell32.dll")] private static extern void DragFinish(IntPtr drop);
}
