using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using Windows.Networking.Sockets;

namespace Drop;

/// One encrypted connection to one device. Single reader; writes are serialized per record.
public sealed class DropLink : IDisposable
{
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly IDisposable _owner;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<(FrameKind Kind, WireHeader Header)>> _replies = new();
    private DropCipher? _cipher;
    private long _lastReceived = Environment.TickCount64;
    private int _disposed;

    public bool IsOutgoing { get; }
    /// Identity fingerprint of the other device, set by the handshake.
    public string? Fingerprint { get; private set; }

    /// What the other device said it understands; null for older versions (no list = unknown).
    public List<string>? PeerCaps { get; private set; }

    /// True when the other device understands `cap`, or didn't say (older version).
    public bool Supports(string cap) => PeerCaps is null || PeerCaps.Contains(cap);
    /// True only when the other device listed `cap` (new kinds an older version would reject).
    public bool Knows(string cap) => PeerCaps?.Contains(cap) == true;
    public bool IsClosed => Volatile.Read(ref _disposed) == 1;

    private DropLink(Stream input, Stream output, IDisposable owner, bool outgoing)
    {
        _input = input;
        _output = output;
        _owner = owner;
        IsOutgoing = outgoing;
    }

    public static DropLink FromTcp(TcpClient client)
    {
        var stream = client.GetStream();
        return new DropLink(stream, stream, client, outgoing: true);
    }

    public static DropLink FromSocket(StreamSocket socket) =>
        new(socket.InputStream.AsStreamForRead(Wire.ChunkSize),
            socket.OutputStream.AsStreamForWrite(Wire.ChunkSize),
            socket, outgoing: false);

    // MARK: Handshake

    public async Task<Handshake> HandshakeAsync(ECDiffieHellman identity, byte[] identityPublic, string name, CancellationToken ct)
    {
        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var hello = Wire.Frame(FrameKind.Hello, new WireHeader
        {
            Name = name,
            V = Wire.Version,
            E = Convert.ToBase64String(DropCrypto.PublicBytes(ephemeral)),
            S = Convert.ToBase64String(identityPublic),
            Caps = Wire.Capabilities,
        });

        WireHeader theirs;
        if (IsOutgoing)
        {
            await WriteRawAsync(hello, ct);
            theirs = await ReadHelloAsync(ct);
        }
        else
        {
            theirs = await ReadHelloAsync(ct);
            await WriteRawAsync(hello, ct);
        }

        if (string.IsNullOrWhiteSpace(theirs.Name)) throw new InvalidDataException("Bad hello.");
        if ((theirs.V ?? 1) < 2 || theirs.E is null || theirs.S is null) throw new DropOutdatedException(theirs.Name);

        var peerE = Convert.FromBase64String(theirs.E);
        var peerS = Convert.FromBase64String(theirs.S);
        var keys = DropCrypto.Derive(IsOutgoing, ephemeral, identity, peerE, peerS);
        _cipher = new DropCipher(keys.Send, keys.Receive);
        Interlocked.Exchange(ref _lastReceived, Environment.TickCount64);
        Fingerprint = DropCrypto.Fingerprint(peerS);
        PeerCaps = theirs.Caps;
        return new Handshake(theirs.Name, Fingerprint, keys.Code);
    }

    private async Task<WireHeader> ReadHelloAsync(CancellationToken ct)
    {
        var head = new byte[5];
        await _input.ReadExactlyAsync(head, ct);
        var length = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(1));
        if (head[0] != (byte)FrameKind.Hello || length == 0 || length > Wire.MaxHeader) throw new InvalidDataException("Bad hello.");
        var json = new byte[length];
        await _input.ReadExactlyAsync(json, ct);
        return Wire.ParseHeader(json);
    }

    private async Task WriteRawAsync(byte[] bytes, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await _output.WriteAsync(bytes, ct);
            await _output.FlushAsync(ct);
        }
        finally { _writeLock.Release(); }
    }

    // MARK: Encrypted records

    private async Task SendRecordAsync(byte[] plaintext)
    {
        await _writeLock.WaitAsync();
        try
        {
            var cipher = _cipher ?? throw new IOException("Not connected.");
            await _output.WriteAsync(cipher.Seal(plaintext));      // seal + write under one lock: nonces stay in order
            await _output.FlushAsync();
        }
        finally { _writeLock.Release(); }
    }

    public Task SendAsync(FrameKind kind, WireHeader? header = null) => SendRecordAsync(Wire.Message(kind, header));

    public Task SendDataAsync(ReadOnlyMemory<byte> bytes)
    {
        var plaintext = new byte[1 + bytes.Length];
        plaintext[0] = (byte)FrameKind.Data;
        bytes.Span.CopyTo(plaintext.AsSpan(1));
        return SendRecordAsync(plaintext);
    }

    public async Task<DropMessage> ReadMessageAsync(CancellationToken ct = default)
    {
        var lengthBytes = new byte[4];
        await _input.ReadExactlyAsync(lengthBytes, ct);
        var length = BinaryPrimitives.ReadUInt32BigEndian(lengthBytes);
        if (length < 17 || length > Wire.MaxRecord) throw new InvalidDataException("Bad record.");
        var body = new byte[length];
        await _input.ReadExactlyAsync(body, ct);

        var cipher = _cipher ?? throw new IOException("Not connected.");
        byte[] plaintext;
        try { plaintext = cipher.Open(body); }
        catch (CryptographicException) { throw new DropTamperedException(); }
        Interlocked.Exchange(ref _lastReceived, Environment.TickCount64);

        var kind = (FrameKind)plaintext[0];
        return kind is FrameKind.Data or FrameKind.Audio
            ? new DropMessage(kind, new WireHeader(), plaintext.AsMemory(1))
            : new DropMessage(kind, Wire.ParseHeader(plaintext.AsSpan(1)), default);
    }

    // MARK: Replies (ready/reject to an offer, done/failed to an end)

    /// Register before sending the message the reply answers.
    public Task<(FrameKind Kind, WireHeader Header)> ExpectReply(string id)
    {
        var reply = new TaskCompletionSource<(FrameKind Kind, WireHeader Header)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _replies[id] = reply;
        if (IsClosed) reply.TrySetException(new IOException("Connection closed."));
        return reply.Task;
    }

    public void Deliver(string id, FrameKind kind, WireHeader header)
    {
        if (_replies.TryRemove(id, out var reply)) reply.TrySetResult((kind, header));
    }

    /// True while the phone streams audio to this PC over Bluetooth: Wi-Fi bursts every few
    /// seconds make the shared radio drop audio, so pings slow down.
    public volatile bool Quiet;

    /// Pings every 5 s (15 s when quiet); drops the connection after 45 s without hearing anything.
    public async Task HeartbeatAsync()
    {
        while (!IsClosed)
        {
            await Task.Delay(TimeSpan.FromSeconds(Quiet ? 15 : 5));
            if (IsClosed) return;
            if (Environment.TickCount64 - Interlocked.Read(ref _lastReceived) > 45_000)
            {
                Dispose();
                return;
            }
            try { await SendAsync(FrameKind.Ping); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        foreach (var id in _replies.Keys)
            if (_replies.TryRemove(id, out var reply)) reply.TrySetException(new IOException("Connection closed."));
        try { _input.Dispose(); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        try { _output.Dispose(); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        try { _owner.Dispose(); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }
}
