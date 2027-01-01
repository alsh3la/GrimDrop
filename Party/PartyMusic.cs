using Concentus;
using Concentus.Enums;
using NAudio.Wave;

namespace Drop;

/// Sound as a party wants it: Opus, 16 kHz, one channel, 40 ms at a time, 40 kbit/s. That is what the PlayStation App sends too,
/// so a party never sounds better than this. It's made once and sent to everyone, which keeps it light on an old PC.
public sealed class PartyEncoder
{
    public const int Rate = 16000, Samples = Rate * 40 / 1000;
    private readonly IOpusEncoder _opus;
    private readonly short[] _frame = new short[Samples];
    private readonly byte[] _packet = new byte[1275];
    private int _have;

    public PartyEncoder()
    {
        _opus = OpusCodecFactory.CreateEncoder(Rate, 1, OpusApplication.OPUS_APPLICATION_AUDIO);
        _opus.Bitrate = 40000;
        _opus.Complexity = 5;
        _opus.UseInbandFEC = true;
        _opus.PacketLossPercent = 5;
    }

    /// 16-bit samples in, whole packets out.
    public void Add(ReadOnlySpan<byte> pcm, Action<byte[]> packet)
    {
        for (var i = 0; i + 1 < pcm.Length; i += 2)
        {
            _frame[_have++] = (short)(pcm[i] | pcm[i + 1] << 8);
            if (_have < Samples) continue;
            _have = 0;
            var n = _opus.Encode(_frame, Samples, _packet, _packet.Length);
            if (n > 0) packet(_packet[..n]);
        }
    }
}

/// Where the music for the party comes from.
public interface IPartyMusic : IDisposable
{
    /// One packet, ready to send.
    event Action<byte[]>? Packet;
    /// When this PC was too busy to pass the music on in time, in the last ten minutes.
    int Gaps => 0;
}

/// Listens to the bot's cable. Only ever to that: with the cable gone it stops, and never takes a real microphone instead.
public sealed class PartyCable : IPartyMusic
{
    private readonly WaveInEvent _in;
    private readonly PartyEncoder _encoder = new();
    private const int Spare = 8;                             // 40 ms each: how long Windows may leave Grim waiting without a hole in the music
    private readonly Queue<DateTime> _gaps = new();
    private long _last;
    public event Action<byte[]>? Packet;
    /// The cable was taken away.
    public event Action? Lost;
    public string Name { get; }

    /// The other end of the cable the bot plays into: "CABLE-A Input" → "CABLE-A Output".
    public static string EndOf(string output)
    {
        var i = output.LastIndexOf(" Input", StringComparison.OrdinalIgnoreCase);
        return i < 0 ? "" : output[..i] + " Output";
    }

    /// Which of these is that end. Windows cuts the names off at 31 letters.
    public static int Find(string end, IReadOnlyList<string> names)
    {
        if (end.Length == 0) return -1;
        for (var i = 0; i < names.Count; i++)
            if (names[i].StartsWith(end, StringComparison.OrdinalIgnoreCase) && (names[i].Length == end.Length || names[i][end.Length] == ' ')) return i;
        return -1;
    }

    /// `output`: audio_output in the bot's config.json.
    public PartyCable(string output)
    {
        Name = EndOf(output);
        if (Name.Length == 0) throw new PartyException($"The bot plays into “{output}”, which isn't a virtual cable. Set audio_output in config.json to your cable, such as CABLE Input.");
        var names = Enumerable.Range(0, WaveInEvent.DeviceCount).Select(i => WaveInEvent.GetCapabilities(i).ProductName).ToList();
        var at = Find(Name, names);
        if (at < 0) throw new PartyException($"“{Name}” isn't on this PC. Install VB-CABLE and restart.");
        _in = new WaveInEvent { DeviceNumber = at, WaveFormat = new WaveFormat(PartyEncoder.Rate, 16, 1), BufferMilliseconds = 40, NumberOfBuffers = Spare };
        _in.DataAvailable += (_, e) =>
        {
            var now = Environment.TickCount64;
            if (_last == 0) Thread.CurrentThread.Priority = ThreadPriority.Highest;          // a game comes second; this takes next to nothing
            else if (now - _last > 40 * Spare) lock (_gaps) _gaps.Enqueue(DateTime.UtcNow);
            _last = now;
            if (Packet is not null) _encoder.Add(e.Buffer.AsSpan(0, e.BytesRecorded), p => Packet?.Invoke(p));
        };
        _in.RecordingStopped += (_, e) => { if (e.Exception is { } ex) { Log.Quiet(ex); Lost?.Invoke(); } };
        try { _in.StartRecording(); }
        catch (NAudio.MmException ex) { Log.Quiet(ex); _in.Dispose(); throw new PartyException($"Windows doesn't let Grim listen to “{Name}”. Allow microphones for desktop apps in Windows' privacy settings."); }
    }

    public int Gaps
    {
        get
        {
            lock (_gaps)
            {
                while (_gaps.TryPeek(out var t) && DateTime.UtcNow - t > TimeSpan.FromMinutes(10)) _gaps.Dequeue();
                return _gaps.Count;
            }
        }
    }

    public void Dispose()
    {
        Lost = null;
        Packet = null;
        try { _in.StopRecording(); } catch (Exception ex) { Log.Quiet(ex); }
        _in.Dispose();
    }
}
