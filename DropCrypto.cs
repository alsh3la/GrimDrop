using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Drop;

// Key schedule, identical to DropCrypto in DropSession.swift:
//   ee = SHA256(ECDH(e_i, e_r))   es = SHA256(ECDH(s_i, e_r))   se = SHA256(ECDH(e_i, s_r))
//   salt = SHA256("grimdrop2" ‖ E_i ‖ S_i ‖ E_r ‖ S_r)        (i = dialing side, r = answering side)
//   okm  = HKDF-SHA256(ee ‖ es ‖ se, salt, "grimdrop2 keys", 68)
//   key i→r = okm[0..32], key r→i = okm[32..64], code = BE u32(okm[64..68]) % 1 000 000
// Public keys travel as X9.63 uncompressed points (65 bytes).

public sealed record Handshake(string PeerName, string Fingerprint, string Code);

public static class DropCrypto
{
    private static readonly ECCurve Curve = ECCurve.NamedCurves.nistP256;

    public static byte[] PublicBytes(ECDiffieHellman key)
    {
        var q = key.ExportParameters(false).Q;
        return [0x04, .. q.X!, .. q.Y!];
    }

    public static ECDiffieHellman ImportPublic(byte[] x963)
    {
        if (x963.Length != 65 || x963[0] != 0x04) throw new InvalidDataException("Bad public key.");
        return ECDiffieHellman.Create(new ECParameters
        {
            Curve = Curve,
            Q = new ECPoint { X = x963[1..33], Y = x963[33..65] },
        });
    }

    private static byte[] Dh(ECDiffieHellman mine, ECDiffieHellman theirs) =>
        mine.DeriveKeyFromHash(theirs.PublicKey, HashAlgorithmName.SHA256);

    public static (byte[] Send, byte[] Receive, string Code) Derive(
        bool outgoing, ECDiffieHellman myE, ECDiffieHellman myS, byte[] peerE, byte[] peerS)
    {
        using var pe = ImportPublic(peerE);
        using var ps = ImportPublic(peerS);

        var ee = Dh(myE, pe);
        byte[] es, se, mySPublic;
        lock (myS)                                   // the identity key is shared by concurrent handshakes
        {
            es = outgoing ? Dh(myS, pe) : Dh(myE, ps);
            se = outgoing ? Dh(myE, ps) : Dh(myS, pe);
            mySPublic = PublicBytes(myS);
        }

        var mine = Concat(PublicBytes(myE), mySPublic);
        var theirs = Concat(peerE, peerS);
        var salt = SHA256.HashData(Concat("grimdrop2"u8.ToArray(), outgoing ? mine : theirs, outgoing ? theirs : mine));
        var okm = HKDF.DeriveKey(HashAlgorithmName.SHA256, Concat(ee, es, se), 68, salt, "grimdrop2 keys"u8.ToArray());

        var i2r = okm[..32];
        var r2i = okm[32..64];
        var digits = (BinaryPrimitives.ReadUInt32BigEndian(okm.AsSpan(64, 4)) % 1_000_000).ToString("D6");
        var code = $"{digits[..3]} {digits[3..]}";
        return outgoing ? (i2r, r2i, code) : (r2i, i2r, code);
    }

    public static string Fingerprint(byte[] publicKey) =>
        Convert.ToHexStringLower(SHA256.HashData(publicKey).AsSpan(0, 16));

    /// This PC's identity key, created once and protected with DPAPI for the current user.
    public static ECDiffieHellman LoadIdentity(string path)
    {
        try
        {
            var pkcs8 = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            var existing = ECDiffieHellman.Create();
            existing.ImportPkcs8PrivateKey(pkcs8, out _);
            return existing;
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }

        var key = ECDiffieHellman.Create(Curve);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, ProtectedData.Protect(key.ExportPkcs8PrivateKey(), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        return key;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }
        return result;
    }
}

/// AES-256-GCM per direction. Nonce = 4 zero bytes ‖ counter u64 BE. Callers serialize access.
public sealed class DropCipher(byte[] sendKey, byte[] receiveKey)
{
    private readonly AesGcm _send = new(sendKey, 16);
    private readonly AesGcm _receive = new(receiveKey, 16);
    private ulong _sendCounter;
    private ulong _receiveCounter;

    private static byte[] Nonce(ulong counter)
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), counter);
        return nonce;
    }

    /// [length u32][ciphertext][tag 16]
    public byte[] Seal(ReadOnlySpan<byte> plaintext)
    {
        var record = new byte[4 + plaintext.Length + 16];
        BinaryPrimitives.WriteUInt32BigEndian(record, (uint)(plaintext.Length + 16));
        _send.Encrypt(Nonce(_sendCounter++), plaintext,
                      record.AsSpan(4, plaintext.Length), record.AsSpan(4 + plaintext.Length, 16));
        return record;
    }

    public byte[] Open(byte[] body)
    {
        if (body.Length < 17) throw new InvalidDataException("Bad record.");
        var plaintext = new byte[body.Length - 16];
        _receive.Decrypt(Nonce(_receiveCounter), body.AsSpan(0, plaintext.Length), body.AsSpan(plaintext.Length), plaintext);
        _receiveCounter++;
        return plaintext;
    }
}
