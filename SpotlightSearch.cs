using System.Collections.Concurrent;
using System.Data.OleDb;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Drop;

/// One result in the Spotlight list.
public sealed class SpotItem
{
    public required string Id { get; init; }            // "app:…", "file:…", "cmd:…", "calc", "url:…", "path:…", "run:…", "web:…", "clip:…"
    public required string Kind { get; init; }          // app, file, folder, cmd, calc, url, path, run, web, clip
    public required string Title { get; init; }
    public string? Sub { get; init; }
    public string? Tag { get; init; }                   // short label on the right ("App", "PDF", "Grim"…)
    public string? Icon { get; set; }                   // data: URL, filled in later for apps and files
    public string? Glyph { get; init; }                 // built-in icon name when there's no picture
    public string? Svg { get; init; }                   // an add-on's own icon
    public string? Confirm { get; init; }               // asks for Enter twice ("Press Enter again to shut down")
    public string? Path { get; init; }                  // app parsing name / file path / url / command
    public bool CanFolder { get; init; }                // Ctrl+Enter: show in Explorer
    public bool CanAdmin { get; init; }                 // Shift+Enter: run as administrator
    public string? Copy { get; init; }                  // Ctrl+Shift+C copies this
    public string? Peer { get; init; }                  // phone results: which device
    [System.Text.Json.Serialization.JsonIgnore] public int Score { get; set; }
}

/// Finds things for Spotlight: installed apps (everything in Start, Store apps included), files from the Windows
/// search index, maths, web addresses, folders, commands and Grim's own actions. Ranking favours what you open often.
public sealed class SpotlightSearch
{
    private readonly StaWorker _sta = new("Spotlight shell");
    private readonly ConcurrentDictionary<string, string> _icons = new();
    private List<(string Name, string Path)> _apps = [];
    private HashSet<string> _appPaths = [];                 // also the ones left out of the list
    private DateTime _appsAt = DateTime.MinValue;
    private Task? _appsTask;

    public bool FileSearchAvailable { get; private set; } = true;

    // MARK: Apps

    /// Re-reads Start's app list in the background when it's older than 5 minutes.
    public Task RefreshAppsAsync(bool force = false)
    {
        if (!force && (DateTime.Now - _appsAt) < TimeSpan.FromMinutes(5)) return Task.CompletedTask;
        if (_appsTask is { IsCompleted: false }) return _appsTask;
        return _appsTask = _sta.RunAsync(() =>
        {
            var list = new List<(string, string)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var type = Type.GetTypeFromProgID("Shell.Application")!;
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                dynamic folder = shell.NameSpace("shell:AppsFolder");
                foreach (dynamic item in folder.Items())
                {
                    string name = item.Name;
                    string path = item.Path;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path)) continue;
                    paths.Add(path);
                    if (Regex.IsMatch(name, @"\b(uninstall|uninstaller|readme|release notes|documentation|help file|website|license)\b", RegexOptions.IgnoreCase)) continue;
                    if (path.EndsWith(".url", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".chm", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) continue;
                    if (seen.Add(name)) list.Add((name, path));
                }
            }
            finally { Marshal.FinalReleaseComObject(shell); }
            _apps = list;
            _appPaths = paths;
            _appsAt = DateTime.Now;
            Log.Info("spotlight", $"{list.Count} apps");
        });
    }

    /// Everything in Start: its name and how the shell calls it (shell:AppsFolder\{Path}).
    public IReadOnlyList<(string Name, string Path)> AllApps => _apps;
    public bool HasApp(string path) => _appPaths.Contains(path);

    /// The shell's icon for a file or "shell:AppsFolder\…", or null.
    public async Task<string?> IconAsync(string parsingName)
    {
        try { return await _sta.RunAsync(() => ShellImage.Get(parsingName, 64)) is { } pixels ? await PngDataUrlAsync(pixels) : null; }
        catch (Exception ex) { Log.Quiet(ex); return null; }
    }

    public IEnumerable<SpotItem> Apps(string query, Func<string, int> boost)
    {
        foreach (var (name, path) in _apps)
        {
            var score = Match(name, query);
            if (score <= 0) continue;
            var item = AppItem(name, path);
            item.Score = score + boost(item.Id) + 40;
            yield return item;
        }
    }

    /// "app:<parsing name>" → the app, if it's still installed.
    public SpotItem? App(string id)
    {
        var path = id[4..];
        foreach (var (name, p) in _apps) if (p == path) return AppItem(name, p);
        return null;
    }

    private SpotItem AppItem(string name, string path)
    {
        var exe = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path);
        var id = "app:" + path;
        return new SpotItem
        {
            Id = id, Kind = "app", Title = name, Path = path, Tag = "App",
            Sub = exe ? path : path.Contains('!') ? "Microsoft Store app" : "App",
            CanFolder = exe, CanAdmin = exe || !path.Contains('!'),
            Copy = exe ? path : null, Icon = _icons.GetValueOrDefault(id),
        };
    }

    // MARK: Files (Windows Search index)

    public async Task<List<SpotItem>> FilesAsync(string query, Func<string, int> boost, CancellationToken cancel)
    {
        var words = Regex.Split(query.Trim(), @"\s+").Where(w => w.Length > 0)
            .Select(w => Regex.Replace(w, "[\"'*()%]", "")).Where(w => w.Length > 0).ToList();
        if (words.Count == 0 || query.Trim().Length < 2) return [];
        var contains = string.Join(" AND ", words.Select(w => $"\"{w}*\""));
        var sql = "SELECT TOP 25 System.ItemPathDisplay, System.ItemNameDisplay, System.ItemTypeText, System.DateModified, System.Size, System.ItemType "
                + $"FROM SystemIndex WHERE CONTAINS(System.FileName, '{contains.Replace("'", "''")}') "
                + "AND System.ItemPathDisplay NOT LIKE '%\\AppData\\%' AND System.ItemPathDisplay NOT LIKE '%\\$Recycle.Bin\\%' "
                + "AND System.ItemPathDisplay NOT LIKE '%\\node_modules\\%' AND System.ItemPathDisplay NOT LIKE '%\\.git\\%' "
                + "AND System.ItemPathDisplay NOT LIKE '%\\bin\\%' AND System.ItemPathDisplay NOT LIKE '%\\obj\\%' "
                + "ORDER BY System.Search.Rank DESC";
        var rows = await Task.Run(() =>
        {
            var found = new List<(string Path, string Name, string? Type, DateTime? Modified, long Size, bool Folder)>();
            try
            {
                using var connection = new OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
                connection.Open();
                using var command = new OleDbCommand(sql, connection) { CommandTimeout = 3 };
                using var reader = command.ExecuteReader();
                while (reader is not null && reader.Read() && !cancel.IsCancellationRequested)
                {
                    var path = reader[0] as string;
                    if (string.IsNullOrEmpty(path)) continue;
                    var name = reader[1] as string ?? System.IO.Path.GetFileName(path);
                    var type = reader[2] as string;
                    DateTime? modified = reader[3] is DateTime d ? d.ToLocalTime() : null;
                    long size = reader[4] is DBNull or null ? 0 : Convert.ToInt64(reader[4], CultureInfo.InvariantCulture);
                    var folder = string.Equals(reader[5] as string, "Directory", StringComparison.OrdinalIgnoreCase);
                    found.Add((path, name, type, modified, size, folder));
                }
                FileSearchAvailable = true;
            }
            catch (Exception ex)
            {
                if (FileSearchAvailable) Log.Warn("spotlight", $"Windows Search: {ex.Message}");
                FileSearchAvailable = false;
            }
            return found;
        }, cancel);

        var items = new List<SpotItem>();
        foreach (var r in rows)
        {
            var id = "file:" + r.Path;
            var when = r.Modified is { } m ? m.ToString("d MMM yyyy", CultureInfo.InvariantCulture) : null;
            items.Add(new SpotItem
            {
                Id = id, Kind = r.Folder ? "folder" : "file", Title = r.Name, Path = r.Path,
                Sub = Shorten(System.IO.Path.GetDirectoryName(r.Path) ?? r.Path)
                      + (r.Folder || when is null ? "" : $" · {when}") + (r.Folder || r.Size <= 0 ? "" : $" · {SizeText(r.Size)}"),
                Tag = r.Folder ? "Folder" : TypeTag(r.Path, r.Type),
                CanFolder = true, Copy = r.Path, Icon = _icons.GetValueOrDefault(id),
                Score = Math.Max(Match(System.IO.Path.GetFileNameWithoutExtension(r.Name), query), 150) + boost(id),
            });
        }
        return items;
    }

    // MARK: Icons

    /// Fills in pictures for the shown results (cached). Apps use the shell's icon; files use Explorer's thumbnail.
    public async Task<bool> FillIconsAsync(IEnumerable<SpotItem> items)
    {
        var changed = false;
        foreach (var item in items.Where(i => i.Icon is null && i.Path is not null && i.Kind is "app" or "file" or "folder"))
        {
            if (_icons.TryGetValue(item.Id, out var cached)) { item.Icon = cached; changed = true; continue; }
            string? icon = null;
            try
            {
                if (item.Kind == "app")
                    icon = await IconAsync("shell:AppsFolder\\" + item.Path);
                else icon = await Thumbnails.ForFileAsync(item.Path!, 64, preview: item.Kind == "file");
            }
            catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
            if (icon is null) continue;
            _icons[item.Id] = icon;
            item.Icon = icon;
            changed = true;
        }
        return changed;
    }

    private static async Task<string> PngDataUrlAsync((byte[] Pixels, int Width, int Height) image)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)image.Width, (uint)image.Height, 96, 96, image.Pixels);
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)stream.Size, InputStreamOptions.None);
        return "data:image/png;base64," + Convert.ToBase64String(bytes);
    }

    // MARK: Quick answers

    /// "12*(3+4)", "2^10", "sqrt(2)", "15% of 80" → the answer, or null.
    public static SpotItem? Calculate(string query)
    {
        var text = query.Trim().TrimEnd('=');
        if (text.Length < 2 || !Regex.IsMatch(text, @"[\d)]") || !Regex.IsMatch(text, @"[-+*/^%×÷()]|sqrt|sin|cos|tan|log|ln|pi")) return null;
        if (Regex.IsMatch(text, @"^\d+$")) return null;
        try
        {
            var percentOf = Regex.Match(text, @"^\s*([\d.]+)\s*%\s*of\s*([\d.]+)\s*$", RegexOptions.IgnoreCase);
            var value = percentOf.Success
                ? double.Parse(percentOf.Groups[1].Value, CultureInfo.InvariantCulture) / 100 * double.Parse(percentOf.Groups[2].Value, CultureInfo.InvariantCulture)
                : new Calc(text).Evaluate();
            if (double.IsNaN(value) || double.IsInfinity(value)) return null;
            var answer = Math.Abs(value) >= 1e15 || (Math.Abs(value) < 1e-6 && value != 0)
                ? value.ToString("G10", CultureInfo.InvariantCulture)
                : Math.Round(value, 10).ToString("#,0.##########", CultureInfo.InvariantCulture);
            return new SpotItem
            {
                Id = "calc", Kind = "calc", Title = answer, Sub = $"{text} =  ·  Enter copies the answer",
                Tag = "Maths", Glyph = "calc", Copy = answer.Replace(",", ""), Score = 5000,
            };
        }
        catch { return null; }
    }

    public static SpotItem? WebAddress(string query)
    {
        var q = query.Trim();
        if (q.Contains(' ') || q.Length < 4) return null;
        var url = Regex.IsMatch(q, @"^https?://", RegexOptions.IgnoreCase) ? q
            : Regex.IsMatch(q, @"^(www\.)?[\w-]+(\.[\w-]+)*\.(com|net|org|io|dev|app|ai|me|co|gov|edu|bh|sa|ae|uk|tv|gg|info|xyz|link|site)(/\S*)?$", RegexOptions.IgnoreCase) ? "https://" + q
            : null;
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        return new SpotItem { Id = "url:" + uri, Kind = "url", Title = $"Open {uri.Host}", Sub = uri.ToString(), Tag = "Link", Glyph = "link", Path = uri.ToString(), Copy = uri.ToString(), Score = 4000 };
    }

    public static SpotItem? FolderPath(string query)
    {
        var q = query.Trim().Trim('"');
        if (q.StartsWith('~')) q = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + q[1..];
        q = Environment.ExpandEnvironmentVariables(q);
        if (!Regex.IsMatch(q, @"^([a-zA-Z]:\\|\\\\)")) return null;
        var exists = Directory.Exists(q) || File.Exists(q);
        if (!exists) return null;
        return new SpotItem
        {
            Id = "path:" + q, Kind = Directory.Exists(q) ? "folder" : "file", Title = System.IO.Path.GetFileName(q.TrimEnd('\\')) is { Length: > 0 } n ? n : q,
            Sub = q, Tag = Directory.Exists(q) ? "Folder" : "File", Path = q, CanFolder = true, Copy = q, Score = 4500,
        };
    }

    public static SpotItem? RunCommand(string query)
    {
        if (!query.StartsWith('>')) return null;
        var command = query[1..].Trim();
        if (command.Length == 0) return null;
        return new SpotItem
        {
            Id = "run:" + command, Kind = "run", Title = $"Run “{command}”", Sub = "In a terminal · Shift+Enter as administrator",
            Tag = "Command", Glyph = "terminal", Path = command, CanAdmin = true, Copy = command, Score = 6000,
        };
    }

    public static SpotItem WebSearch(string query) => new()
    {
        Id = "web:" + query, Kind = "web", Title = $"Search the web for “{query.Trim()}”", Sub = "Google",
        Tag = "Web", Glyph = "search", Path = "https://www.google.com/search?q=" + Uri.EscapeDataString(query.Trim()), Score = -1,
    };

    // MARK: Matching

    /// 0 = no match. Whole name > start > start of a word > initials ("vsc" → Visual Studio Code) > inside > letters in order.
    public static int Match(string name, string query)
    {
        var n = name.ToLowerInvariant();
        var q = query.Trim().ToLowerInvariant();
        if (q.Length == 0) return 0;
        if (n == q) return 1000;
        if (n.StartsWith(q)) return 800 - Math.Min(n.Length - q.Length, 100);
        var words = Regex.Split(n, @"[\s\-_.()]+").Where(w => w.Length > 0).ToArray();
        if (q.Contains(' '))
        {
            var parts = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.All(p => words.Any(w => w.StartsWith(p)))) return 650;
        }
        if (words.Any(w => w.StartsWith(q))) return 600 - Math.Min(n.Length, 100);
        var initials = string.Concat(words.Select(w => w[0]));
        if (q.Length >= 2 && initials.StartsWith(q)) return 560;
        if (n.Contains(q)) return 400 - Math.Min(n.Length, 100);
        if (q.Length >= 3)
        {
            int i = 0;
            foreach (var c in n) if (i < q.Length && c == q[i]) i++;
            if (i == q.Length) return 150;
        }
        return 0;
    }

    private static string Shorten(string folder)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return folder.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + folder[home.Length..] : folder;
    }

    private static string TypeTag(string path, string? type)
    {
        var ext = System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        return ext.Length is > 0 and <= 5 ? ext : type ?? "File";
    }

    public static string SizeText(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double n = bytes;
        var i = 0;
        while (n >= 1024 && i < units.Length - 1) { n /= 1024; i++; }
        return (n >= 100 || i == 0 ? Math.Round(n).ToString(CultureInfo.InvariantCulture) : n.ToString("0.#", CultureInfo.InvariantCulture)) + " " + units[i];
    }

    /// Small maths parser: + − × ÷ ^ %, brackets, sqrt sin cos tan log ln abs round, pi and e.
    private sealed class Calc(string text)
    {
        private readonly string _s = text.Replace('×', '*').Replace('÷', '/').Replace(" ", "").Replace(",", "");
        private int _i;

        public double Evaluate()
        {
            var v = Sum();
            if (_i != _s.Length) throw new FormatException();
            return v;
        }

        private double Sum()
        {
            var v = Product();
            while (_i < _s.Length && _s[_i] is '+' or '-') v = _s[_i++] == '+' ? v + Product() : v - Product();
            return v;
        }

        private double Product()
        {
            var v = Power();
            while (_i < _s.Length && _s[_i] is '*' or '/' or '%')
            {
                var op = _s[_i++];
                if (op == '%' && (_i >= _s.Length || !(char.IsDigit(_s[_i]) || _s[_i] is '(' or '.'))) { v /= 100; continue; }   // "50%"
                var r = Power();
                v = op == '*' ? v * r : op == '/' ? v / r : v % r;
            }
            return v;
        }

        private double Power()
        {
            var v = Unary();
            if (_i < _s.Length && _s[_i] == '^') { _i++; v = Math.Pow(v, Power()); }
            return v;
        }

        private double Unary()
        {
            if (_i < _s.Length && _s[_i] == '-') { _i++; return -Unary(); }
            if (_i < _s.Length && _s[_i] == '+') { _i++; return Unary(); }
            return Atom();
        }

        private double Atom()
        {
            if (_i < _s.Length && _s[_i] == '(')
            {
                _i++;
                var v = Sum();
                if (_i >= _s.Length || _s[_i] != ')') throw new FormatException();
                _i++;
                return v;
            }
            var start = _i;
            if (_i < _s.Length && char.IsLetter(_s[_i]))
            {
                while (_i < _s.Length && char.IsLetter(_s[_i])) _i++;
                var name = _s[start.._i].ToLowerInvariant();
                if (name == "pi") return Math.PI;
                if (name == "e") return Math.E;
                var arg = Atom();
                return name switch
                {
                    "sqrt" => Math.Sqrt(arg), "sin" => Math.Sin(arg), "cos" => Math.Cos(arg), "tan" => Math.Tan(arg),
                    "log" => Math.Log10(arg), "ln" => Math.Log(arg), "abs" => Math.Abs(arg), "round" => Math.Round(arg),
                    _ => throw new FormatException(),
                };
            }
            while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
            if (start == _i) throw new FormatException();
            return double.Parse(_s[start.._i], CultureInfo.InvariantCulture);
        }
    }
}

/// Runs work on one STA thread (the shell's COM objects need it).
public sealed class StaWorker
{
    private readonly BlockingCollection<Action> _queue = new();

    public StaWorker(string name)
    {
        var thread = new Thread(() => { foreach (var work in _queue.GetConsumingEnumerable()) work(); })
        { IsBackground = true, Name = name };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public Task<T> RunAsync<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(() => { try { tcs.SetResult(work()); } catch (Exception ex) { tcs.SetException(ex); } });
        return tcs.Task;
    }

    public Task RunAsync(Action work) => RunAsync<bool>(() => { work(); return true; });
}

/// The shell's picture for an item (IShellItemImageFactory), as BGRA pixels.
internal static class ShellImage
{
    public static (byte[] Pixels, int Width, int Height)? Get(string parsingName, int size)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var obj) != 0 || obj is not IShellItemImageFactory factory) return null;
        try
        {
            if (factory.GetImage(new NativeSize { Cx = size, Cy = size }, 0x0, out var hbitmap) != 0 || hbitmap == IntPtr.Zero) return null;
            try { return Pixels(hbitmap); }
            finally { DeleteObject(hbitmap); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    private static (byte[], int, int)? Pixels(IntPtr hbitmap)
    {
        if (GetObject(hbitmap, Marshal.SizeOf<Bitmap>(), out var bmp) == 0 || bmp.Width <= 0 || bmp.Height <= 0) return null;
        var info = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = bmp.Width, Height = -bmp.Height, Planes = 1, BitCount = 32,
        };
        var pixels = new byte[bmp.Width * bmp.Height * 4];
        var dc = GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(dc, hbitmap, 0, (uint)bmp.Height, pixels, ref info, 0) == 0) return null;
        }
        finally { ReleaseDC(IntPtr.Zero, dc); }
        return (pixels, bmp.Width, bmp.Height);
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeSize { public int Cx, Cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap { public int Type, Width, Height, WidthBytes; public ushort Planes, BitsPixel; public IntPtr Bits; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? item);
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int size, out Bitmap bmp);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[] bits, ref BitmapInfoHeader info, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
}
