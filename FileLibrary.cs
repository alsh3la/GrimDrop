using System.Text.Json;

namespace Drop;

/// The Files page: which folders are in it (files.json), the index of them, and the drives.
/// Nothing here changes a file.
public sealed class FileLibrary : IDisposable
{
    private sealed class Config
    {
        public List<string> Folders { get; set; } = [];       // added by the user
        public List<string> Off { get; set; } = [];           // the usual places that were turned off
    }

    /// A usual place (Id: "downloads"…) or an added folder (Id = null).
    public sealed record Place(string? Id, string Name, string Path, bool On, bool Here);

    private readonly string _file = AppPaths.File("files.json");
    private readonly Func<string> _receiveFolder;
    private readonly FileIndex _index;
    private readonly Config _config;
    private readonly Timer _timer;
    private string _drivesHere = "", _noted = "";

    public event Action? Changed;
    public FileIndex Index => _index;

    public FileLibrary(Func<string> receiveFolder)
    {
        _receiveFolder = receiveFolder;
        try { _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(_file)) ?? new(); }
        catch { _config = new(); }
        string Special(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        _index = new FileIndex(AppPaths.Data, () => GameGuard.GameRunning, new[]
        {
            Special(Environment.SpecialFolder.Windows), Special(Environment.SpecialFolder.ProgramFiles), Special(Environment.SpecialFolder.ProgramFilesX86),
            Special(Environment.SpecialFolder.CommonApplicationData), Path.Combine(Special(Environment.SpecialFolder.UserProfile), "AppData"), AppPaths.Data,
        }.Where(p => p.Length > 0));
        _index.Changed += () => Changed?.Invoke();
        _timer = new Timer(_ => CheckDrives());
    }

    /// A little after Grim itself, so starting stays quick.
    public void Start()
    {
        _ = Task.Delay(TimeSpan.FromSeconds(4)).ContinueWith(_ =>
        {
            _drivesHere = Ready();
            Apply();
            _index.Start();
            _timer.Change(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));
        });
    }

    public void Dispose()
    {
        _timer.Dispose();
        _index.Dispose();
    }

    // MARK: Folders

    public List<Place> Places()
    {
        var places = new List<Place>();
        void Add(string? id, string name, string path)
        {
            if (path.Length == 0 || places.Any(p => Same(p.Path, path))) return;
            places.Add(new Place(id, name, path, id is null || !_config.Off.Contains(id), Directory.Exists(path)));
        }
        Add("desktop", "Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add("downloads", "Downloads", AppPaths.UserDownloads);
        Add("documents", "Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Add("pictures", "Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        Add("videos", "Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        Add("music", "Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        Add("received", "Received files", _receiveFolder());
        lock (_config)
            foreach (var f in _config.Folders)
                Add(null, Path.GetFileName(Path.TrimEndingDirectorySeparator(f)) is { Length: > 0 } name ? name : f, f);
        return places;
    }

    private static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    /// Gives the index the folders that are on. Also when the received-files folder or the drives changed.
    public void Apply()
    {
        _index.SetRoots(Places().Where(p => p.On).Select(p => p.Path));
        Changed?.Invoke();
    }

    public void AddFolder(string path)
    {
        // One of the usual places: turn it on.
        if (Places().FirstOrDefault(p => Same(p.Path, path)) is { } known)
        {
            if (known.Id is not null) SetPlace(known.Id, true);
            return;
        }
        lock (_config) _config.Folders.Add(path);
        Save();
    }

    public void RemoveFolder(string path)
    {
        lock (_config) _config.Folders.RemoveAll(f => Same(f, path));
        Save();
    }

    public void SetPlace(string id, bool on)
    {
        lock (_config)
        {
            _config.Off.Remove(id);
            if (!on) _config.Off.Add(id);
        }
        Save();
    }

    private void Save()
    {
        try { lock (_config) SetupBackup.Write(_file, JsonSerializer.Serialize(_config)); }
        catch (Exception ex) { Log.Error("files", "The chosen folders couldn't be saved", ex); }
        Apply();
    }

    /// The received-files folder, when it's one of its own. If it is Desktop or a whole drive, being in it says nothing.
    public string? ReceivedFolder()
    {
        var folder = Path.TrimEndingDirectorySeparator(_receiveFolder());
        return Places().Any(p => p.Id != "received" && FileIndex.Inside(p.Path, folder, StringComparison.OrdinalIgnoreCase)) ? null : folder;
    }

    public void NoteReceived(string path, string device) => _index.NoteReceived(path, device);

    // MARK: Drives

    public static List<(string Name, string Label, long Free, long Total)> Drives()
    {
        var list = new List<(string, string, long, long)>();
        foreach (var d in DriveInfo.GetDrives())
            try
            {
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady || d.TotalSize == 0) continue;
                list.Add((d.Name.TrimEnd('\\'), string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel, d.TotalFreeSpace, d.TotalSize));
            }
            catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        return list;
    }

    private static string Ready() => string.Join("", Drives().Select(d => d.Name));

    /// A drive that was plugged in or taken out changes the list; once a day the free space is noted.
    private void CheckDrives()
    {
        try
        {
            var now = Ready();
            if (now != _drivesHere)
            {
                _drivesHere = now;
                Apply();
            }
            var today = DateTime.Now.ToString("yyyy-MM-dd") + now;
            if (_noted == today) return;
            _noted = today;
            _index.NoteDrives(Drives().Select(d => new DriveSpace(d.Name, d.Free, d.Total)));
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }
}
