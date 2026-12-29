using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Drop;

/// Where Steam keeps screenshots, and which game a number in that place stands for.
public static partial class SteamShots
{
    private static readonly Lazy<string?> Steam = new(() =>
    {
        try { return (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string)?.Replace('/', '\\'); }
        catch { return null; }
    });
    private static readonly Dictionary<string, string?> Names = [];

    /// One folder for each Steam account that has screenshots.
    public static List<string> Folders()
    {
        try
        {
            var users = Path.Combine(Steam.Value ?? "", "userdata");
            return Steam.Value is null || !Directory.Exists(users) ? [] : Directory.EnumerateDirectories(users).Select(u => Path.Combine(u, "760", "remote")).Where(Directory.Exists).ToList();
        }
        catch { return []; }
    }

    /// The name of an installed game, from the file Steam keeps about it.
    public static string? Name(string id)
    {
        lock (Names)
        {
            if (Names.TryGetValue(id, out var known)) return known;
            return Names[id] = Libraries().Select(l => Path.Combine(l, "steamapps", $"appmanifest_{id}.acf")).Where(File.Exists)
                .Select(f => { try { return NameLine().Match(File.ReadAllText(f)) is { Success: true } m ? m.Groups[1].Value : null; } catch { return null; } }).FirstOrDefault(n => n is not null);
        }
    }

    private static List<string> Libraries()
    {
        if (Steam.Value is not { } steam) return [];
        var all = new List<string> { steam };
        try { all.AddRange(PathLine().Matches(File.ReadAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"))).Select(m => m.Groups[1].Value.Replace(@"\\", @"\"))); }
        catch { }
        return all.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    [GeneratedRegex("\"name\"\\s+\"([^\"]+)\"")] private static partial Regex NameLine();
    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")] private static partial Regex PathLine();
}
