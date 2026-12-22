// Drop protocol v2: the Windows code against protocol-vectors.json (the iPhone side runs the same file in alsh3la/WZ).
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Drop;

var root = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "protocol-vectors.json"))).RootElement;
int passed = 0, failed = 0;

void Check(string what, bool ok, string? detail = null)
{
    if (ok) { passed++; return; }
    failed++;
    Console.WriteLine($"FAILED  {what}{(detail is null ? "" : $"\n        {detail}")}");
}
void Same(string what, string expected, string actual) => Check(what, expected == actual, $"expected {expected}\n        got      {actual}");
string Text(JsonElement e, params string[] path) { foreach (var p in path) e = e.GetProperty(p); return e.GetString()!; }
string Hex(byte[] b) => Convert.ToHexStringLower(b);
byte[] Bytes(string hex) => Convert.FromHexString(hex);

// Constants
Check("version", root.GetProperty("version").GetInt32() == Wire.Version);
Same("service type", Text(root, "serviceType"), Wire.ServiceType);
var limits = root.GetProperty("limits");
Check("chunk size", limits.GetProperty("chunk").GetInt32() == Wire.ChunkSize);
Check("largest hello", limits.GetProperty("maxHeader").GetInt32() == Wire.MaxHeader);
Check("largest record", limits.GetProperty("maxRecord").GetInt32() == Wire.MaxRecord);

var kinds = root.GetProperty("kinds").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetByte());
foreach (var (name, number) in kinds) Same($"kind {number}", name, ((FrameKind)number).ToString().ToLowerInvariant());
Check("kinds: no extra ones", Enum.GetValues<FrameKind>().Length == kinds.Count);

// Handshake: both sides derive the same keys and pairing code
foreach (var h in root.GetProperty("handshakes").EnumerateArray())
{
    var name = "handshake " + Text(h, "name");
    ECDiffieHellman Key(string side)
    {
        var pub = Bytes(Text(h, "public", side));
        return ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = Bytes(Text(h, "private", side)),
            Q = new ECPoint { X = pub[1..33], Y = pub[33..65] },
        });
    }
    using ECDiffieHellman ie = Key("i.e"), @is = Key("i.s"), re = Key("r.e"), rs = Key("r.s");
    Same($"{name}: public key bytes", Text(h, "public", "i.s"), Hex(DropCrypto.PublicBytes(@is)));
    Same($"{name}: fingerprint of the dialing side", Text(h, "fingerprint", "i"), DropCrypto.Fingerprint(DropCrypto.PublicBytes(@is)));
    Same($"{name}: fingerprint of the answering side", Text(h, "fingerprint", "r"), DropCrypto.Fingerprint(DropCrypto.PublicBytes(rs)));

    var i = DropCrypto.Derive(true, ie, @is, DropCrypto.PublicBytes(re), DropCrypto.PublicBytes(rs));
    Same($"{name}: dialing side, send key", Text(h, "i2r"), Hex(i.Send));
    Same($"{name}: dialing side, receive key", Text(h, "r2i"), Hex(i.Receive));
    Same($"{name}: dialing side, code", Text(h, "code"), i.Code);

    var r = DropCrypto.Derive(false, re, rs, DropCrypto.PublicBytes(ie), DropCrypto.PublicBytes(@is));
    Same($"{name}: answering side, send key", Text(h, "r2i"), Hex(r.Send));
    Same($"{name}: answering side, receive key", Text(h, "i2r"), Hex(r.Receive));
    Same($"{name}: answering side, code", Text(h, "code"), r.Code);
}

// Records: exact bytes, in counter order, both directions
var records = root.GetProperty("records");
var key = Bytes(Text(records, "key"));
{
    var sender = new DropCipher(key, key);
    var receiver = new DropCipher(key, key);
    foreach (var step in records.GetProperty("steps").EnumerateArray())
    {
        var name = "record: " + Text(step, "name");
        var plaintext = Bytes(Text(step, "plaintext"));
        var repeat = step.GetProperty("repeat").GetInt32();
        var sealedRecord = Array.Empty<byte>();
        for (var n = 0; n < repeat; n++)
        {
            sealedRecord = sender.Seal(plaintext);
            if (n < repeat - 1) receiver.Open(sealedRecord[4..]);
        }
        Same(name + ", sealed", Text(step, "record"), Hex(sealedRecord));
        try { Same(name + ", opened", Hex(plaintext), Hex(receiver.Open(Bytes(Text(step, "record"))[4..]))); }
        catch (Exception ex) { Check(name + ", opened", false, ex.Message); }
    }
}

// Damaged, repeated and too short records are refused
{
    var body = Bytes(Text(records.GetProperty("steps")[0], "record"))[4..];
    bool Refused(Action open) { try { open(); return false; } catch (Exception ex) when (ex is CryptographicException or InvalidDataException) { return true; } }
    foreach (var at in new[] { 0, body.Length - 1 })
    {
        var damaged = body.ToArray();
        damaged[at] ^= 1;
        Check($"a record with byte {at} changed is refused", Refused(() => new DropCipher(key, key).Open(damaged)));
    }
    var once = new DropCipher(key, key);
    once.Open(body);
    Check("the same record sent twice is refused", Refused(() => once.Open(body)));
    Check("a record that's too short is refused", Refused(() => new DropCipher(key, key).Open(new byte[16])));
}

// Messages: every field survives decode → encode under the same name
bool Contains(JsonElement all, JsonElement part) => part.ValueKind switch
{
    JsonValueKind.Object => all.ValueKind == JsonValueKind.Object
        && part.EnumerateObject().All(p => all.TryGetProperty(p.Name, out var v) && Contains(v, p.Value)),
    JsonValueKind.Array => all.ValueKind == JsonValueKind.Array && all.GetArrayLength() == part.GetArrayLength()
        && all.EnumerateArray().Zip(part.EnumerateArray()).All(x => Contains(x.First, x.Second)),
    JsonValueKind.Number => all.ValueKind == JsonValueKind.Number && all.GetDouble() == part.GetDouble(),
    JsonValueKind.String => all.ValueKind == JsonValueKind.String && all.GetString() == part.GetString(),
    _ => all.ValueKind == part.ValueKind,
};
foreach (var m in root.GetProperty("messages").EnumerateArray())
{
    var kind = Text(m, "kind");
    var header = m.GetProperty("header");
    try
    {
        var message = Wire.Message((FrameKind)kinds[kind], Wire.ParseHeader(Encoding.UTF8.GetBytes(header.GetRawText())));
        Check($"message {kind}: kind byte", message[0] == kinds[kind]);
        var again = JsonDocument.Parse(message.AsMemory(1)).RootElement;
        Check($"message {kind}: fields", Contains(again, header), $"expected {header.GetRawText().ReplaceLineEndings("")}\n        got      {again.GetRawText()}");
    }
    catch (Exception ex) { Check($"message {kind}", false, ex.Message); }
}
{
    var frame = Wire.Frame(FrameKind.Hello, new WireHeader { Name = "RS", V = 2 });
    Check("hello frame: [1][length, big-endian][JSON]",
        frame[0] == 1 && (frame[1] << 24 | frame[2] << 16 | frame[3] << 8 | frame[4]) == frame.Length - 5
        && JsonDocument.Parse(frame.AsMemory(5)).RootElement.GetProperty("name").GetString() == "RS");
    Check("an empty message has an empty header", Wire.ParseHeader([]).Id is null);
}

// Which side dials
var order = root.GetProperty("nameOrder").EnumerateArray().Select(e => e.GetString()!).ToList();
for (var a = 0; a < order.Count; a++)
    for (var b = 0; b < order.Count; b++)
        Check($"“{order[a]}” before “{order[b]}”", Wire.Precedes(order[a], order[b]) == a < b);

Console.WriteLine($"Protocol: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

namespace Drop
{
    /// The app's log writes to the Windows profile; the tests don't need it.
    static class Log { public static void Quiet(Exception ex) { } }
}
