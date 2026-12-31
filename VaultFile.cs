using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Drop;

/// What the vault knows about a file. It's kept inside the locked file itself, so there is no list that could get lost.
public sealed record VaultMeta
{
    public long Seq { get; init; }                      // the higher one of the two copies counts
    public string Name { get; init; } = "";
    public string Folder { get; init; } = "";           // in the vault: "" or "Papers/2026"
    public string? From { get; init; }                  // the folder it was in on the PC
    public long Size { get; init; }
    public long Modified { get; init; }                 // UTC ticks
    public long Created { get; init; }
    public long Added { get; init; }                    // ms since 1970
    public string Hash { get; init; } = "";             // SHA-256 of the content
    public long? Deleted { get; init; }                 // ms since 1970: it's in the vault's own "Deleted"
    public bool Older { get; init; }                    // deleted because a changed version took its place
    public string? Zone { get; init; }                  // Windows' note that it came from the internet
}

/// One locked file (.grimlock). AES-256-GCM, in parts of 1 MB, so a long video can be played without unlocking all of it.
///   0      "GRIMVLT1", then 32 random bytes that make this file's own key out of the vault's
///   4096   its name and the rest (VaultMeta), locked
///   12288  the same again: a change is written over the older one, so a power cut in the middle leaves the other
///   20480  the content: parts of 1 MB, each followed by 16 bytes that prove nobody changed it
public static class VaultFile
{
    public const string Extension = ".grimlock";
    public const int PartSize = 1 << 20;
    public const int SlotSize = 8192, FirstSlot = 4096, Start = FirstSlot + 2 * SlotSize;
    private const int Tag = 16, Nonce = 12;
    private static readonly byte[] Magic = "GRIMVLT1"u8.ToArray();

    public static byte[] Derive(byte[] key, byte[] salt, string what) => HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, salt, Encoding.UTF8.GetBytes("grim vault " + what));

    /// The name of a locked file comes from its random bytes, so it says nothing.
    public static string IdOf(byte[] salt) => Convert.ToHexStringLower(salt.AsSpan(0, 16));

    private static long Parts(long size) => Math.Max(1, (size + PartSize - 1) / PartSize);
    public static long LengthFor(long size) => Start + size + Parts(size) * Tag;

    private static void PartNonce(Span<byte> nonce, long part, bool last)
    {
        nonce.Clear();
        BinaryPrimitives.WriteInt64BigEndian(nonce[4..], part);
        nonce[0] = last ? (byte)1 : (byte)0;            // a file that was cut short doesn't open
    }

    // MARK: Writing

    /// Locks everything `source` has into a new file, and waits until the drive has it. Gives back what the file is.
    public static VaultMeta Write(string path, byte[] master, byte[] salt, Stream source, VaultMeta about, Action<long>? progress, CancellationToken stop)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16);
        file.Write(Magic);
        file.Write(salt);
        file.Position = Start;
        using var aes = new AesGcm(Derive(master, salt, "content"), Tag);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] plain = new byte[PartSize], next = new byte[PartSize], locked = new byte[PartSize + Tag], nonce = new byte[Nonce];
        long size = 0;
        try
        {
            var got = source.ReadAtLeast(plain, PartSize, throwOnEndOfStream: false);
            for (long part = 0; ; part++)
            {
                stop.ThrowIfCancellationRequested();
                var after = got < PartSize ? 0 : source.ReadAtLeast(next, PartSize, throwOnEndOfStream: false);
                hash.AppendData(plain, 0, got);
                PartNonce(nonce, part, after == 0);
                aes.Encrypt(nonce, plain.AsSpan(0, got), locked.AsSpan(0, got), locked.AsSpan(got, Tag));
                file.Write(locked, 0, got + Tag);
                size += got;
                progress?.Invoke(got);
                if (after == 0) break;
                (plain, next, got) = (next, plain, after);
            }
        }
        finally { CryptographicOperations.ZeroMemory(plain); CryptographicOperations.ZeroMemory(next); }
        about = about with { Seq = 1, Size = size, Hash = Convert.ToBase64String(hash.GetHashAndReset()) };
        // Last, so a file that has these is complete.
        WriteSlot(file, master, salt, 0, about);
        WriteSlot(file, master, salt, 1, about);
        file.Flush(flushToDisk: true);
        return about;
    }

    private static void WriteSlot(FileStream file, byte[] master, byte[] salt, int slot, VaultMeta about)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(about);
        const int room = SlotSize - Nonce - Tag - 4;
        if (json.Length > room) json = JsonSerializer.SerializeToUtf8Bytes(about with { From = null, Zone = null });
        if (json.Length > room) throw new IOException("Its name and folder are too long for the vault.");
        var plain = new byte[SlotSize - Nonce - Tag];
        BinaryPrimitives.WriteInt32LittleEndian(plain, json.Length);
        json.CopyTo(plain, 4);
        var all = new byte[SlotSize];
        RandomNumberGenerator.Fill(all.AsSpan(0, Nonce));
        using var aes = new AesGcm(Derive(master, salt, "name"), Tag);
        aes.Encrypt(all.AsSpan(0, Nonce), plain, all.AsSpan(Nonce + Tag), all.AsSpan(Nonce, Tag), [(byte)slot]);
        file.Position = FirstSlot + slot * SlotSize;
        file.Write(all);
    }

    /// Changes the name, folder and so on. The newest of the two copies is never the one written over.
    public static VaultMeta Change(string path, byte[] master, Func<VaultMeta, VaultMeta> change)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        var salt = ReadSalt(file);
        var (now, slot) = ReadNewest(file, master, salt) ?? throw new InvalidDataException("This locked file is damaged.");
        var next = change(now) with { Seq = now.Seq + 1 };
        WriteSlot(file, master, salt, 1 - slot, next);
        file.Flush(flushToDisk: true);
        return next;
    }

    // MARK: Reading

    private static byte[] ReadSalt(Stream file)
    {
        file.Position = 0;
        var head = new byte[Magic.Length + 32];
        if (file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length || !head.AsSpan(0, Magic.Length).SequenceEqual(Magic)) throw new InvalidDataException("This locked file is damaged.");
        return head[Magic.Length..];
    }

    private static (VaultMeta About, int Slot)? ReadNewest(Stream file, byte[] master, byte[] salt)
    {
        (VaultMeta About, int Slot)? best = null;
        using var aes = new AesGcm(Derive(master, salt, "name"), Tag);
        for (var slot = 0; slot < 2; slot++)
        {
            var all = new byte[SlotSize];
            file.Position = FirstSlot + slot * SlotSize;
            if (file.ReadAtLeast(all, SlotSize, throwOnEndOfStream: false) < SlotSize) continue;
            var plain = new byte[SlotSize - Nonce - Tag];
            try
            {
                aes.Decrypt(all.AsSpan(0, Nonce), all.AsSpan(Nonce + Tag), all.AsSpan(Nonce, Tag), plain, [(byte)slot]);
                var about = JsonSerializer.Deserialize<VaultMeta>(plain.AsSpan(4, BinaryPrimitives.ReadInt32LittleEndian(plain)));
                if (about is not null && !(best?.About.Seq >= about.Seq)) best = (about, slot);
            }
            catch (CryptographicException) { }           // the one that was being written when the power went
        }
        return best;
    }

    /// What a locked file is. Throws InvalidDataException when it's damaged, or not of this vault.
    public static (string Id, VaultMeta About) Look(string path, byte[] master)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        var salt = ReadSalt(file);
        if (ReadNewest(file, master, salt) is not { } found || file.Length != LengthFor(found.About.Size)) throw new InvalidDataException("This locked file is damaged.");
        return (IdOf(salt), found.About);
    }

    /// Unlocks all of it into `to`. Throws InvalidDataException when even one byte isn't what it was.
    public static void Read(string path, byte[] master, Stream to, Action<long>? progress, CancellationToken stop)
    {
        using var from = new VaultStream(path, master);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[PartSize];
        try
        {
            for (int got; (got = from.Read(buffer, 0, buffer.Length)) > 0;)
            {
                stop.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, got);
                to.Write(buffer, 0, got);
                progress?.Invoke(got);
            }
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
        if (Convert.ToBase64String(hash.GetHashAndReset()) != from.About.Hash) throw new InvalidDataException("This locked file is damaged.");
    }

    /// Reads all of it back, to be sure it can be unlocked.
    public static void Verify(string path, byte[] master, Action<long>? progress, CancellationToken stop) => Read(path, master, Stream.Null, progress, stop);

    /// What is inside a locked file, from any place in it. Only reads.
    public sealed class VaultStream : Stream
    {
        private readonly FileStream _file;
        private readonly AesGcm _aes;
        private readonly byte[] _part = new byte[PartSize], _locked = new byte[PartSize + Tag];
        private long _at, _has = -1;
        private int _length;

        public VaultMeta About { get; }

        public VaultStream(string path, byte[] master)
        {
            _file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            try
            {
                var salt = ReadSalt(_file);
                About = ReadNewest(_file, master, salt)?.About ?? throw new InvalidDataException("This locked file is damaged.");
                if (_file.Length != LengthFor(About.Size)) throw new InvalidDataException("This locked file is damaged.");
                _aes = new AesGcm(Derive(master, salt, "content"), Tag);
                if (About.Size == 0) Load(0);            // also an empty file has its proof
            }
            catch { _file.Dispose(); throw; }
        }

        private void Load(long part)
        {
            if (_has == part) return;
            _has = -1;
            var last = part == Parts(About.Size) - 1;
            _length = last ? (int)(About.Size - part * PartSize) : PartSize;
            _file.Position = Start + part * (PartSize + Tag);
            _file.ReadExactly(_locked, 0, _length + Tag);
            Span<byte> nonce = stackalloc byte[Nonce];
            PartNonce(nonce, part, last);
            try { _aes.Decrypt(nonce, _locked.AsSpan(0, _length), _locked.AsSpan(_length, Tag), _part.AsSpan(0, _length)); }
            catch (CryptographicException ex) { throw new InvalidDataException("This locked file is damaged.", ex); }
            _has = part;
        }

        public override int Read(Span<byte> buffer)
        {
            if (_at >= About.Size || buffer.IsEmpty) return 0;
            Load(_at / PartSize);
            var from = (int)(_at % PartSize);
            var count = Math.Min(buffer.Length, _length - from);
            _part.AsSpan(from, count).CopyTo(buffer);
            _at += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => About.Size;
        public override long Position { get => _at; set => _at = Math.Max(0, value); }
        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _at + offset, _ => About.Size + offset };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _aes?.Dispose(); _file.Dispose(); CryptographicOperations.ZeroMemory(_part); }
            base.Dispose(disposing);
        }
    }
}
