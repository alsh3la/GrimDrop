using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinRT.Interop;

namespace Drop;

/// The Vault page (Web\js\vault.js). While the vault is locked the page gets no names at all.
///   C# → JS: {type:"vault"} how it is, {type:"vaultList"} the files, {type:"vaultSaid"} an answer to something typed, {type:"vaultDone"}, {type:"vaultFile"} what to show of a file
///   JS → C#: commands that begin with vt.
public sealed partial class WebBridge
{
    private bool _vaultShown, _vaultAsking;
    private bool? _helloHere;
    private int _listAsked;
    private List<string> _forVault = [];                       // chosen in Files while the vault was locked

    /// Files dropped on Grim go into the vault while this page is open.
    public bool VaultShown => _vaultShown;

    private void ListenToVault(bool on)
    {
        var v = _window.Vault;
        if (on) { v.Changed += PushVault; v.ListChanged += PushVaultList; v.Finished += VaultDone; }
        else { v.Changed -= PushVault; v.ListChanged -= PushVaultList; v.Finished -= VaultDone; }
    }

    private void PushVault()
    {
        if (!_window.DispatcherQueue.HasThreadAccess) { _window.DispatcherQueue.TryEnqueue(PushVault); return; }
        var v = _window.Vault;
        var o = v.Settings;
        var open = v.Now == Vault.Phase.Open && !v.Locking;
        SetWindowDisplayAffinity(WindowNative.GetWindowHandle(_window), open && _vaultShown && o.HideFromScreen ? 0x11u : 0u);      // WDA_EXCLUDEFROMCAPTURE
        if (!open) WindowsFiles.ForgetPdf("vault|");
        if (!_ready) return;
        Post(new
        {
            type = "vault", phase = v.Locking ? "locking" : v.Now.ToString().ToLowerInvariant(), folder = o.Folder, place = DefaultVault, hello = v.HasHello, helloHere = _helloHere == true, pin = v.HasPin,
            wait = v.Wait?.ToUnixTimeMilliseconds(), code = open ? v.NewCode : null, codeSaved = v.CodeSaved, wantsPin = v.WantsPin, damaged = v.Damaged.Count, outside = v.Outside, waiting = _forVault.Count,
            work = v.Work is { } w ? new { what = w.What, name = open ? w.Name : "", done = w.Done, total = w.Total } : null, copyHere = v.CopyHere,
            settings = new
            {
                autoLock = o.AutoLock, withWindows = o.WithWindows, onHide = o.OnHide, onLeave = o.OnLeave, originals = o.Originals, keepDays = o.KeepDays, helloFirst = o.HelloFirst,
                hideFromScreen = o.HideFromScreen, smallPictures = o.SmallPictures, secondCopy = o.SecondCopy, copied = o.Copied, @checked = o.Checked,
            },
        });
    }

    private static string DefaultVault => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Vault.FolderName);

    /// Adding many small files changes the list many times: once every 300 ms is enough.
    private void PushVaultList()
    {
        if (Interlocked.Exchange(ref _listAsked, 1) != 0) return;
        _ = Task.Delay(_window.Vault.Work is null ? 10 : 300).ContinueWith(_ =>
        {
            Interlocked.Exchange(ref _listAsked, 0);
            var v = _window.Vault;
            var open = v.Now == Vault.Phase.Open && !v.Locking;
            Post(new
            {
                type = "vaultList",
                items = (open ? v.Entries : []).Select(e => new
                {
                    id = e.Id, name = e.About.Name, folder = e.About.Folder, size = e.About.Size, date = new DateTimeOffset(e.About.Modified, TimeSpan.Zero).ToUnixTimeMilliseconds(), added = e.About.Added,
                    from = e.About.From, deleted = e.About.Deleted, older = e.About.Older, kind = FileKinds.Of(e.About.Name).ToString().ToLowerInvariant(),
                }),
            });
        });
    }

    private void VaultDone(VaultResult r)
    {
        if (r.What == "open" && r.Problems.Count == 0) return;
        Post(new { type = "vaultDone", what = r.What, done = r.Done, stopped = r.Stopped, binned = r.Binned, kept = r.Kept, problems = r.Problems.Take(20), more = Math.Max(0, r.Problems.Count - 20) });
    }

    /// Files that were dropped, or chosen in Files. While the vault is locked they stay where they are and wait.
    public void AddToVault(List<string> paths, string into = "")
    {
        var v = _window.Vault;
        if (v.Now == Vault.Phase.Open && !v.Locking) { _ = v.AddAsync(paths, into); return; }
        _forVault = [.. _forVault.Union(paths, StringComparer.OrdinalIgnoreCase)];
        PushVault();
    }

    /// The window was closed to the tray.
    public void VaultHidden() => _window.Vault.Left(hidden: true);

    private void VaultSaid(string about, string? problem) => Post(new { type = "vaultSaid", about, problem });

    private void VaultOpened(string? problem)
    {
        if (problem is not null || _forVault.Count == 0) return;
        var waiting = _forVault;
        _forVault = [];
        PushVault();
        _ = _window.Vault.AddAsync(waiting);
    }

    private async Task OnVaultAsync(string cmd, JsonNode? msg)
    {
        var v = _window.Vault;
        List<string> Ids() => (msg?["ids"] as JsonArray ?? []).Select(i => i?.GetValue<string>()).OfType<string>().ToList();
        v.Touch();
        switch (cmd)
        {
            case "vtShow":
                _vaultShown = Yes(msg, "on");
                if (_vaultShown)
                {
                    v.Back();
                    _helloHere = await VaultHello.SupportedAsync();
                    PushVault();
                    PushVaultList();
                }
                else { v.Left(hidden: false); PushVault(); }
                break;
            case "vtTouch": break;                                         // someone is using the page

            // Making, opening, locking
            case "vtPlace": if (await _window.PickAnyFolderAsync() is { } place) Post(new { type = "vaultPlace", path = place }); break;
            case "vtMake": VaultSaid("make", await v.CreateAsync(Str(msg, "folder") is { Length: > 0 } f ? f : DefaultVault, Str(msg, "pin"))); VaultOpened(v.Now == Vault.Phase.Open ? null : ""); break;
            case "vtExisting": if (await _window.PickAnyFolderAsync() is { } existing) VaultSaid("existing", v.UseExisting(existing)); break;
            case "vtOpen": { var no = await v.OpenAsync(Str(msg, "pin")); VaultSaid("open", no); VaultOpened(no); break; }
            case "vtCode": { var no = await v.OpenWithCodeAsync(Str(msg, "code")); VaultSaid("code", no); VaultOpened(no); break; }
            case "vtHello":
                if (_vaultAsking || !v.HasHello || v.HelloName is not { } name || v.Challenge is not { } challenge) break;
                _vaultAsking = true;
                try
                {
                    if (await VaultHello.AskAsync(name, challenge) is not { } secret) { VaultSaid("hello", null); break; }
                    var no = await v.OpenWithHelloAsync(secret.Length == 0 ? new byte[32] : secret);
                    VaultSaid("open", no);
                    VaultOpened(no);
                }
                finally { _vaultAsking = false; }
                break;
            case "vtLock": await v.LockAsync(); break;
            case "vtNotNow": _forVault = []; PushVault(); break;
            case "vtDetach": _forVault = []; VaultSaid("forget", await v.ForgetAsync(Str(msg, "pin"))); break;
            case "vtLeave" when v.Now is Vault.Phase.Locked or Vault.Phase.Away && !v.HasPin: v.Set(o => o.Folder = null); break;       // the wrong folder was chosen

            // PIN, code, Hello
            case "vtPin": VaultSaid("pin", await v.SetPinAsync(msg?["current"]?.GetValue<string>(), Str(msg, "pin"))); break;
            case "vtNewCode": VaultSaid("renew", await v.RenewCodeAsync(Str(msg, "pin"))); break;
            case "vtCodeSeen": VaultSaid("seen", v.ConfirmCode(Str(msg, "last"))); break;
            case "vtCodeCopy": if (v.NewCode is { } copied) CopyPrivately(copied); break;
            case "vtCodeFile":
                if (v.NewCode is { } written && await _window.PickTextTargetAsync("Grim vault recovery code") is { } file)
                {
                    await File.WriteAllTextAsync(file, $"The recovery code of my Grim vault:\r\n\r\n{written}\r\n\r\nIt opens the vault without the PIN, on any PC. Keep it away from this PC, for example on paper or in a password manager.\r\nMade {DateTime.Now:d MMMM yyyy} on {_session.DeviceName}.\r\n");
                    Say("Saved. Move it somewhere other than this PC.");
                }
                break;
            case "vtHelloOn":
                if (_vaultAsking) break;
                _vaultAsking = true;
                try
                {
                    if (!Yes(msg, "on")) { if (v.HelloName is { } old) await VaultHello.RemoveAsync(old); v.RemoveHello(); }
                    else if (v.Now == Vault.Phase.Open && v.HelloName is { } hello && await VaultHello.SetUpAsync(hello) is var (secret, asked)) v.AddHello(secret, asked);
                }
                catch (NotSupportedException ex) { Say(ex.Message); }
                finally { _vaultAsking = false; PushVault(); }
                break;

            // Files
            case "vtAdd": if (await _window.PickAnyFilesAsync() is { Count: > 0 } files) AddToVault(files, Str(msg, "into")); break;
            case "vtAddFolder": if (await _window.PickAnyFolderAsync() is { } folder) AddToVault([folder], Str(msg, "into")); break;
            case "vtFromFiles":
            {
                var ids = (msg?["ids"] as JsonArray ?? []).Select(i => i!.GetValue<long>()).ToList();
                if (await Task.Run(() => _window.Files.Paths(ids)) is { Count: > 0 } chosen) AddToVault(chosen); else Say("This file isn't there any more.");
                break;
            }
            case "vtStop": v.Stop(); break;
            case "vtOut":
            {
                string? to = null;
                if (!Yes(msg, "back") && (to = await _window.PickAnyFolderAsync()) is null) break;
                _ = v.TakeOutAsync(Ids(), to, Str(msg, "from"), Yes(msg, "copy"));
                break;
            }
            case "vtRename": VaultSaid("edit", await v.RenameAsync(Str(msg, "id"), Str(msg, "name"))); break;
            case "vtMove": VaultSaid("edit", await v.MoveAsync(Ids(), Str(msg, "from"), Str(msg, "to"))); break;
            case "vtDelete": VaultSaid("edit", await v.DeleteAsync(Ids())); break;
            case "vtRestore": VaultSaid("edit", await v.RestoreAsync(Ids())); break;
            case "vtErase": _ = v.DeleteForGoodAsync(Ids()); break;
            case "vtLook": await LookInVaultAsync(Str(msg, "id")); break;
            case "vtOutside":
                if ((await v.OpenOutsideAsync(Str(msg, "id"))).Path is not { } outside) break;
                try { Process.Start(new ProcessStartInfo(outside) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(outside) })?.Dispose(); }
                catch (System.ComponentModel.Win32Exception) { Say("No program on this PC opens this kind of file."); }
                break;

            // Options
            case "vtSet":
                var (key, on, number) = (Str(msg, "key"), Yes(msg, "on"), Int(msg, "number"));
                v.Set(o =>
                {
                    switch (key)
                    {
                        case "autoLock": o.AutoLock = Math.Clamp(number, 0, 1440); break;
                        case "keepDays": o.KeepDays = Math.Clamp(number, 0, 3650); break;
                        case "withWindows": o.WithWindows = on; break;
                        case "onHide": o.OnHide = on; break;
                        case "onLeave": o.OnLeave = on; break;
                        case "helloFirst": o.HelloFirst = on; break;
                        case "hideFromScreen": o.HideFromScreen = on; break;
                        case "smallPictures": o.SmallPictures = on; break;
                        case "originals" when Str(msg, "value") is "bin" or "delete" or "keep": o.Originals = Str(msg, "value"); break;
                    }
                });
                break;
            case "vtSecond":
                if (!Yes(msg, "on")) { v.SetSecondCopy(null); break; }
                if (await _window.PickAnyFolderAsync() is not { } second) { PushVault(); break; }
                if (v.SetSecondCopy(second) is { } wrong) Say(wrong); else _ = v.CopyAsync();
                break;
            case "vtSecondNow": if (v.CopyHere) _ = v.CopyAsync(); else Say("The drive for the second copy isn't connected."); break;
            case "vtCheck": _ = v.CheckAsync(); break;
            case "vtMoveVault": if (await _window.PickAnyFolderAsync() is { } next) _ = v.MoveVaultAsync(next); break;
            case "vtFolder": if (v.Settings.Folder is { } shown && Directory.Exists(shown)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{shown}\"") { UseShellExecute = true })?.Dispose(); break;
        }
    }

    /// The recovery code goes to the clipboard, but not into Windows' clipboard history, its cloud, or Grim's own list and paired devices.
    private void CopyPrivately(string text)
    {
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(text);
        _session.IgnoreNextClip(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(data, new() { IsAllowedInHistory = false, IsRoamable = false });
        Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
        Say("Recovery code copied");
    }

    // MARK: Showing a file, without putting it on the drive

    private async Task LookInVaultAsync(string id)
    {
        var v = _window.Vault;
        if (v.Entry(id) is not { } e) return;
        var (ext, kind) = (Path.GetExtension(e.About.Name), FileKinds.Of(e.About.Name));
        string how = "none", text = "";
        var (more, pages) = (false, 0);
        try
        {
            if (e.About.Size == 0) { }
            else if (kind == FileKind.Picture) how = "image";
            else if (FilePreview.Media.ContainsKey(ext)) how = kind == FileKind.Video ? "video" : "audio";
            else if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) { pages = await WindowsFiles.PdfPagesAsync($"vault|{id}", () => v.Stream(id)!.AsRandomAccessStream()); how = "pdf"; }
            else if (kind is FileKind.Other or FileKind.Document && await Task.Run(() => { using var s = v.Stream(id); return s is null ? null : FilePreview.Text(s); }) is { } t) { (text, more) = (t.Text, t.More); how = "text"; }
        }
        catch (Exception ex) { Log.Quiet(ex); how = "none"; }
        if (v.Now == Vault.Phase.Open && !v.Locking) Post(new { type = "vaultFile", id, how, text, more, pages });
    }

    /// files.grim.invalid/vault/<id>, …/vault/<id>/small and …/vault/<id>/<page of a PDF>
    private async Task<Served?> ServeVaultAsync(string[] parts, string? range)
    {
        var v = _window.Vault;
        var id = parts[1];
        if (v.Entry(id) is not { } e) return null;
        var ext = Path.GetExtension(e.About.Name);
        if (parts.Length > 2 && uint.TryParse(parts[2], out var page))
            return await WindowsFiles.PdfPageAsync($"vault|{id}", () => v.Stream(id)!.AsRandomAccessStream(), page, 1400) is { } png ? new Served(await InMemoryAsync(png), "image/png", Extra: KeepNot) : null;
        if (FilePreview.Media.TryGetValue(ext, out var type))
        {
            using var file = v.Stream(id);
            if (file is null) return null;
            if (FilePreview.Range(range, file.Length, PartBytes) is not var (from, to)) return new Served(null, type, 416, $"Content-Range: bytes */{file.Length}");
            var bytes = new byte[to - from + 1];
            file.Position = from;
            file.ReadExactly(bytes);
            var whole = range is null && bytes.Length == file.Length;
            return new Served(await InMemoryAsync(bytes), type, whole ? 200 : 206, $"Accept-Ranges: bytes\r\n{KeepNot}{(whole ? "" : $"\r\nContent-Range: bytes {from}-{to}/{file.Length}")}");
        }
        if (FileKinds.Of(e.About.Name) != FileKind.Picture) return null;
        var small = parts.Length > 2;
        if (small || !FilePreview.Pictures.ContainsKey(ext))
        {
            if (small && ext.Equals(".svg", StringComparison.OrdinalIgnoreCase)) return null;
            await _thumbTurns.WaitAsync();
            try
            {
                if (v.Stream(id) is not { } file) return null;
                using var stream = file.AsRandomAccessStream();
                return new Served(await InMemoryAsync(await WindowsFiles.JpegAsync(stream, small ? 360u : 2400u)), "image/jpeg", Extra: KeepNot);
            }
            catch (Exception ex) { Log.Quiet(ex); return new Served(null, "text/plain", 415); }
            finally { _thumbTurns.Release(); }
        }
        using var picture = v.Stream(id);
        if (picture is null) return null;
        var all = new byte[picture.Length];
        picture.ReadExactly(all);
        return new Served(await InMemoryAsync(all), FilePreview.Pictures[ext], Extra: KeepNot);
    }

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint how);
}
