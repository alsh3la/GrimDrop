using System.Diagnostics;

namespace Drop;

/// Max performance: closes the background apps, starts the game, and quits Grim once the game runs.
/// The next time Grim opens and the game is over, the power plan and the apps come back.
public sealed partial class GameBoost
{
    /// What to bring back at the next start. Folder and Exe tell whether the game still runs.
    public sealed record AfterMax(string Name, string Folder, string? Exe, DateTime At);

    private AfterMax? _after;                             // from the time before Grim started
    private bool _leaving;                                // Grim quits soon: it couldn't put the display preset back

    /// Everything that may be closed for this game: not the game, its launcher, or what Game Boost always keeps.
    /// Keep is what was unticked the last time.
    public async Task<List<(BoostApp App, bool Keep)>> BackgroundAppsAsync(LibraryGame game)
    {
        await ScanAsync();
        return Apps.Where(a => a.Kind != BoostKind.Kept && !IsGameOrProtected(a.Path)
                               && !InstalledGames.IsLauncherOf(game.Source, a.Id) && !InstalledGames.IsPartOf(game, a.Path))
                   .Select(a => (a, _settings.MaxKeep.Contains(a.Id))).ToList();
    }

    /// `start` starts the game and returns what went wrong. True: the game runs and Grim can quit.
    public async Task<(bool Quit, string? Error)> PlayMaxAsync(LibraryGame game, IReadOnlyCollection<string> close, IReadOnlyCollection<string> keep, Func<string?> start)
    {
        if (Busy is not null || _leaving) return (false, "Game Boost is busy. Try again in a moment.");
        _settings.MaxKeep = _settings.MaxKeep.Except(close).Union(keep).ToList();
        SaveSettings();
        _leaving = true;
        try
        {
            if (HighPerformance) await EnterHighPerformanceAsync();
            if (KeepCoresAwake) await UnparkCoresAsync();
            await CloseAsync(close, force: false);
            if (start() is { } error) return (false, error);

            // Launchers can take a while. Grim stays open when the game doesn't come, so nothing is lost.
            for (var clock = Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromMinutes(3);)
            {
                await Task.Delay(3000);
                if (!await Task.Run(() => Runs(game.Folder, game.Exe))) continue;
                await Task.Delay(10_000);                 // time to raise its priority, and to see that it stays open
                if (!await Task.Run(() => Runs(game.Folder, game.Exe))) continue;
                _settings.AfterMax = new(game.Name, game.Folder, game.Exe, DateTime.Now);
                SaveSettings();
                Log.Info("boost", "Max performance: the game runs, Grim quits");
                return (true, null);
            }
            return (false, $"{game.Name} hasn't started, so Grim stayed open. Game Boost can reopen your apps.");
        }
        finally { _leaving = false; }
    }

    /// Names from the system's process list; the game isn't opened.
    private static bool Runs(string folder, string? exe)
    {
        var found = false;
        foreach (var p in Process.GetProcesses())
            using (p)
                if (!found && ImagePath(p.Id) is { } path && InstalledGames.IsPartOf(folder, exe, path)) found = true;
        return found;
    }

    /// From the watch, every 4 s, until the game that Grim quit for is over.
    private void CheckAfterMax()
    {
        if (_after is not { } after || Busy is not null || Runs(after.Folder, after.Exe)) return;
        _after = null;
        _ui.TryEnqueue(() => _ = BringBackAsync(after));
    }

    private async Task BringBackAsync(AfterMax after)
    {
        _settings.AfterMax = null;
        SaveSettings();
        // After signing in again Windows has started its own apps: only the power plan is put back.
        if (AutoReopen && Closed.Count > 0 && SignedInAt() is { } since && since < after.At)
        {
            await ReopenAsync();
            Notice?.Invoke("Game Boost", $"{after.Name} closed. {Result}");
        }
        else await RestorePowerPlanAsync();
    }

    private static DateTime? SignedInAt()
    {
        DateTime? first = null;
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcessesByName("explorer"))
            using (p)
                try { if (p.SessionId == session && (first is null || p.StartTime < first)) first = p.StartTime; }
                catch (Exception ex) { Log.Quiet(ex); }
        return first;
    }
}
