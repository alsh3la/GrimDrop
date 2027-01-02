using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Drop;

/// An AI that runs on this PC. Gigabytes is its download, Memory what it takes on the graphics card with room for a talk, InOllama its name there.
public sealed record AiModel(string Id, string Name, string About, string Repo, string Commit, string File, double Gigabytes, double Memory, string Hash, string InOllama = "");

/// Gets and runs the AI behind Ask Grim: llama.cpp's own server (MIT, https://github.com/ggml-org/llama.cpp) and a model file from Hugging Face.
/// Both are pinned and checked. The server listens on this PC only, wants a key that changes every time, and ends with Grim.
public sealed class AiEngine(string folder) : IDisposable
{
    public static readonly IReadOnlyList<AiModel> Models =
    [
        new("gemma12", "Gemma 4 12B", "The best answers in our test, for a 12 GB graphics card", "unsloth/gemma-4-12B-it-qat-GGUF", "main", "gemma-4-12B-it-qat-UD-Q4_K_XL.gguf", 6.7, 9, "90fd44e29e0d7cffeb0fd00dc73cfdab9ed0b0e95306ecf7821ea634c940c370", "gemma4:12b"),
        new("qwen9", "Qwen 3.5 9B", "Lighter than Gemma, with room for other apps", "unsloth/Qwen3.5-9B-GGUF", "main", "Qwen3.5-9B-Q4_K_M.gguf", 5.7, 7.5, "03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8", "qwen3.5:9b"),
        new("qwen4", "Qwen 3.5 4B", "Lighter and quicker, and makes more mistakes", "unsloth/Qwen3.5-4B-GGUF", "main", "Qwen3.5-4B-Q4_K_M.gguf", 2.7, 4.5, "00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4", "qwen3.5:4b"),
    ];
    public static AiModel Model(string id) => Models.FirstOrDefault(m => m.Id == id) ?? Models[0];

    /// The build that works with every graphics card (Vulkan), and with the processor when there is none.
    private const string Build = "b13171";
    private const string BuildHash = "71436f810fce3195ce5f90603184cc14da31f5401c60d1624ef8c723ff74a0cd";
    public const int Context = 16384;

    public string Folder => folder;
    private string ProgramFolder => Path.Combine(folder, $"llama-{Build}");
    private string FileOf(AiModel m) => Path.Combine(folder, "models", m.File);

    /// For tests: another program, another address and other fingerprints.
    public string? OtherProgram { get; init; }
    public string Hub { get; init; } = "https://huggingface.co";
    public string Releases { get; init; } = "https://github.com/ggml-org/llama.cpp/releases/download";

    private string? Program => OtherProgram ?? (File.Exists(Path.Combine(ProgramFolder, "ready")) ? Directory.EnumerateFiles(ProgramFolder, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault() : null);
    public bool Here(AiModel m) => Program is not null && File.Exists(FileOf(m));
    /// What is left of a download that was stopped, from 0 to 1.
    public double Begun(AiModel m) => new FileInfo(FileOf(m) + ".part") is { Exists: true } f ? Math.Min(.99, f.Length / (m.Gigabytes * 1e9)) : 0;

    // MARK: Getting it

    /// `progress` goes from 0 to 1. A download that was stopped goes on from where it was.
    public async Task FetchAsync(AiModel m, Action<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.Combine(folder, "models"));
        if (new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace is var free && !File.Exists(FileOf(m)) && free < m.Gigabytes * (1 - Begun(m)) * 1e9 + 2e9)
            throw new IOException($"It needs {m.Gigabytes + 2:0.#} GB of free space on this drive, and there are {free / 1e9:0.#} GB.");
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Grim", null));
        if (Program is null)
        {
            var zip = Path.Combine(folder, $"llama-{Build}.zip");
            await GetAsync(http, $"{Releases}/{Build}/llama-{Build}-bin-win-vulkan-x64.zip", zip, BuildHash, _ => { }, ct);
            if (Directory.Exists(ProgramFolder)) Directory.Delete(ProgramFolder, recursive: true);
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, ProgramFolder), ct);
            await File.WriteAllTextAsync(Path.Combine(ProgramFolder, "ready"), "", ct);
            File.Delete(zip);
            foreach (var old in Directory.EnumerateDirectories(folder, "llama-b*").Where(d => d != ProgramFolder)) Directory.Delete(old, recursive: true);
        }
        if (!File.Exists(FileOf(m))) await GetAsync(http, $"{Hub}/{m.Repo}/resolve/{m.Commit}/{m.File}", FileOf(m), m.Hash, progress, ct);
        progress(1);
        Log.Info("ask", $"{m.Name} is here");
    }

    public static TimeSpan NoAnswer { get; set; } = TimeSpan.FromSeconds(60);

    private static async Task GetAsync(HttpClient http, string url, string file, string hash, Action<double> progress, CancellationToken ct)
    {
        var part = file + ".part";
        for (var tries = 0; ; tries++)
        {
            var have = new FileInfo(part) is { Exists: true } f ? f.Length : 0;
            try
            {
                using var ask = new HttpRequestMessage(HttpMethod.Get, url);
                if (have > 0) ask.Headers.Range = new RangeHeaderValue(have, null);
                using var slow = CancellationTokenSource.CreateLinkedTokenSource(ct);
                slow.CancelAfter(NoAnswer);                                                     // a server that says nothing is asked again
                using var answer = await http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, slow.Token);
                slow.CancelAfter(Timeout.InfiniteTimeSpan);
                if (answer.StatusCode != HttpStatusCode.RequestedRangeNotSatisfiable)          // all of it is here already
                {
                    answer.EnsureSuccessStatusCode();
                    var on = answer.StatusCode == HttpStatusCode.PartialContent;
                    if (!on) have = 0;
                    var total = have + (answer.Content.Headers.ContentLength ?? 0);
                    await using var from = await answer.Content.ReadAsStreamAsync(ct);
                    await using var to = new FileStream(part, on ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
                    var buffer = new byte[1 << 20];
                    while (true)
                    {
                        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        quiet.CancelAfter(TimeSpan.FromSeconds(60));
                        var n = await from.ReadAsync(buffer, quiet.Token);
                        if (n == 0) break;
                        await to.WriteAsync(buffer.AsMemory(0, n), ct);
                        have += n;
                        if (total > 0) progress(Math.Min(.99, have / (double)total));
                    }
                    if (total > 0 && have < total) throw new IOException("The connection ended early.");
                }
                break;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && tries < 5 && ex is (IOException or HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError } or OperationCanceledException))
            {
                Log.Warn("ask", $"The download broke off and goes on: {ex.GetType().Name}");
                await Task.Delay(TimeSpan.FromSeconds(3 * (tries + 1)), ct);
            }
        }
        string made;
        await using (var check = File.OpenRead(part)) made = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, ct));
        if (made != hash)
        {
            File.Delete(part);
            throw new InvalidDataException($"{Path.GetFileName(file)} isn't the expected file, so it was thrown away. Try again.");
        }
        File.Move(part, file, overwrite: true);
    }

    public void Remove(AiModel m)
    {
        if (_running == m) Stop();
        for (var i = 0; ; i++)
            try { File.Delete(FileOf(m)); File.Delete(FileOf(m) + ".part"); return; }
            catch (IOException) when (i < 20) { Thread.Sleep(100); }                           // Windows lets go of it a moment later
    }

    // MARK: Running it

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;
    private ProcessJob? _job;
    private HttpClient? _client;
    private AiModel? _running;
    private readonly Queue<string> _said = new();

    public AiModel? Running => _process is { HasExited: false } ? _running : null;
    public bool Starting { get; private set; }
    /// It started, or it's gone.
    public event Action? Changed;

    /// A client that talks to the model, which is started first when it isn't running.
    public async Task<HttpClient> StartAsync(AiModel m, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (Running == m && _client is not null) return _client;
            Stop();
            if (Program is not { } program || !File.Exists(FileOf(m))) throw new FileNotFoundException($"{m.Name} isn't downloaded yet.");
            Starting = true;
            Changed?.Invoke();
            var port = FreePort();
            var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
            var info = new ProcessStartInfo(program)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetDirectoryName(program)!,
            };
            foreach (var arg in new[] { "-m", FileOf(m), "--host", "127.0.0.1", "--port", $"{port}", "-c", $"{Context}", "--parallel", "1", "--jinja", "--no-webui" }) info.ArgumentList.Add(arg);
            info.Environment["LLAMA_API_KEY"] = key;                                          // not in the command line, which other programs can see
            var process = Process.Start(info) ?? throw new IOException("The AI couldn't be started.");
            _process = process;
            _running = m;
            if (OperatingSystem.IsWindows()) (_job = new ProcessJob()).Add(process);
            lock (_said) _said.Clear();
            void Said(string? line) { if (line is not null) lock (_said) { _said.Enqueue(line); if (_said.Count > 40) _said.Dequeue(); } }
            process.OutputDataReceived += (_, e) => Said(e.Data);
            process.ErrorDataReceived += (_, e) => Said(e.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => { if (_process == process) Changed?.Invoke(); };

            // No proxy: what is asked must never leave this PC.
            var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            _client = client;
            var clock = Stopwatch.StartNew();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (process.HasExited) throw new IOException($"{m.Name} stopped while starting. {Why()}");
                try { using var health = await client.GetAsync("/health", ct); if (health.IsSuccessStatusCode) break; }
                catch (HttpRequestException) { }
                if (clock.Elapsed > TimeSpan.FromMinutes(4)) throw new IOException($"{m.Name} took too long to start.");
                await Task.Delay(150, ct);
            }
            Log.Info("ask", $"{m.Name} started in {clock.Elapsed.TotalSeconds:0.0} s");
            return client;
        }
        catch { Stop(); throw; }
        finally { Starting = false; _gate.Release(); Changed?.Invoke(); }
    }

    /// Why it stopped, from what it said last.
    private string Why()
    {
        string all;
        lock (_said) all = string.Join('\n', _said);
        Log.Warn("ask", $"The AI's last lines:\n{all}");
        return all.Contains("memory", StringComparison.OrdinalIgnoreCase) && all.Contains("alloc", StringComparison.OrdinalIgnoreCase)
            ? "There wasn't enough free memory. Close other apps, or choose the lighter model." : "The log says more (Settings › Updates › Open logs).";
    }

    /// Frees the memory. It's loaded again by the next question.
    public void Stop()
    {
        var (process, job, client) = (_process, _job, _client);
        (_process, _job, _client, _running) = (null, null, null, null);
        if (process is null) return;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception ex) { Log.Quiet(ex); }
        job?.Dispose();
        client?.Dispose();
        process.Dispose();
        Changed?.Invoke();
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    public void Dispose() => Stop();
}
