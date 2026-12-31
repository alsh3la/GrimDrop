using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Drop;

/// FFmpeg for the converter: fetched once, when it's first needed, and run hidden below normal priority.
/// It is a free program of its own (GPL, ffmpeg.org), so Grim fetches it instead of carrying it.
public sealed class ConvertFfmpeg(string folder)
{
    // gyan.dev's build as the Python package imageio-ffmpeg carries it, pinned: a changed file is refused.
    private static readonly (string Url, string Sha256, int Megabytes) Package = RuntimeInformation.OSArchitecture == Architecture.Arm64
        ? ("https://files.pythonhosted.org/packages/7f/d3/577da0f5ad1f7baec1e7c2052bf6a837de4799b634754a36374348da0184/imageio_ffmpeg-0.8.2-py3-none-win_arm64.whl",
           "bfff5584740caa1e84375f53d3e7dc2dd12051d5c56e3bc3611c76c6e2300c76", 37)
        : ("https://files.pythonhosted.org/packages/d9/07/73b19acba7237928a8199c5526d9370b842bf51db457c4cbe835d7d2b9cd/imageio_ffmpeg-0.8.2-py3-none-win_amd64.whl",
           "c5d528e1daa9c17c71d7a600c31e1a0983ca739a20dd014159b2b7431b0b1ea7", 39);

    public static int Megabytes => Package.Megabytes;
    private string Program => Path.Combine(folder, "ffmpeg-9.0.2.exe");
    public bool Ready => File.Exists(Program);

    /// `progress` goes from 0 to 1.
    public async Task FetchAsync(Action<double> progress, CancellationToken ct)
    {
        if (Ready) return;
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.EnumerateFiles(folder, "ffmpeg-*")) File.Delete(old);
        string package = Path.Combine(folder, "ffmpeg-package.tmp"), program = Path.Combine(folder, "ffmpeg-program.tmp");
        try
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
            using (var answer = await http.GetAsync(Package.Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                answer.EnsureSuccessStatusCode();
                var total = answer.Content.Headers.ContentLength ?? Package.Megabytes * 1_000_000L;
                await using var from = await answer.Content.ReadAsStreamAsync(ct);
                await using var to = File.Create(package);
                var part = new byte[1 << 17];
                long done = 0;
                for (int n; (n = await from.ReadAsync(part, ct)) > 0;)
                {
                    await to.WriteAsync(part.AsMemory(0, n), ct);
                    progress(Math.Min(1, (done += n) / (double)total));
                }
            }
            await using (var file = File.OpenRead(package))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(file, ct)).Equals(Package.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("FFmpeg isn't the expected file, so it wasn't used.");
            using (var zip = ZipFile.OpenRead(package))
                zip.Entries.First(e => e.Name.StartsWith("ffmpeg-", StringComparison.Ordinal) && e.Name.EndsWith(".exe", StringComparison.Ordinal)).ExtractToFile(program, overwrite: true);
            File.Move(program, Program, overwrite: true);
            Log.Info("convert", "FFmpeg fetched");
        }
        finally
        {
            foreach (var temporary in new[] { package, program }) try { File.Delete(temporary); } catch (Exception ex) { Log.Quiet(ex); }
        }
    }

    public async Task<ConvertRules.Media> ReadAsync(string file, CancellationToken ct) =>
        ConvertRules.Read((await RunAsync(["-i", "file:" + file], null, ct)).Said);

    /// Runs it and gives back how it ended with its last words. `seconds` hears how far into the file it is.
    public async Task<(int Code, string Said)> RunAsync(IEnumerable<string> arguments, Action<double>? seconds, CancellationToken ct)
    {
        var start = new ProcessStartInfo(Program)
        {
            CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = folder,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in (string[])["-hide_banner", "-nostdin", "-nostats", "-progress", "pipe:1", .. arguments]) start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw new IOException("FFmpeg didn't start.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) { Log.Quiet(ex); }      // it may be done already
        using var stop = ct.Register(() => { try { process.Kill(); } catch (Exception ex) { Log.Quiet(ex); } });

        var said = new StringBuilder();
        var words = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                said.Append(line).Append('\n');
                if (said.Length > 200_000) said.Remove(0, 100_000);
            }
        }, CancellationToken.None);
        while (await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
            if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line.AsSpan(12), CultureInfo.InvariantCulture, out var us) && us > 0) seconds?.Invoke(us / 1e6);
        await words;
        await process.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        return (process.ExitCode, said.ToString());
    }
}
