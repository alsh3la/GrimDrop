using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Win32;

namespace Drop;

/// TailRemote (github.com/lewisorton/tailremote, AGPL-3.0), the free program that shows this PC in a browser.
/// It stays a program of its own: Grim fetches its official installer, runs its commands and asks its local address how it is.
public sealed class TailRemote : IDisposable
{
    private const string Releases = "https://github.com/lewisorton/tailremote/releases/";
    private const string ReleaseList = "https://api.github.com/repos/lewisorton/tailremote/releases?per_page=20";
    private const string Signer = "Shanghai Resu Information Technology Co., Ltd.";      // who signs TailRemote's installer
    private const string Local = "http://127.0.0.1:17581";
    private const string AppKey = @"Software\TailRemote";
    private const int Cancelled = 1223;

    private readonly HttpClient _local = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(2) }) { Timeout = TimeSpan.FromSeconds(15) };

    /// Only for 64-bit Intel and AMD PCs.
    public static bool Supported => RuntimeInformation.OSArchitecture == Architecture.X64;

    /// Where it is installed and which version, or null.
    public static (string Program, string Version)? Find()
    {
        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
            try
            {
                using var key = root.OpenSubKey(AppKey);
                if (key?.GetValue("InstallLocation") is not string { Length: > 0 } folder) continue;
                var program = Path.Combine(folder, "TailRemote.exe");
                if (File.Exists(program)) return (program, key.GetValue("Version") as string ?? "");
            }
            catch (Exception ex) { Log.Quiet(ex); }
        return null;
    }

    // MARK: Installing and updating

    /// The newest version for Windows. Some releases are only for the Mac or Linux; then it's an earlier one.
    public static async Task<(string Version, string Url, string File, string Sha256)> NewestAsync(CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Grim");
        async Task<(string, string, string, string)?> In(string folder) =>
            RemoteRules.Setup(await http.GetStringAsync(folder + "SHA256SUMS.txt", ct)) is { } s ? (s.Version, folder + s.File, s.File, s.Sha256) : null;
        if (await In(Releases + "latest/download/") is { } latest) return latest;
        foreach (var tag in RemoteRules.WindowsReleases(await http.GetStringAsync(ReleaseList, ct)))
            if (await In($"{Releases}download/{tag}/") is { } earlier) return earlier;
        throw new IOException("TailRemote has no installer for Windows right now. Try again later.");
    }

    /// Fetches the installer, checks it and runs it. Windows asks once. An update keeps the service when there is one.
    public static async Task InstallAsync(string folder, bool service, Action<double> progress, Action installing, CancellationToken ct = default)
    {
        var newest = await NewestAsync(ct);
        Directory.CreateDirectory(folder);
        var setup = Path.Combine(folder, newest.File);
        try
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            using (var answer = await http.GetAsync(newest.Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                answer.EnsureSuccessStatusCode();
                var total = answer.Content.Headers.ContentLength ?? 0;
                await using var from = await answer.Content.ReadAsStreamAsync(ct);
                await using var to = File.Create(setup);
                var part = new byte[1 << 16];
                long done = 0;
                for (int n; (n = await from.ReadAsync(part, ct)) > 0;)
                {
                    await to.WriteAsync(part.AsMemory(0, n), ct);
                    if (total > 0) progress(Math.Min(1, (done += n) / (double)total));
                }
            }
            // Open for reading until it has run, so nothing can take its place after the check.
            await using var held = new FileStream(setup, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!Convert.ToHexString(await SHA256.HashDataAsync(held, ct)).Equals(newest.Sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException("The installer isn't the expected file, so it wasn't used.");
            if (!SignedByTailRemote(setup)) throw new IOException("The installer isn't signed by TailRemote's maker, so it wasn't used.");

            // Grim decides when it runs, so it doesn't add itself to what starts with Windows.
            using (var key = Registry.CurrentUser.CreateSubKey(AppKey))
                if (key.GetValue("ConfiguredLoginItem") is not 1) key.SetValue("ConfiguredLoginItem", 1, RegistryValueKind.DWord);
            installing();
            var code = await RunAsync(setup, $"/VERYSILENT {(service ? "--remote-unlock" : "--no-remote-unlock")}", TimeSpan.FromMinutes(5), admin: true);
            if (code != 0) throw new IOException($"TailRemote's installer stopped (code {code}).");
            if (Find() is null) throw new IOException("TailRemote wasn't installed.");
            Log.Info("remote", $"TailRemote {newest.Version} installed");
        }
        finally { try { File.Delete(setup); } catch (Exception ex) { Log.Quiet(ex); } }
    }

    /// Windows trusts the signature, and it is the maker's.
    public static bool SignedByTailRemote(string file)
    {
        var info = new FileInfoW { Size = (uint)Marshal.SizeOf<FileInfoW>(), Path = file };
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfoW>());
        try
        {
            Marshal.StructureToPtr(info, pointer, false);
            var data = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(), Ui = 2 /* none */, Union = 1 /* a file */, File = pointer, Flags = 0x1000 /* no network for revocation */ };
            if (WinVerifyTrust(new IntPtr(-1), new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"), ref data) != 0) return false;
#pragma warning disable SYSLIB0057      // the only way to read who signed a program
            using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
#pragma warning restore SYSLIB0057
            return signer.GetNameInfo(X509NameType.SimpleName, false) == Signer;
        }
        catch (CryptographicException) { return false; }
        finally { Marshal.DestroyStructure<FileInfoW>(pointer); Marshal.FreeHGlobal(pointer); }
    }

    // MARK: Its commands

    /// Runs `TailRemote.exe start`, `stop`, `direct on`…; throws with its own words when it refuses.
    public static async Task CommandAsync(params string[] arguments)
    {
        var program = Find()?.Program ?? throw new IOException("TailRemote isn't installed.");
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(program),
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw new IOException("TailRemote didn't start.");
        var said = new StringBuilder();
        process.OutputDataReceived += (_, _) => { };          // it has addresses and the code, which nothing here needs
        process.ErrorDataReceived += (_, e) => { lock (said) said.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var late = new CancellationTokenSource(TimeSpan.FromMinutes(2));      // Windows may be asking for permission
        await WaitAsync(process, late.Token);
        if (process.ExitCode == 0) return;
        await Task.Delay(100, CancellationToken.None);         // its last words
        string words;
        lock (said) words = said.ToString().Trim();
        throw new IOException(words.StartsWith("Error: ", StringComparison.Ordinal) ? words[7..] : words == "" ? $"TailRemote stopped (code {process.ExitCode})." : words);
    }

    /// Waits for the end of the process itself. WaitForExitAsync would also wait for the output, which a program it started may keep open.
    private static async Task WaitAsync(Process process, CancellationToken ct)
    {
        try { while (!process.HasExited) await Task.Delay(100, ct); }
        catch (OperationCanceledException) { throw new IOException("TailRemote didn't answer in time."); }
    }

    /// Being reachable while Windows is locked needs a Windows service, and Windows asks before it's added or removed.
    public static async Task ServiceAsync(bool on)
    {
        var program = Find()?.Program ?? throw new IOException("TailRemote isn't installed.");
        if (await RunAsync(program, on ? "--install-service" : "--uninstall-service", TimeSpan.FromMinutes(2), admin: true) is var code and not 0)
            throw new IOException($"TailRemote couldn't change it (code {code}).");
    }

    public static void OpenWindow()
    {
        if (Find() is { } found) Process.Start(new ProcessStartInfo(found.Program) { UseShellExecute = true })?.Dispose();
    }

    private static async Task<int> RunAsync(string program, string arguments, TimeSpan patience, bool admin)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = true, Verb = admin ? "runas" : "", WindowStyle = ProcessWindowStyle.Hidden }) ?? throw new IOException("Windows didn't start it.");
            using var late = new CancellationTokenSource(patience);
            await WaitAsync(process, late.Token);
            return process.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Cancelled) { throw new OperationCanceledException("Windows' question was answered with No."); }
    }

    // MARK: Its local address

    /// Written anew each time it starts, and only this user can read it. Older versions keep it in the user's own folder.
    private static string? Key()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.LocalApplicationData })
            try
            {
                var file = Path.Combine(Environment.GetFolderPath(folder), "TailRemote", "local.key");
                if (File.Exists(file) && File.ReadAllText(file).Trim() is { } key && RemoteRules.IsId(key)) return key;
            }
            catch (Exception ex) { Log.Quiet(ex); }
        return null;
    }

    /// Null when it isn't running.
    private async Task<(bool Ok, string Text)?> AskAsync(HttpMethod method, string path, string? json = null)
    {
        if (Key() is not { } key) return null;
        using var request = new HttpRequestMessage(method, Local + path);
        request.Headers.Add("Origin", Local);
        request.Headers.Add("X-TailRemote-Local", key);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
        try
        {
            using var answer = await _local.SendAsync(request);
            return (answer.StatusCode == HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
    }

    public async Task<RemoteRules.Status?> StatusAsync() => await AskAsync(HttpMethod.Get, "/api/status") is { Ok: true } a ? RemoteRules.Read(a.Text) : null;

    public async Task<List<RemoteRules.Trusted>> TrustedAsync() => await AskAsync(HttpMethod.Get, "/api/direct/credentials") is { Ok: true } a ? RemoteRules.ReadTrusted(a.Text) : [];

    public async Task ForgetAsync(string id)
    {
        if (RemoteRules.IsId(id) && await AskAsync(HttpMethod.Delete, "/api/direct/credentials/" + id) is not { Ok: true }) throw new IOException("TailRemote didn't remove the device.");
    }

    /// Names of the devices in Tailscale, by id.
    public static async Task<Dictionary<string, string>> NamesAsync()
    {
        var program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
        if (!File.Exists(program)) return [];
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, "status --json") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 })!;
            using var late = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            return RemoteRules.Names(await process.StandardOutput.ReadToEndAsync(late.Token));
        }
        catch (Exception ex) { Log.Quiet(ex); return []; }
    }

    public void Dispose() => _local.Dispose();

    // MARK: Win32

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoW { public uint Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path; public IntPtr Handle, Subject; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size; public IntPtr Policy, Sip; public uint Ui, Revocation, Union; public IntPtr File;
        public uint Action; public IntPtr State, Url; public uint Flags, Context; public IntPtr Signature;
    }

    [DllImport("wintrust.dll")]
    private static extern int WinVerifyTrust(IntPtr window, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref TrustData data);
}
