using System.Text.Json;

namespace Drop;

/// Categories of your own on the Apps page, such as "Video editing", and the apps in them. The list and its rules.
/// Opening apps and their icons: MyApps.cs. Knows nothing about Windows: tests\categories runs this file anywhere.
public sealed class AppCategories
{
    public const int MostCategories = 40, MostApps = 200, LongestName = 40, LongestAppName = 80;
    /// In front of the name an app has in Windows' Start. Without it, the target is the path of an .exe.
    public const string Start = "app:";

    public sealed class App
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Target { get; set; } = "";
    }

    public sealed class Category
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Icon { get; set; } = "folder";
        public List<App> Apps { get; set; } = [];
    }

    private sealed class Saved
    {
        public List<Category> Categories { get; set; } = [];
    }

    private readonly string _file;
    private readonly Saved _saved = new();

    public AppCategories(string file)
    {
        _file = file;
        Saved? read = null;
        try { if (File.Exists(file)) read = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)); }
        catch (Exception ex) { Log.Warn("apps", $"The categories couldn't be read: {ex.Message}"); }
        // A file edited by hand, or from a backup: only what could have been made here.
        foreach (var from in read?.Categories ?? [])
        {
            if (from is null || _saved.Categories.Count >= MostCategories || Problem(from.Name, null) is not null) continue;
            var category = new Category { Id = NewId(), Name = from.Name.Trim(), Icon = Icon(from.Icon) };
            _saved.Categories.Add(category);
            foreach (var app in from.Apps ?? []) if (app is not null) Put(category, app.Name, app.Target);
        }
    }

    public event Action? Changed;
    public IReadOnlyList<Category> All => _saved.Categories;

    public Category? Find(string id) => _saved.Categories.FirstOrDefault(c => c.Id == id);

    public (Category In, App App)? FindApp(string id)
    {
        foreach (var category in _saved.Categories)
            if (category.Apps.FirstOrDefault(a => a.Id == id) is { } app) return (category, app);
        return null;
    }

    /// A new category (id is null), or another name and icon for one. Returns what is wrong, or null, and which one it is.
    public (string? Problem, string? Id) Put(string? id, string name, string? icon)
    {
        if (Problem(name, id) is { } problem) return (problem, null);
        var category = id is null ? null : Find(id);
        if (category is null)
        {
            if (_saved.Categories.Count >= MostCategories) return ($"There can be {MostCategories} categories at most.", null);
            _saved.Categories.Add(category = new Category { Id = NewId() });
        }
        (category.Name, category.Icon) = (name.Trim(), Icon(icon));
        Save();
        return (null, category.Id);
    }

    public void Remove(string id)
    {
        if (_saved.Categories.RemoveAll(c => c.Id == id) > 0) Save();
    }

    /// One place up (-1) or down (1).
    public void Move(string id, int by)
    {
        var at = _saved.Categories.FindIndex(c => c.Id == id);
        if (at < 0 || at + by < 0 || at + by >= _saved.Categories.Count) return;
        var category = _saved.Categories[at];
        _saved.Categories.RemoveAt(at);
        _saved.Categories.Insert(at + by, category);
        Save();
    }

    /// Returns how many were added: not what is in the category already.
    public int Add(string id, IEnumerable<(string Name, string Target)> apps)
    {
        if (Find(id) is not { } category) return 0;
        var added = apps.ToList().Count(a => Put(category, a.Name, a.Target));
        if (added > 0) Save();
        return added;
    }

    public void RemoveApp(string id)
    {
        if (FindApp(id) is not var (category, app)) return;
        category.Apps.Remove(app);
        Save();
    }

    public void Rename(string id, string name)
    {
        if (FindApp(id) is not var (category, app) || Short(name) is not { Length: > 0 } better) return;
        app.Name = better;
        Sort(category);
        Save();
    }

    /// Into another category. If the app is there already, it only leaves this one.
    public void MoveApp(string id, string to)
    {
        if (FindApp(id) is not var (from, app) || Find(to) is not { } target || target == from) return;
        if (!Has(target, app.Target) && target.Apps.Count >= MostApps) return;
        from.Apps.Remove(app);
        if (!Has(target, app.Target)) { target.Apps.Add(app); Sort(target); }
        Save();
    }

    /// Another .exe for an app, when it was moved. Its name stays.
    public void SetProgram(string id, string exe)
    {
        if (FindApp(id) is not var (category, app) || !IsTarget(exe) || category.Apps.Any(a => a != app && Same(a.Target, exe))) return;
        app.Target = exe;
        Save();
    }

    public static bool IsTarget(string? target) =>
        target is { Length: > 4 and < 1024 } && !target.Any(char.IsControl)
        && (target.StartsWith(Start, StringComparison.Ordinal)
            || (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && (target.StartsWith(@"\\", StringComparison.Ordinal) || (char.IsAsciiLetter(target[0]) && target[1..3] == @":\"))));

    private string? Problem(string? name, string? id)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) return "Give the category a name.";
        if (name.Length > LongestName || name.Any(char.IsControl)) return $"A name can have {LongestName} letters at most.";
        return _saved.Categories.Any(c => c.Id != id && c.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) ? $"There is already a category called {name}." : null;
    }

    private static bool Put(Category category, string? name, string? target)
    {
        if (!IsTarget(target) || category.Apps.Count >= MostApps || Has(category, target!)) return false;
        if (Short(name) is not { Length: > 0 } shown) shown = Short(target![(target!.LastIndexOfAny(['\\', ':']) + 1)..]);
        category.Apps.Add(new App { Id = NewId(), Name = shown, Target = target! });
        Sort(category);
        return true;
    }

    private static bool Has(Category category, string target) => category.Apps.Any(a => Same(a.Target, target));
    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    private static void Sort(Category category) => category.Apps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
    private static string NewId() => Guid.NewGuid().ToString("N")[..12];
    private static string Icon(string? icon) => icon is { Length: > 0 and <= 20 } && icon.All(char.IsAsciiLetterLower) ? icon : "folder";

    private static string Short(string? name)
    {
        var clean = new string([.. (name ?? "").Where(c => !char.IsControl(c))]).Trim();
        return clean.Length > LongestAppName ? clean[..LongestAppName].Trim() : clean;
    }

    private void Save()
    {
        try
        {
            var temporary = _file + ".new";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_saved));
            File.Move(temporary, _file, overwrite: true);
        }
        catch (Exception ex) { Log.Error("apps", "The categories couldn't be saved", ex); }
        Changed?.Invoke();
    }
}
