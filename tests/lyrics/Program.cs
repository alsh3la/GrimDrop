using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using Drop;

// With files as arguments: shows what Grim reads in them.
if (args.Length > 0)
{
    foreach (var a in args) Console.WriteLine($"{Path.GetFileName(a)}: {(Lyrics.Embedded(a) is { } w ? string.Join(" | ", w.Lines.Select(l => $"{l.At}={l.Text}")) : "none")}");
    return 0;
}

int passed = 0, failed = 0;
void Check(string what, bool ok, object? got = null)
{
    if (ok) { passed++; return; }
    failed++;
    Console.WriteLine($"FAILED  {what}{(got is null ? "" : $"  (got {got})")}");
}
string Show(SongWords? w) => w is null ? "none" : string.Join("|", w.Lines.Select(l => l.At is { } at ? FormattableString.Invariant($"{at}={l.Text}") : l.Text));
void Same(string what, SongWords? got, string wanted) => Check(what, Show(got) == wanted, Show(got));

var top = Directory.CreateTempSubdirectory("grim-lyrics").FullName;
byte[] U8(string s) => Encoding.UTF8.GetBytes(s);
byte[] Join(params byte[][] parts) => [.. parts.SelectMany(p => p)];
byte[] Big(int n) { var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, n); return b; }
byte[] Little(int n) { var b = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, n); return b; }
byte[] Safe(int n) => [(byte)(n >> 21 & 127), (byte)(n >> 14 & 127), (byte)(n >> 7 & 127), (byte)(n & 127)];
SongWords? In(params byte[][] parts) { var path = Path.Combine(top, "song"); File.WriteAllBytes(path, Join(parts)); return Lyrics.Embedded(path); }

const string Lrc = "[ar:Nora]\n[00:01.50]One\n[00:03.00]سطر\n[00:05.25]";
const string LrcLines = "1.5=One|3=سطر|5.25=";

// MARK: Text
Same("timed", Lyrics.Parse(Lrc), LrcLines);
Same("plain", Lyrics.Parse("\r\n\r\nOne\r\n\r\nTwo\r\n"), "One||Two");
Same("one line at two times, in order", Lyrics.Parse("[00:10.00][00:02.00]Again\n[00:05:50]Middle\n[01:00.123]End"), "2=Again|5.5=Middle|10=Again|60.123=End");
Same("offset", Lyrics.Parse("[offset:+500]\n[00:01.00]a\n[00:00.20]b"), "0=b|0.5=a");
Same("words with their own times", Lyrics.Parse("[00:01.00]<00:01.00>Hello <00:01.50>there\n[00:02.00]x"), "1=Hello there|2=x");
Same("a translation at the same moment", Lyrics.Parse("[00:01.00]Hello\n[00:01.00]مرحبا\n[00:02.00]x"), "1=Hello\nمرحبا|2=x");
Same("times that are part of plain words", Lyrics.Parse("a\nb\nc\nd\n[02:10] guitar\n[03:10] drums"), "a|b|c|d|guitar|drums");
Check("nothing", Lyrics.Parse(" \n ") is null && Lyrics.Parse("[00:01.00]\n[00:02.00]") is null && Lyrics.Parse(null) is null);

// MARK: MP3
byte[] Frame3(string id, params byte[][] data) { var d = Join(data); return Join(U8(id), Big(d.Length), [0, 0], d); }
byte[] Frame4(string id, byte flags, params byte[][] data) { var d = Join(data); return Join(U8(id), Safe(d.Length), [0, flags], d); }
byte[] Tag(byte version, byte flags, params byte[][] frames) { var d = Join(frames); return Join(U8("ID3"), [version, 0, flags], Safe(d.Length), d, [0xFF, 0xFB, 0x90, 0]); }
byte[] utf16 = [0xFF, 0xFE];
Same("USLT, UTF-16", In(Tag(3, 0, Frame3("TIT2", [0], U8("x")), Frame3("USLT", [1], U8("eng"), utf16, [0, 0], utf16, Encoding.Unicode.GetBytes("Hi\nأهلا")))), "Hi|أهلا");
Same("LRC inside USLT, 2.4, UTF-8", In(Tag(4, 0, Frame4("USLT", 0, [3], U8("ara"), [0], U8(Lrc)))), LrcLines);
var lengthy = string.Join('\n', Enumerable.Repeat("a line of words", 20));
Check("2.4 with the lengths of 2.3", In(Tag(4, 0, Frame3("USLT", [3], U8("eng"), [0], U8(lengthy)), Frame3("TIT2", [3], U8("t")))) is { Lines.Count: 20 });
Same("2.2", In(Tag(2, 0, U8("ULT"), [0, 0, 7], [0], U8("eng"), [0], U8("Hi"))), "Hi");
Same("SYLT lines", In(Tag(3, 0, Frame3("SYLT", [3], U8("eng"), [2, 1], [0], U8("One\0"), Big(1000), U8("Two\0"), Big(2500)))), "1=One|2.5=Two");
Same("SYLT syllables", In(Tag(3, 0, Frame3("SYLT", [3], U8("eng"), [2, 1], [0], U8("Mid\0"), Big(1000), U8("night\0"), Big(1200), U8("\nTwo\0"), Big(2500)))), "1=Midnight|2.5=Two");
Same("timed before plain", In(Tag(3, 0, Frame3("USLT", [3], U8("eng"), [0], U8("One")), Frame3("TXXX", [3], U8("SYNCEDLYRICS\0"), U8(Lrc)))), LrcLines);
Same("Arabic written as Latin", In(Tag(3, 0, Frame3("USLT", [0], U8("ara"), [0], [0xE3, 0xD1, 0xCD, 0xC8, 0xC7]))), "مرحبا");
Same("Latin with accents", In(Tag(3, 0, Frame3("USLT", [0], U8("fra"), [0], Encoding.Latin1.GetBytes("Déjà vu")))), "Déjà vu");
Same("unsynchronised", In(Tag(4, 0, Frame4("USLT", 3, Safe(12), [1], U8("eng"), [0xFF, 0, 0xFE], [0, 0], [0xFF, 0, 0xFE], Encoding.Unicode.GetBytes("Hi")))), "Hi");
Check("no lyrics", In(Tag(3, 0, Frame3("TIT2", [3], U8("LYRICS")))) is null);
Check("damaged files", In(U8("ID3"), [3, 0, 0, 127, 127, 127, 127], U8("USLT")) is null && In([1, 2]) is null && In(U8("fLaC"), [4, 255, 255, 255]) is null && In() is null);

// MARK: FLAC, OGG, Opus
byte[] Comments(params string[] all) => Join([Little(4), U8("test"), Little(all.Length), .. all.SelectMany(c => new[] { Little(U8(c).Length), U8(c) })]);
byte[] Block(byte kind, byte[] d) => Join([kind, (byte)(d.Length >> 16), (byte)(d.Length >> 8), (byte)d.Length], d);
Same("FLAC", In(U8("fLaC"), Block(0, new byte[34]), Block(0x84, Comments("TITLE=x", "lyrics=" + Lrc))), LrcLines);
Same("FLAC, plain and timed", In(U8("fLaC"), Block(0x84, Comments("UNSYNCEDLYRICS=One", "SYNCEDLYRICS=" + Lrc))), LrcLines);
byte[] Page(params byte[][] packets)
{
    var sizes = new List<byte>();
    foreach (var p in packets) { for (var n = p.Length; n >= 255; n -= 255) sizes.Add(255); sizes.Add((byte)(p.Length % 255)); }
    return Join(U8("OggS"), new byte[10], Little(7), new byte[8], [(byte)sizes.Count], [.. sizes], Join(packets));
}
Same("Opus", In(Page(U8("OpusHead....")), Page(Join(U8("OpusTags"), Comments("LYRICS=" + Lrc)))), LrcLines);
var big = Join([3], U8("vorbis"), Comments("METADATA_BLOCK_PICTURE=" + new string('A', 60_000), "LYRICS=" + Lrc));
byte[] Part(byte[] d, bool last) => Join(U8("OggS"), new byte[10], Little(7), new byte[8], [(byte)(d.Length / 255 + (last ? 1 : 0))], [.. Enumerable.Repeat((byte)255, d.Length / 255), .. last ? [(byte)(d.Length % 255)] : Array.Empty<byte>()], d);
Same("OGG over two pages", In(Page([1, .. U8("vorbis")]), Part(big[..51_000], false), Part(big[51_000..], true)), LrcLines);

// MARK: M4A, WAV
byte[] Atom(string kind, params byte[][] d) { var all = Join(d); return Join(Big(all.Length + 8), Encoding.Latin1.GetBytes(kind), all); }
byte[] M4a(params byte[][] tags) => Join(Atom("ftyp", U8("M4A 0000")), Atom("mdat", new byte[50]), Atom("moov", Atom("mvhd", new byte[8]), Atom("udta", Atom("meta", new byte[4], Atom("hdlr", new byte[12]), Atom("ilst", tags)))));
Same("M4A", In(M4a(Atom("\u00a9nam", Atom("data", new byte[8], U8("x"))), Atom("\u00a9lyr", Atom("data", [0, 0, 0, 1, 0, 0, 0, 0], U8("One\rسطر"))))), "One|سطر");
Same("M4A with a free name", In(M4a(Atom("----", Atom("mean", new byte[4], U8("com.apple.iTunes")), Atom("name", new byte[4], U8("LYRICS")), Atom("data", new byte[8], U8(Lrc))))), LrcLines);
Same("WAV", In(U8("RIFF"), Little(0), U8("WAVE"), U8("data"), Little(3), new byte[4], U8("id3 "), Little(99), Tag(3, 0, Frame3("USLT", [3], U8("eng"), [0], U8("Hi")))), "Hi");

// MARK: LRCLIB
LyricsHit H(string title, string artist, double seconds, string? timed = Lrc, string? plain = "One", bool instrumental = false) => new(1, title, artist, "", seconds, instrumental, timed, plain);
string Pick(SongAsk song, params LyricsHit[] hits) => LyricsOnline.Best(song, hits) is { } h ? $"{h.Title}/{h.Artist}/{(h.Timed is null ? "plain" : "timed")}" : "none";
void Fits(string what, string got, string wanted) => Check(what, got == wanted, got);
Fits("same song", Pick(new("Desert Lights", "Nora Vale", "", 201), H("Desert Lights", "Nora Vale", 260), H("desert lights", "Nora Vale", 202)), "desert lights/Nora Vale/timed");
Fits("another version: only its words", Pick(new("Desert Lights", "Nora Vale", "", 201), H("Desert Lights", "Nora Vale", 260)), "Desert Lights/Nora Vale/plain");
Fits("another singer", Pick(new("Hello", "Nora Vale", "", 201), H("Hello", "Someone Else", 201)), "none");
Fits("another song", Pick(new("Desert Lights", "Nora Vale", "", 201), H("Paper Planets", "Nora Vale", 201)), "none");
Fits("guests and extras", Pick(new("Desert Lights (Official Video) [feat. Omar]", "Nora Vale & Omar", "", 201), H("Desert Lights", "Nora Vale", 201)), "Desert Lights/Nora Vale/timed");
Fits("Arabic letters people mix up", Pick(new("أنا القمة", "نُورَة", "", 201), H("انا القمه", "نوره", 201)), "انا القمه/نوره/timed");
Fits("the singer in English letters", Pick(new("أنا القمة", "Noura", "", 201), H("انا القمه", "نوره", 202)), "انا القمه/نوره/timed");
Fits("the name in English letters", Pick(new("تملي معاك", "عمرو دياب", "", 270), H("Saaban alaya", "عمرو دياب", 270), H("Tamally maak", "Amr Diab", 269)), "Tamally maak/Amr Diab/timed");
Fits("a video's title", Pick(new("Nora Vale - Desert Lights (Official Video)", Seconds: 201), H("Lights", "Vale", 100), H("Desert Lights", "Nora Vale", 201)), "Desert Lights/Nora Vale/timed");
Fits("only a name", Pick(new("Desert Lights", Seconds: 201), H("Desert Lights", "Someone", 230)), "none");
Check("titles", LyricsOnline.Clean("Desert Lights - 2011 Remaster") == "Desert Lights" && LyricsOnline.Clean("Video Games") == "Video Games" && LyricsOnline.Clean("أغنية (فيديو كليب)") == "أغنية", LyricsOnline.Clean("أغنية (فيديو كليب)"));

var asked = new List<string>();
var agent = "";
Func<string, (HttpStatusCode, string)> answer = _ => (HttpStatusCode.NotFound, """{"statusCode":404,"name":"TrackNotFound"}""");
var http = new HttpClient(new Stand(r => { asked.Add(r.RequestUri!.PathAndQuery); agent = r.Headers.UserAgent.ToString(); var (code, text) = answer(r.RequestUri.PathAndQuery); return new HttpResponseMessage(code) { Content = new StringContent(text) }; }));
var online = new LyricsOnline(http, Path.Combine(top, "kept"), "https://stand.in/api");
string Song(string title, string artist, double seconds, string? timed) => JsonSerializer.Serialize(new { id = 5, trackName = title, artistName = artist, albumName = (string?)null, duration = seconds, instrumental = false, plainLyrics = "One", syncedLyrics = timed });
var song = new SongAsk("Desert Lights", "Nora Vale", "Low Sun", 201.4);

Check("nobody has it", await online.FindAsync(song) is null && asked.Count == 3 && asked[0] == "/api/get?track_name=Desert%20Lights&artist_name=Nora%20Vale&album_name=Low%20Sun&duration=201", string.Join(" ", asked));
Check("says it is Grim, and nothing about you", agent == "Grim/1", agent);
Check("and it isn't asked again soon", await online.FindAsync(song) is null && asked.Count == 3);
online.Forget(song);
answer = q => q.StartsWith("/api/get") ? (HttpStatusCode.OK, Song("Desert Lights", "Nora Vale", 201, Lrc)) : (HttpStatusCode.NotFound, "");
Check("found", await online.FindAsync(song) is { Timed: Lrc, Id: 5 } && asked.Count == 4);
online.Shift(song, 1.26);
Check("kept with your timing", await online.FindAsync(song) is { Timed: Lrc } && asked.Count == 4 && online.Note(song) is { Shift: 1.3, Chosen: false });
answer = q => q.StartsWith("/api/get") ? (HttpStatusCode.OK, Song("Desert Lights", "Nora Vale", 201, null)) : (HttpStatusCode.OK, $"[{Song("Desert Lights", "Nora Vale", 203, Lrc)}]");
var other = song with { Artist = "Nora Vale ", Seconds = 191 + 10 };
online.Forget(other);
Check("timed words before plain ones", await online.FindAsync(other) is { Timed: Lrc });
Check("search by hand", await online.SearchAsync("desert") is [{ Title: "Desert Lights" }] && (await online.SearchAsync(" ")).Count == 0);
online.Choose(song, H("Mine", "Me", 1));
Check("your own choice stays", await online.FindAsync(song) is { Title: "Mine" } && online.Note(song).Chosen);
online.Forget(song);
answer = _ => (HttpStatusCode.InternalServerError, "");
try { await online.FindAsync(song); Check("not reachable", false); } catch (HttpRequestException) { }
Check("not reachable isn't remembered", online.Note(song).Asked is null);
answer = _ => (HttpStatusCode.OK, "<html>");
try { await online.FindAsync(song); Check("not an answer", false); } catch (HttpRequestException) { }

Directory.Delete(top, recursive: true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

sealed class Stand(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer(request));
}
