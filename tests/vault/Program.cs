using System.Security.Cryptography;
using System.Text;
using Drop;

var top = Directory.CreateTempSubdirectory("grim-vault").FullName;
int passed = 0, failed = 0;
void Check(string what, bool ok, object? got = null) { if (ok) passed++; else { failed++; Console.WriteLine($"FAILED  {what}  (got {got})"); } }

string P(params string[] parts) => Path.Combine([top, .. parts]);
string Put(string text, params string[] parts) { var p = P(parts); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); return p; }
string Read(params string[] parts) => File.Exists(P(parts)) ? File.ReadAllText(P(parts)) : "(none)";
static byte[] Seal(byte[] b) => [.. b.Select(x => (byte)(x ^ 0x5A))];

const string Pin = "482913";
var now = DateTimeOffset.UtcNow;
var bin = new TestBin(P("bin"));
Vault Make(string pc = "pc") => new(P(pc, "vault.json"), P(pc, "vault-pc.json"), P(pc, "open"), bin, Seal, Seal, () => now) { PinRounds = 2000 };
Directory.CreateDirectory(P("pc")); Directory.CreateDirectory(P("pc2")); Directory.CreateDirectory(P("pc3"));
VaultEntry? Find(Vault v, string name, bool deleted = false) => v.Entries.FirstOrDefault(e => e.About.Name == name && e.About.Deleted is not null == deleted);
string Inside(Vault v, string name) { using var s = v.Stream(Find(v, name)!.Id)!; return new StreamReader(s).ReadToEnd(); }
// Opening and adding go on with small things afterwards.
async Task Quiet(Vault v) { for (var i = 0; i < 3; i++) { await Task.Delay(30); await v.RestoreAsync([]); } await Task.Delay(30); }

// The format
{
    var key = RandomNumberGenerator.GetBytes(32);
    foreach (var size in new[] { 0, 1, VaultFile.PartSize - 1, VaultFile.PartSize, VaultFile.PartSize + 1, 2 * VaultFile.PartSize, 3 * VaultFile.PartSize + 77 })
    {
        var data = RandomNumberGenerator.GetBytes(size);
        var path = P($"f{size}.grimlock");
        VaultFile.Write(path, key, RandomNumberGenerator.GetBytes(32), new MemoryStream(data), new() { Name = "x" }, null, default);
        var back = new MemoryStream();
        VaultFile.Read(path, key, back, null, default);
        Check($"{size} bytes in and out", back.ToArray().AsSpan().SequenceEqual(data) && new FileInfo(path).Length == VaultFile.LengthFor(size));
        using var s = new VaultFile.VaultStream(path, key);
        if (size > 10) { s.Position = size - 9; var end = new byte[9]; s.ReadExactly(end); Check($"the end of {size}", end.AsSpan().SequenceEqual(data.AsSpan(size - 9))); }
    }
    bool Bad(string path) { try { VaultFile.Verify(path, key, null, default); return false; } catch (InvalidDataException) { return true; } }
    var big = P($"f{3 * VaultFile.PartSize + 77}.grimlock");
    var good = File.ReadAllBytes(big);
    void With(string what, Func<byte[], byte[]> change) { File.WriteAllBytes(big, change([.. good])); Check(what, Bad(big)); }
    With("one changed byte is noticed", b => { b[VaultFile.Start + VaultFile.PartSize + 500] ^= 1; return b; });
    With("a file that was cut short is noticed", b => b[..(VaultFile.Start + 2 * (VaultFile.PartSize + 16))]);
    With("parts in another order are noticed", b => { var one = b.AsSpan(VaultFile.Start, VaultFile.PartSize + 16).ToArray(); b.AsSpan(VaultFile.Start + VaultFile.PartSize + 16, VaultFile.PartSize + 16).CopyTo(b.AsSpan(VaultFile.Start)); one.CopyTo(b, VaultFile.Start + VaultFile.PartSize + 16); return b; });
    File.WriteAllBytes(big, good);
    VaultFile.Change(big, key, a => a with { Name = "second" }); VaultFile.Change(big, key, a => a with { Name = "third" });
    Check("a new name", VaultFile.Look(big, key).About.Name == "third" && !Bad(big));
    foreach (var slot in new[] { 0, 1 })
    {
        var torn = File.ReadAllBytes(big);
        torn.AsSpan(VaultFile.FirstSlot + slot * VaultFile.SlotSize + 100, 3000).Clear();
        File.WriteAllBytes(P("torn.grimlock"), torn);
        Check($"half a written name {slot}: the other one counts", VaultFile.Look(P("torn.grimlock"), key).About.Name is "second" or "third");
    }
    Check("another key opens nothing", ((Func<bool>)(() => { try { VaultFile.Look(big, new byte[32]); return false; } catch (InvalidDataException) { return true; } }))());
    foreach (var f in Directory.GetFiles(top, "*.grimlock")) File.Delete(f);
}

// PINs and codes
Check("easy PINs", VaultKeys.PinProblem("111111") is not null && VaultKeys.PinProblem("123456") is not null && VaultKeys.PinProblem("12345") is not null && VaultKeys.PinProblem(Pin) is null && VaultKeys.PinProblem("قطة سوداء") is null);
{
    var c = VaultKeys.NewCode();
    Check("a code, typed carelessly", VaultKeys.ReadCode(" " + c.ToLowerInvariant().Replace("-", " ").Replace('0', 'o').Replace('1', 'l')) == c.Replace("-", ""), c);
    var wrong = c.ToCharArray(); wrong[2] = wrong[2] == 'A' ? 'B' : 'A';
    Check("a typing mistake is nearly always seen", Enumerable.Range(0, 40).Count(_ => { var x = VaultKeys.NewCode().ToCharArray(); x[7] = x[7] == 'A' ? 'B' : 'A'; return VaultKeys.ReadCode(new string(x)) is null; }) > 30);
}

// Making one, in and out
var v = Make();
Check("no vault yet", v.Now == Vault.Phase.None);
Check("make", await v.CreateAsync(P("vault"), Pin) is null && v.Now == Vault.Phase.Open && v.NewCode is { Length: 29 } && !v.CodeSaved);
var code = v.NewCode!;
Check("the code is asked for", v.ConfirmCode("00000") is not null && !v.CodeSaved && v.ConfirmCode(code[^5..].ToLowerInvariant()) is null && v.CodeSaved && v.NewCode is null);
var one = Put("one", "Docs", "one.txt");
Put("two", "Docs", "Trip", "two.txt"); Put("ثلاثة", "Docs", "Trip", "deep", "ملف.txt"); Put("", "Docs", "Trip", "empty.txt");
var date = new DateTime(2020, 2, 2, 2, 2, 2, DateTimeKind.Utc); File.SetLastWriteTimeUtc(one, date);
var r = await v.AddAsync([one, P("Docs", "Trip")]);
Check("add", r is { Done: 4, Binned: 4, Problems.Count: 0 } && Inside(v, "one.txt") == "one" && Find(v, "ملف.txt")!.About.Folder == "Trip/deep" && Inside(v, "empty.txt") == "", string.Join("|", r.Problems));
Check("the originals are in the bin", !File.Exists(one) && !Directory.Exists(P("Docs", "Trip")) && bin.Find(one) is not null);
Check("nothing to read in the folder", Directory.GetFiles(P("vault")).All(f => !Encoding.UTF8.GetString(File.ReadAllBytes(f)).Contains("one.txt")) && Directory.GetFiles(P("vault"), "*.grimlock").Length == 4);
r = await v.TakeOutAsync([Find(v, "one.txt")!.Id], null, "", copy: false);
Check("back to where it was", r.Done == 1 && Read("Docs", "one.txt") == "one" && File.GetLastWriteTimeUtc(one) == date && Find(v, "one.txt") is null && Directory.GetFiles(P("vault"), "*.grimlock").Length == 3, string.Join("|", r.Problems));
r = await v.TakeOutAsync([.. v.Entries.Select(e => e.Id)], P("Out"), "", copy: true);
Check("a copy keeps its folders", r.Done == 3 && Read("Out", "Trip", "deep", "ملف.txt") == "ثلاثة" && v.Entries.Count == 3);
Put("mine", "Out2", "two.txt");
await v.TakeOutAsync([Find(v, "two.txt")!.Id], P("Out2"), "Trip", copy: true);
Check("never over another file", Read("Out2", "two.txt") == "mine" && Read("Out2", "two (2).txt") == "two");
bin.Closed = true;
r = await v.AddAsync([one]);
Check("no bin: the original stays, and it's said", r is { Done: 1, Kept: 1, Problems.Count: 1 } && File.Exists(one), string.Join("|", r.Problems));
bin.Closed = false;
v.Set(o => o.Originals = "keep"); r = await v.AddAsync([one]);
Check("keep, and two with one name", r is { Done: 1, Problems.Count: 0 } && File.Exists(one) && Find(v, "one (2).txt") is not null);
v.Set(o => o.Originals = "delete"); r = await v.AddAsync([Put("gone", "Docs", "gone.txt")]);
Check("delete", r.Done == 1 && !File.Exists(P("Docs", "gone.txt")) && bin.Find(P("Docs", "gone.txt")) is null);
v.Set(o => o.Originals = "bin");
r = await v.AddAsync([P("vault"), top, P("nothing.txt")]);
Check("not the vault itself", r.Done == 0 && r.Problems.Count == 3 && v.Now == Vault.Phase.Open);

// Names, folders, Deleted
Check("rename", await v.RenameAsync(Find(v, "gone.txt")!.Id, "here.txt") is null && Inside(v, "here.txt") == "gone" && await v.RenameAsync(Find(v, "here.txt")!.Id, "a/b") is not null);
await v.MoveAsync([.. v.Entries.Where(e => e.About.Folder.StartsWith("Trip")).Select(e => e.Id)], "", " Travel \\ 2026 ");
Check("move", Find(v, "ملف.txt")!.About.Folder == "Travel/2026/Trip/deep" && Find(v, "two.txt")!.About.Folder == "Travel/2026/Trip");
await v.DeleteAsync([Find(v, "here.txt")!.Id]);
Check("deleted is still there", Find(v, "here.txt") is null && Find(v, "here.txt", true) is not null && (await v.DeleteForGoodAsync([Find(v, "two.txt")!.Id])).Done == 0);
await v.RestoreAsync([Find(v, "here.txt", true)!.Id]); Check("restored", Inside(v, "here.txt") == "gone");

// Lock, wrong PINs, waiting
await v.LockAsync();
Check("locked", v.Now == Vault.Phase.Locked && v.Entries.Count == 0 && (await v.AddAsync([one])).Done == 0 && File.Exists(one));
v = Make();
Check("after a restart", v.Now == Vault.Phase.Locked && v.HasPin && v.CodeSaved);
for (var i = 0; i < 5; i++) Check("wrong PIN", await v.OpenAsync("999999") is not null && v.Now == Vault.Phase.Locked);
Check("then it waits, also with the right one", v.Wait is not null && await v.OpenAsync(Pin) is not null);
v = Make();
Check("a restart doesn't help", v.Wait is not null && await v.OpenAsync(Pin) is not null);
now += TimeSpan.FromSeconds(31);
Check("after the wait", await v.OpenAsync(Pin) is null && Inside(v, "here.txt") == "gone" && v.Wait is null);
Check("the wait grows to an hour", VaultKeys.WaitAfter(4) == TimeSpan.Zero && VaultKeys.WaitAfter(6) == TimeSpan.FromMinutes(1) && VaultKeys.WaitAfter(500) == TimeSpan.FromHours(1));
await Quiet(v);

// Windows Hello (its secret stands for the signature)
var secret = RandomNumberGenerator.GetBytes(32);
v.AddHello(secret, [1, 2, 3]); await v.LockAsync();
Check("Hello", v.HasHello && await v.OpenWithHelloAsync(secret) is null && v.Now == Vault.Phase.Open);
await v.LockAsync();
Check("Hello was set up again", await v.OpenWithHelloAsync(new byte[32]) is not null && !v.HasHello && v.HasPin && await v.OpenAsync(Pin) is null);

// A forgotten PIN, a new code, another PC
await v.LockAsync();
Check("not a code", await v.OpenWithCodeAsync("hello") is not null && await v.OpenWithCodeAsync(VaultKeys.NewCode()) is not null && v.Now == Vault.Phase.Locked);
Check("forgotten PIN", await v.OpenWithCodeAsync(code) is null && v.WantsPin && await v.SetPinAsync(null, "secret words") is null && !v.WantsPin);
Check("changing it needs the old one", await v.SetPinAsync("nope", Pin) is not null && await v.SetPinAsync("secret words", Pin) is null);
Check("a new code", await v.RenewCodeAsync("nope") is not null && await v.RenewCodeAsync(Pin) is null && v.NewCode != code && !v.CodeSaved);
var newCode = v.NewCode!;
await v.LockAsync();
Check("the old code is over", await v.OpenWithCodeAsync(code) is not null && await v.OpenWithCodeAsync(newCode) is null && v.CodeSaved);
await v.SetPinAsync(null, Pin);
code = newCode;
Copy(P("vault"), P("usb", "Grim Vault"));
var other = Make("pc2");
Check("another PC", other.UseExisting(P("Docs")) is not null && other.UseExisting(P("usb")) is null && other.Now == Vault.Phase.Locked && !other.HasPin && await other.OpenAsync(Pin) is not null);
Check("opens with the code", await other.OpenWithCodeAsync(code) is null && Inside(other, "here.txt") == "gone" && await other.SetPinAsync(null, "another1") is null);
Check("forget needs the PIN", await other.ForgetAsync("x") is not null && await other.ForgetAsync("another1") is null && other.Now == Vault.Phase.None && File.Exists(P("usb", "Grim Vault", "grim-vault.json")));
Copy(P("usb", "Grim Vault"), P("usb2", "Grim Vault"));
Check("a vault that is there isn't left for another", v.UseExisting(P("usb2")) is not null);
other = Make("pc3");
other.UseExisting(P("usb2")); await other.OpenWithCodeAsync(code); await other.SetPinAsync(null, Pin); await other.LockAsync();
Directory.Move(P("usb2"), P("usb3"));
Check("its drive is gone: the folder is chosen where it is now, with the same PIN", other.Now == Vault.Phase.Away && other.UseExisting(P("usb3")) is null && await other.OpenAsync(Pin) is null);
await other.LockAsync();
foreach (var f in new[] { "grim-vault.json", "grim-vault-spare.json" }) File.Delete(P("vault", f));
await v.LockAsync();
Check("lost key files: this PC has a spare", v.Now == Vault.Phase.Locked && await v.OpenAsync(Pin) is null && VaultKeys.ReadDoor(P("vault")) is not null);
File.WriteAllText(P("vault", "grim-vault.json"), "{ half");
Check("a damaged one", VaultKeys.ReadDoor(P("vault")) is not null);
Directory.Move(P("vault"), P("away")); await v.TickAsync();
Check("the drive is unplugged", v.Now == Vault.Phase.Away);
Directory.Move(P("away"), P("vault")); Check("and back", v.Now == Vault.Phase.Locked && await v.OpenAsync(Pin) is null);
await Quiet(v);

// A power cut at every step of adding and taking out: the content is always somewhere, and in the end exactly once
foreach (var step in new[] { "written", "compared", "in the vault", "original gone" })
{
    var path = Put($"cut {step}", "Docs", $"cut {step}.txt");
    v.At = s => { if (s == step) throw new Vault.CrashedException(); };
    try { await v.AddAsync([path]); Check($"cut at {step}", false); } catch (Vault.CrashedException) { }
    v = Make(); await v.OpenAsync(Pin); await Quiet(v);
    var (here, inside) = (File.Exists(path), Find(v, $"cut {step}.txt") is not null);
    Check($"adding cut at “{step}”: nothing is lost", (here || inside) && (!inside || Inside(v, $"cut {step}.txt") == $"cut {step}") && (!here || Read("Docs", $"cut {step}.txt") == $"cut {step}"), (here, inside));
    Check($"no half files after “{step}”", Directory.GetFiles(P("vault"), "*.part").Length == 0);
}
{
    // The locked copy was complete, and the original went, but the new name never reached the drive.
    var e = Find(v, "cut original gone.txt")!;
    await v.LockAsync(); File.Move(e.Path, e.Path + ".part");
    v = Make(); await v.OpenAsync(Pin); await Quiet(v);
    Check("the only copy is unfinished in name only: it's kept", Inside(v, "cut original gone.txt") == "cut original gone");
}
foreach (var step in new[] { "taken out", "out" })
{
    await v.AddAsync([Put($"back {step}", "Docs", $"back {step}.txt")]);
    v.At = s => { if (s == step) throw new Vault.CrashedException(); };
    try { await v.TakeOutAsync([Find(v, $"back {step}.txt")!.Id], P("Docs"), "", false); Check($"cut at {step}", false); } catch (Vault.CrashedException) { }
    v = Make(); await v.OpenAsync(Pin); await Quiet(v);
    Check($"taking out cut at “{step}”: still in the vault", Inside(v, $"back {step}.txt") == $"back {step}" && (step != "out" || Read("Docs", $"back {step}.txt") == $"back {step}"));
}

// Changed while it's being added, stopped, in use
{
    var path = Put("before", "Docs", "busy.txt");
    v.At = s => { if (s == "in the vault") File.WriteAllText(path, "changed after"); };
    r = await v.AddAsync([path]); v.At = null;
    Check("changed in the meantime: both stay", Read("Docs", "busy.txt") == "changed after" && Inside(v, "busy.txt") == "before" && r.Problems.Count == 1);
    path = Put("stop me", "Docs", "stop.txt");
    v.At = s => { if (s == "written") v.Stop(); };
    r = await v.AddAsync([path]); v.At = null;
    Check("stopped: nothing happened", r.Stopped && Read("Docs", "stop.txt") == "stop me" && Find(v, "stop.txt") is null && Directory.GetFiles(P("vault"), "*.part").Length == 0);
    Check("and the next one works", (await v.AddAsync([path])).Done == 1);
    path = Put("held", "Docs", "held.txt");
    using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) r = await v.AddAsync([path]);
    Check("open in another program", r is { Done: 0, Problems.Count: 1 } && Read("Docs", "held.txt") == "held");
}

// Open in another program
{
    var (path, problem) = await v.OpenOutsideAsync(Find(v, "here.txt")!.Id);
    Check("opened outside", problem is null && File.ReadAllText(path!) == "gone" && (await v.OpenOutsideAsync(Find(v, "here.txt")!.Id)).Path == path, problem);
    await v.LockAsync(); Check("unchanged: the copy is gone", !File.Exists(path) && v.Outside == 0);
    await v.OpenAsync(Pin); await Quiet(v);
    path = (await v.OpenOutsideAsync(Find(v, "here.txt")!.Id)).Path!;
    File.WriteAllText(path, "edited once"); File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-5)); await v.TickAsync();
    Check("a change comes back by itself", Inside(v, "here.txt") == "edited once" && Find(v, "here.txt", true) is { About.Older: true });
    File.WriteAllText(path, "edited twice"); File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, "export.txt"), "beside"); await v.LockAsync(); await v.OpenAsync(Pin); await Quiet(v);
    Check("the last change comes back on locking, with what was saved beside it", Inside(v, "here.txt") == "edited twice" && Inside(v, "export.txt") == "beside" && v.Entries.Count(e => e.About.Name == "here.txt") == 2 && v.Outside == 0);
    path = (await v.OpenOutsideAsync(Find(v, "here.txt")!.Id)).Path!;
    using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        now += TimeSpan.FromSeconds(50); await v.TickAsync();
        for (var i = 0; i < 8; i++) { now += TimeSpan.FromSeconds(50); await v.TickAsync(); }
        Check("in use: not locked by the clock", v.Now == Vault.Phase.Open);
        await v.LockAsync(); Check("locked by hand: the copy waits", v.Now == Vault.Phase.Locked && File.Exists(path));
    }
    File.WriteAllText(path, "after locking"); await v.TickAsync();
    Check("changed while locked: it waits", v.Outside == 1 && File.ReadAllText(path) == "after locking");
    v = Make(); await v.TickAsync(); Check("also over a restart", File.Exists(path));
    await v.OpenAsync(Pin); await Quiet(v);
    Check("and is in the vault once that opens", Inside(v, "here.txt") == "after locking" && !File.Exists(path) && v.Outside == 0);
    v.At = s => { if (s == "saved back") throw new Vault.CrashedException(); };
    path = (await v.OpenOutsideAsync(Find(v, "here.txt")!.Id)).Path!;
    File.WriteAllText(path, "cut"); File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-5));
    try { await v.TickAsync(); Check("cut while saving back", false); } catch (Vault.CrashedException) { }
    v = Make(); await v.OpenAsync(Pin); await Quiet(v);
    Check("cut while saving back: the old and the new are there", v.Entries.Count(e => e.About.Name == "here.txt" && e.About.Deleted is null) == 2 && v.Outside == 0);
}

// The clock, Windows, the window
{
    now += TimeSpan.FromSeconds(30); v.Touch(); await v.TickAsync(); Check("not yet", v.Now == Vault.Phase.Open);
    for (var i = 0; i < 7; i++) { now += TimeSpan.FromSeconds(50); await v.TickAsync(); }
    Check("locks after 5 minutes", v.Now == Vault.Phase.Locked);
    await v.OpenAsync(Pin); await Quiet(v); v.Set(o => o.AutoLock = 0);
    for (var i = 0; i < 7; i++) { now += TimeSpan.FromSeconds(50); await v.TickAsync(); } Check("or never", v.Now == Vault.Phase.Open);
    now += TimeSpan.FromHours(1); await v.TickAsync(); Check("the PC slept", v.Now == Vault.Phase.Locked);
    await v.OpenAsync(Pin); await Quiet(v); v.ScreenLocked = () => true; now += TimeSpan.FromSeconds(5); await v.TickAsync(); Check("Windows was locked", v.Now == Vault.Phase.Locked); v.ScreenLocked = null;
    await v.OpenAsync(Pin); await Quiet(v); v.Left(hidden: false); await Task.Delay(100); Check("another page: stays open unless chosen", v.Now == Vault.Phase.Open);
    v.Left(hidden: true); await Task.Delay(200); Check("the window was closed", v.Now == Vault.Phase.Locked); await v.OpenAsync(Pin); await Quiet(v);
}

// The second copy, damage, checking, moving
{
    Directory.CreateDirectory(P("drive2"));
    Check("not inside the vault", v.SetSecondCopy(P("vault")) is not null && v.SetSecondCopy(P("drive2")) is null);
    await v.CopyAsync();
    string[] Names(params string[] at) => [.. Directory.GetFiles(P(at), "*.grimlock").Select(Path.GetFileName).Order()!];
    var copy = new[] { "drive2", Vault.CopyName };
    Check("a second copy", Names(copy).SequenceEqual(Names("vault")) && v.Settings.Copied is not null);
    await v.RenameAsync(Find(v, "export.txt")!.Id, "exported.txt"); await Quiet(v); await v.CopyAsync();
    Check("follows a new name", File.ReadAllBytes(Path.Combine(P(copy), Find(v, "exported.txt")!.Id + ".grimlock")).AsSpan().SequenceEqual(File.ReadAllBytes(Find(v, "exported.txt")!.Path)));
    await v.DeleteAsync([Find(v, "two.txt")!.Id]); var erased = Find(v, "two.txt", true)!.Id;
    await v.DeleteForGoodAsync([erased]); await Quiet(v); await v.CopyAsync();
    Check("follows what is deleted for good", !Names(copy).Contains(erased + ".grimlock") && Names(copy).SequenceEqual(Names("vault")));
    var lost = Find(v, "exported.txt")!; await v.LockAsync(); File.Move(lost.Path, P("lost")); await v.OpenAsync(Pin); await Quiet(v); await v.CopyAsync();
    Check("never follows what is only missing", Names(copy).Contains(lost.Id + ".grimlock")); File.Move(P("lost"), lost.Path);
    await v.LockAsync(); await v.OpenAsync(Pin); await Quiet(v);

    var hurt = Find(v, "exported.txt")!; var bytes = File.ReadAllBytes(hurt.Path); bytes[VaultFile.Start + 2] ^= 9; File.WriteAllBytes(hurt.Path, bytes);
    r = await v.TakeOutAsync([hurt.Id], P("Out3"), "", false);
    Check("a damaged file isn't handed out, and stays", r is { Done: 0, Problems.Count: 1 } && File.Exists(hurt.Path) && Directory.GetFileSystemEntries(P("Out3")).Length == 0);
    r = await v.CheckAsync(); Check("put right from the second copy", r.Problems.Count == 1 && Inside(v, "exported.txt") == "beside" && v.Damaged.Count == 0, string.Join("|", r.Problems));
    v.SetSecondCopy(null); bytes = File.ReadAllBytes(hurt.Path); bytes[VaultFile.FirstSlot + 50] ^= 9; bytes[VaultFile.FirstSlot + VaultFile.SlotSize + 50] ^= 9; File.WriteAllBytes(hurt.Path, bytes);
    r = await v.CheckAsync(); Check("without one, it's said", v.Damaged.Count == 1 && r.Problems.Count == 1);

    var before = v.Entries.Count; var all = Names("vault");
    v.At = s => { if (s == "moved") throw new Vault.CrashedException(); };
    try { await v.MoveVaultAsync(P("drive3")); } catch (Vault.CrashedException) { }
    v = Make(); Check("moving cut off: still in the old place", v.Settings.Folder == P("vault") && await v.OpenAsync(Pin) is null && v.Entries.Count == before); await Quiet(v);
    Directory.Delete(P("drive3"), true); Directory.CreateDirectory(P("drive3", "stuff"));
    r = await v.MoveVaultAsync(P("drive3"));
    Check("moved, with the damaged one", r.Problems.Count == 0 && v.Settings.Folder == P("drive3", Vault.FolderName) && Names("drive3", Vault.FolderName).SequenceEqual(all) && v.Entries.Count == before && Directory.GetFiles(P("vault"), "*.grimlock").Length == 0, string.Join("|", r.Problems));
    v = Make(); Check("and opens there", await v.OpenAsync(Pin) is null && Inside(v, "one.txt") == "one"); await Quiet(v);
}

// Deleted long ago
await v.DeleteAsync([Find(v, "one.txt")!.Id]); await v.LockAsync(); now += TimeSpan.FromDays(29); await v.OpenAsync(Pin); await Quiet(v);
Check("29 days: still there", Find(v, "one.txt", true) is not null);
await v.LockAsync(); now += TimeSpan.FromDays(2); await v.OpenAsync(Pin); await Quiet(v);
Check("31 days: gone", Find(v, "one.txt", true) is null);
v.Dispose(); Check("closing Grim locks it", v.Now == Vault.Phase.Locked);

// Files' own rules leave the vault alone
{
    using var ops = new FileOps(P("ops"), bin, [], () => []);
    var folder = P("drive3", Vault.FolderName);
    Check("Files doesn't touch the vault", ops.Guarded(folder) is not null && ops.Guarded(Directory.GetFiles(folder, "*.grimlock")[0]) is not null && ops.Guarded(one) is null && FileKinds.SkipFile("a.grimlock", 0));
}

Directory.Delete(top, recursive: true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

static void Copy(string from, string to) { Directory.CreateDirectory(to); foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f))); }

/// Stands for the Recycle Bin.
sealed class TestBin(string folder) : IRecycleBin
{
    private readonly List<(string Was, string Now)> _all = [];
    public bool Closed;
    public string? WhyNot(string path, long size) => Closed ? "There is no Recycle Bin." : null;
    public string? Put(string path)
    {
        Directory.CreateDirectory(folder);
        var now = Path.Combine(folder, $"{_all.Count}");
        File.Move(path, now);
        _all.Add((path, now));
        return now;
    }
    public string? Find(string path) => _all.LastOrDefault(x => x.Was == path && File.Exists(x.Now)).Now;
    public void Restore(string token, string to) => File.Move(token, to);
}
