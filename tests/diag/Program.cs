using System.Diagnostics;
using Drop;
for (var round = 1; round <= 2; round++)
{
    var clock = Stopwatch.StartNew(); long last = 0;
    using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(14));
    try
    {
        var map = StorageMap.Scan(@"C:\", (f, b) => { if (clock.ElapsedMilliseconds - last > 20_000) { last = clock.ElapsedMilliseconds; Console.WriteLine($"{last / 1000} s: {f} files, {b / 1e9:0.0} GB"); } }, stop.Token);
        Console.WriteLine($"round {round}: {clock.Elapsed.TotalSeconds:0} s, closed {map.Closed}");
        void Show(string path, int depth) { foreach (var i in map.In(path)!.Items.Where(i => i.Folder).OrderByDescending(i => i.Files).Take(8)) { Console.WriteLine($"{new string(' ', depth * 2)}{i.Files} files {i.Size / 1e9:0.0} GB {i.Path}"); if (depth < 2 && i.Files > 50_000) Show(i.Path, depth + 1); } }
        if (round == 1) Show(@"C:\", 0);
    }
    catch (OperationCanceledException) { Console.WriteLine($"round {round}: stopped after {clock.Elapsed.TotalSeconds:0} s"); }
}
