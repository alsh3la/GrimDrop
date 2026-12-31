using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Drop;

// Wire protocol v2, identical to DropSession.swift.
//   1. Plaintext hello, both ways: [1][length u32 BE][JSON {name, v:2, e, s}]
//   2. Encrypted records: [length u32 BE][AES-256-GCM ciphertext][tag 16]
//      record plaintext = [kind u8][JSON]  or  [5][raw file bytes]
//   accept/decline → offer → ready/reject → data… → end{sha} → done/failed; ping every 5 s.
//   clip{id, text, ts} → done: clipboard text.
//   power{id, name} → done/failed (paired + allowed only); info{name, macs, bcast}: sent by the PC on connect.
//   stats{id} → done{id, stats}; shot{id} → done{id, name} then the JPEG as a normal file; alert{name, text}: PC → device.
//   boost{id, name: boost|reopen} → done{id, text}: Game Boost from a paired device.
//   list{id, name: path} → done{id, path, entries}; fetch{id, name: path} → done{id} + the file: browsing the PC's files.
//   status{phone}: iPhone → PC (on connect, every minute, battery changes). search{id, name: query} → done{id, entries}.

public enum FrameKind : byte
{
    Hello = 1, Accept = 2, Decline = 3,
    Offer = 4, Data = 5, End = 6,
    Ready = 7, Reject = 8, Done = 9, Failed = 10,
    Ping = 11,
    Clip = 12,          // {id, text, ts} → done
    Power = 13,         // {id, name: shutdown|restart|sleep|lock|cancel} → done / failed{reason}. Paired devices only.
    Info = 14,          // PC → phone after connecting: {name, macs, bcast} for Wake-on-LAN.
    Stats = 15,         // {id} → done{id, stats}. Paired devices only.
    Shot = 16,          // {id} → done{id, name}, then the screenshot as a file. Paired + allowed only.
    Alert = 17,         // PC → paired devices: {name: title, text: body}. No reply.
    List = 19,          // {id, name: folder path, "" = the allowed places} → done{id, path, entries, text?} / failed.
    Fetch = 20,         // {id, name: path} → done{id}, then the file (folders zipped) as a normal transfer.
    Boost = 18,         // {id, name: boost|reopen} → done{id, text: result} / failed. Paired + Power control only.
    Status = 21,        // phone → PC: {phone}. No reply. Sent only to devices that list "status".
    Search = 22,        // PC → phone: {id, name: query} → done{id, entries (p = path)}. Only to devices that list "search".
    Mic = 23,           // phone → PC: {id, name: start|stop, rate} → done / failed{reason}. Paired devices only (PhoneMic.cs).
    Audio = 24,         // phone → PC: [24][48 kHz mono 16-bit LE PCM, 20 ms]. No reply.
    Countdowns = 25,    // {id, name: push, text: list} → done; phone → PC also {id, name: pull, size: part} → done{text, size: parts}. Paired only.
    Remote = 26,        // phone → PC: {id, name: state|on|off} → done{id, text: RemoteRules.ForPhone} / failed{reason}. Paired + allowed only.
}

public sealed class WireHeader
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("size")] public long? Size { get; set; }
    [JsonPropertyName("v")] public int? V { get; set; }
    [JsonPropertyName("e")] public string? E { get; set; }
    [JsonPropertyName("s")] public string? S { get; set; }
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("sha")] public string? Sha { get; set; }
    [JsonPropertyName("reason")] public string? Reason { get; set; }
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("ts")] public long? Ts { get; set; }      // ms since 1970
    [JsonPropertyName("macs")] public List<string>? Macs { get; set; }  // "AA:BB:CC:DD:EE:FF"
    [JsonPropertyName("bcast")] public string? Bcast { get; set; }      // subnet broadcast, e.g. 192.168.1.255
    [JsonPropertyName("stats")] public PcStats? Stats { get; set; }
    [JsonPropertyName("path")] public string? Path { get; set; }               // list reply: the folder shown
    [JsonPropertyName("entries")] public List<FsEntry>? Entries { get; set; }  // list reply
    [JsonPropertyName("caps")] public List<string>? Caps { get; set; }         // hello: what this device understands
    [JsonPropertyName("phone")] public PhoneStatus? Phone { get; set; }        // status
    [JsonPropertyName("rate")] public int? Rate { get; set; }                  // mic: sample rate of the audio records
}

/// An iPhone's status (battery, storage…), as Grim on iPhone sends it.
public sealed class PhoneStatus
{
    [JsonPropertyName("model")] public string? Model { get; set; }
    [JsonPropertyName("os")] public string? Os { get; set; }
    [JsonPropertyName("app")] public string? App { get; set; }
    [JsonPropertyName("battery")] public double? Battery { get; set; }
    [JsonPropertyName("charging")] public bool? Charging { get; set; }
    [JsonPropertyName("lowPower")] public bool? LowPower { get; set; }
    [JsonPropertyName("thermal")] public string? Thermal { get; set; }
    [JsonPropertyName("storageFree")] public long? StorageFree { get; set; }
    [JsonPropertyName("storageTotal")] public long? StorageTotal { get; set; }
    [JsonPropertyName("library")] public long? Library { get; set; }
    [JsonPropertyName("uptime")] public double? Uptime { get; set; }
    [JsonPropertyName("call")] public string? Call { get; set; }               // "ringing" / "active" (Grim kept in the background)
    [JsonPropertyName("seen")] public DateTime Seen { get; set; }              // set by the PC when it arrives
}

public readonly record struct DropMessage(FrameKind Kind, WireHeader Header, ReadOnlyMemory<byte> Data);

public static class Wire
{
    public const string ServiceType = "_grimdrop._tcp";
    public const int Version = 2;

    /// Message kinds this PC understands, sent in hello. A device without `caps` is an older Grim/Drop:
    /// requests to it are still tried. Phones and Macs list what they understand (clip, info, alert).
    public static readonly List<string> Capabilities = ["clip", "power", "stats", "shot", "boost", "list", "fetch", "status", "mic", "countdowns", "remote"];
    public const int ChunkSize = 256 * 1024;
    public const int MaxHeader = 64 * 1024;
    public const int MaxRecord = ChunkSize + 64 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// Plaintext frame, used only for hello.
    public static byte[] Frame(FrameKind kind, WireHeader header)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(header, Json);
        var frame = new byte[5 + json.Length];
        frame[0] = (byte)kind;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1), (uint)json.Length);
        json.CopyTo(frame, 5);
        return frame;
    }

    /// Record plaintext for a control message.
    public static byte[] Message(FrameKind kind, WireHeader? header = null)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(header ?? new WireHeader(), Json);
        var message = new byte[1 + json.Length];
        message[0] = (byte)kind;
        json.CopyTo(message, 1);
        return message;
    }

    public static WireHeader ParseHeader(ReadOnlySpan<byte> json) =>
        json.IsEmpty ? new WireHeader() : JsonSerializer.Deserialize<WireHeader>(json, Json) ?? new WireHeader();

    /// Byte-wise UTF-8 order, identical on every platform. The lower name dials.
    public static bool Precedes(string a, string b) =>
        Encoding.UTF8.GetBytes(a).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(b)) < 0;
}

public sealed class DropDeclinedException(string peer) : Exception($"{peer} declined.");
public sealed class DropOutdatedException(string peer) : Exception($"{peer} runs an older Drop. Update it on both devices.");
public sealed class DropTamperedException() : Exception("Couldn't verify data from the other device, so the connection was closed.");
public sealed class DropRejectedException(string reason) : Exception(reason);
