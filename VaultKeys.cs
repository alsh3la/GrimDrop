using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Drop;

/// The vault's one key, and the three ways to it. The key itself is random and never saved as it is, only locked:
///   • with the recovery code, in the vault's own folder (grim-vault.json, twice): opens it on any PC
///   • with the PIN, on this PC only (vault-pc.json, which Windows also locks to this Windows account): so a copy of the folder can't be opened by trying PINs
///   • with Windows Hello, the same way
public static class VaultKeys
{
    /// A key locked with another one.
    public sealed record Wrapped(byte[] Salt, byte[] Nonce, byte[] Tag, byte[] Data);

    /// grim-vault.json in the vault's folder.
    public sealed record Door(string Format, int Version, string Id, long Made, Wrapped Recovery)
    {
        public const string FormatName = "grim-vault";
    }

    /// What this PC has. `Rounds`: how much work each try of a PIN is. Tries that were wrong count on after a restart.
    public sealed record Here
    {
        public Door? Door { get; init; }                // a spare, should the ones in the folder get lost
        public Wrapped? Pin { get; init; }
        public int Rounds { get; init; }
        public Wrapped? Hello { get; init; }
        public byte[]? Challenge { get; init; }
        public int Wrong { get; init; }
        public long WaitUntil { get; init; }            // ms since 1970
        public bool CodeSaved { get; init; }            // the user showed that they have the recovery code
    }

    public const int LeastPin = 6, MostPin = 128, PinRounds = 600_000;

    public static Wrapped Wrap(byte[] key, byte[] with, byte[] salt, string id)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(12), tag = new byte[16], data = new byte[key.Length];
        using var aes = new AesGcm(with, 16);
        aes.Encrypt(nonce, key, data, tag, Encoding.UTF8.GetBytes(id));
        return new(salt, nonce, tag, data);
    }

    /// The key, or null when this isn't what it was locked with.
    public static byte[]? Unwrap(Wrapped w, byte[] with, string id)
    {
        var key = new byte[w.Data.Length];
        try
        {
            using var aes = new AesGcm(with, 16);
            aes.Decrypt(w.Nonce, w.Data, w.Tag, key, Encoding.UTF8.GetBytes(id));
            return key;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException) { return null; }
    }

    // MARK: PIN

    public static string? PinProblem(string pin) =>
        pin.Length < LeastPin ? $"Use at least {LeastPin} numbers or letters." : pin.Length > MostPin ? "That is too long."
        : pin.Distinct().Count() == 1 || "01234567890".Contains(pin) || "09876543210".Contains(pin) ? "That one is guessed first. Choose another." : null;

    private static byte[] FromPin(string pin, byte[] salt, int rounds) =>
        Rfc2898DeriveBytes.Pbkdf2(pin.Normalize(NormalizationForm.FormKC), salt, rounds, HashAlgorithmName.SHA512, 32);

    public static Here WithPin(Here here, byte[] key, string pin, string id, int rounds = PinRounds)
    {
        var salt = RandomNumberGenerator.GetBytes(32);
        return here with { Pin = Wrap(key, FromPin(pin, salt, rounds), salt, id), Rounds = rounds, Wrong = 0, WaitUntil = 0 };
    }

    public static byte[]? OpenPin(Here here, string pin, string id) => here.Pin is { } w ? Unwrap(w, FromPin(pin, w.Salt, here.Rounds), id) : null;

    /// How long to wait after this many wrong tries: nothing for the first four, then 30 seconds, doubling up to an hour. Nothing is ever erased.
    public static TimeSpan WaitAfter(int wrong) => wrong < 5 ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(3600, 30 * Math.Pow(2, Math.Min(10, wrong - 5))));

    // MARK: Recovery code

    // No I, L, O or U, which look like something else.
    private const string Letters = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// 24 random letters and one that shows a typing mistake: "7KQ2M-…", in five groups. 120 bits, so it can't be guessed.
    public static string NewCode()
    {
        var code = RandomNumberGenerator.GetString(Letters, 24);
        code += Check(code);
        return string.Join('-', code.Chunk(5).Select(c => new string(c)));
    }

    private static char Check(string code) => Letters[SHA256.HashData(Encoding.ASCII.GetBytes("grim" + code))[0] % 32];

    /// The code as typed, tidied up; null when it can't be one.
    public static string? ReadCode(string typed)
    {
        var code = new string(typed.ToUpperInvariant().Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '–' or '_')).Select(c => c switch { 'O' => '0', 'I' or 'L' => '1', _ => c }).ToArray());
        return code.Length == 25 && code.All(Letters.Contains) && Check(code[..24]) == code[24] ? code : null;
    }

    public static Wrapped WrapCode(byte[] key, string code, string id)
    {
        var salt = RandomNumberGenerator.GetBytes(32);
        return Wrap(key, VaultFile.Derive(Encoding.ASCII.GetBytes(ReadCode(code)!), salt, "recovery"), salt, id);
    }

    public static byte[]? OpenCode(Door door, string code) =>
        ReadCode(code) is { } clean ? Unwrap(door.Recovery, VaultFile.Derive(Encoding.ASCII.GetBytes(clean), door.Recovery.Salt, "recovery"), door.Id) : null;

    // MARK: The door file

    public const string DoorFile = "grim-vault.json", DoorSpare = "grim-vault-spare.json";

    public static Door? ReadDoor(string folder)
    {
        foreach (var name in new[] { DoorFile, DoorSpare })
            try
            {
                var path = Path.Combine(folder, name);
                if (File.Exists(path) && JsonSerializer.Deserialize<Door>(File.ReadAllText(path)) is { Format: Door.FormatName, Id.Length: > 0, Recovery: { Data.Length: 32, Salt: not null, Nonce: not null, Tag: not null } } door) return door;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { Log.Quiet(ex); }
        return null;
    }

    /// One after the other, each complete before it replaces the old one, so there is always one that works.
    public static void WriteDoor(string folder, Door door)
    {
        foreach (var name in new[] { DoorSpare, DoorFile }) WriteSafely(Path.Combine(folder, name), JsonSerializer.SerializeToUtf8Bytes(door, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static void WriteSafely(string path, byte[] bytes)
    {
        using (var file = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(bytes);
            file.Flush(flushToDisk: true);
        }
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
