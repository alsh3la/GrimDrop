// Converts real files with the app's own code and looks at what comes out.
using System.Text;
using Drop;
using Windows.Graphics.Imaging;

var failures = 0;
void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "ok     " : "FAILED ")} {what}"); if (!ok) failures++; }

// What each file may become, names, and choices from a file edited by hand.
Check(ConvertRules.KindOf(@"C:\a\IMG_1.HEIC") == ConvertKind.Picture && ConvertRules.KindOf("a.gif") == ConvertKind.Video && ConvertRules.KindOf("a.exe") is null && ConvertRules.KindOf("a") is null, "kinds");
Check(ConvertRules.Clean(ConvertKind.Audio, new("exe", "??", -5)) == new ConvertChoice("mp3") && ConvertRules.Clean(ConvertKind.Video, null).Format == "mp4", "choices that can't be meant");
var iphone = ConvertRules.Read("""
      Duration: 00:01:02.50, start: 0.000000, bitrate: 9000 kb/s
      Stream #0:0[0x1](und): Video: hevc (Main 10) (hvc1 / 0x31637668), yuv420p10le(tv, bt2020nc/bt2020/arib-std-b67), 1920x1080, 8000 kb/s, 29.97 fps (default)
      Stream #0:1[0x2](und): Audio: aac (LC) (mp4a / 0x6134706D), 48000 Hz, stereo, fltp, 192 kb/s (default)
      Stream #0:2[0x3](und): Audio: none (apac / 0x63617061), 48000 Hz, 4.0, 500 kb/s
      Stream #0:3[0x4](und): Data: none (mebx / 0x7862656D), 0 kb/s (default)
    """);
Check(iphone.Seconds == 62.5 && iphone.Tracks.Count == 3 && iphone.Audio.Count == 1, "an iPhone's video: its spatial sound is left out");
var asked = ConvertRules.Ask(iphone, new("mp4")).Args!;
Check(asked.Any(a => a.Contains("tonemap")) && asked.Contains("libx264"), "HDR gets ordinary colours");

var root = Path.Combine(Path.GetTempPath(), "grim-convert " + Guid.NewGuid().ToString("N")[..6]);
string At(params string[] names) => Path.Combine([root, .. names]);
Directory.CreateDirectory(At("صور"));
var tools = Path.Combine(Path.GetTempPath(), "grim-convert-tools");
var converter = new Converter(At("converter.json"), tools, run => run());
var ff = converter.Ffmpeg;
double last = 0;
await ff.FetchAsync(p => last = p, default);
Check(ff.Ready && last == 1, "FFmpeg is fetched and is the expected file");

// Material: made here, so nothing of anybody's is in the repository.
async Task Make(string name, params string[] args)
{
    var (code, said) = await ff.RunAsync([.. args, "-y", At(name)], null, default);
    if (code != 0) throw new Exception(name + ": " + said);
}
string[] picture = ["-f", "lavfi", "-i", "testsrc2=s=641x361:d=2:r=30"], sound = ["-f", "lavfi", "-i", "sine=440:d=2:r=48000"];
await Make("game.mkv", [.. picture, .. sound, .. sound, "-map", "0", "-map", "1", "-map", "2", "-vf", "scale=640:360", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac"]);
await Make("odd.avi", [.. picture, .. sound, "-c:v", "ffv1", "-c:a", "pcm_s16le"]);
await Make("hdr.mov", [.. picture, .. sound, "-vf", "scale=640:360,format=yuv420p10le,setparams=color_primaries=bt2020:color_trc=arib-std-b67:colorspace=bt2020nc", "-c:v", "libx265", "-tag:v", "hvc1", "-c:a", "aac"]);
await Make("tall.mp4", "-f", "lavfi", "-i", "testsrc2=s=360x640:d=1", "-c:v", "libx264", "-pix_fmt", "yuv420p");
await Make("song.flac", [.. sound, "-ac", "2"]);
await Make("clear.png", "-f", "lavfi", "-i", "color=c=red@0.0:s=300x200,format=rgba", "-frames:v", "1");
await Make("صور\\لون.png", "-f", "lavfi", "-i", "color=c=0x2060c0:s=1200x800", "-frames:v", "1");
await File.WriteAllTextAsync(At("broken.mp4"), "not a video");
File.Copy(Path.Combine(AppContext.BaseDirectory, "test.heic"), At("test.heic"));
File.SetLastWriteTimeUtc(At("test.heic"), new DateTime(2026, 5, 4, 10, 20, 30, DateTimeKind.Utc));

// Adds one file, converts it, and gives back what became of it.
async Task<Converter.Item> Turn(string name, ConvertChoice choice)
{
    converter.Clear(true); converter.Clear(false);
    await converter.AddAsync([At(name)]);
    converter.Choose(converter.Items[0].Kind, choice);
    await converter.RunAsync();
    var item = converter.Items[0];
    Console.WriteLine($"        {name} to {choice.Format}: {item.State} {Path.GetFileName(item.Result)} {item.ResultSize} {item.Note}");
    return item;
}
async Task<(uint Wide, uint High, BitmapDecoder Decoder)> Look(string path)
{
    var decoder = await BitmapDecoder.CreateAsync(new MemoryStream(await File.ReadAllBytesAsync(path)).AsRandomAccessStream());
    return (decoder.OrientedPixelWidth, decoder.OrientedPixelHeight, decoder);
}
async Task<byte[]> Dot(string path, double x, double y)
{
    var (w, h, d) = await Look(path);
    var data = (await d.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
    return data[(((int)(h * y) * (int)w + (int)(w * x)) * 4)..][..4];
}

// Pictures
var heic = await Turn("test.heic", new("jpg"));
Check(heic.State == "done" && await Look(heic.Result!) is { Wide: 320, High: 240 } && await Dot(heic.Result!, .1, .5) is [< 80, _, > 180, _] && await Dot(heic.Result!, .9, .5) is [> 180, _, < 80, _], "an iPhone photo becomes a JPG");
Check(heic.State == "done" && File.GetLastWriteTimeUtc(heic.Result!) == new DateTime(2026, 5, 4, 10, 20, 30, DateTimeKind.Utc) && File.Exists(At("test.heic")), "with its date, and the original stays");
var white = await Turn("clear.png", new("jpg"));
Check(white.State == "done" && await Dot(white.Result!, .5, .5) is [> 250, > 250, > 250, _], "see-through parts become white");
var again = await Turn("clear.png", new("jpg"));
Check(Path.GetFileName(again.Result) == "clear (2).jpg", "nothing is overwritten");
var small = await Turn("صور\\لون.png", new("webp", "small", 640));
Check(small.State == "done" && Encoding.ASCII.GetString(File.ReadAllBytes(small.Result!), 8, 4) == "WEBP" && (await ff.ReadAsync(small.Result!, default)).Tracks[0].Rest.Contains("640x427"), "WebP, made smaller, from an Arabic name");
foreach (var format in new[] { "png", "tiff", "bmp" }) Check(await Turn("صور\\لون.png", new(format)) is { State: "done" } p && await Look(p.Result!) is { Wide: 1200, High: 800 }, format);
var icon = await Turn("clear.png", new("ico"));
Check(icon.State == "done" && (await Look(icon.Result!)).Decoder is { FrameCount: 7 } && BitConverter.ToInt16(File.ReadAllBytes(icon.Result!), 4) == 7, "an icon with seven sizes");
Check((await Turn("صور\\لون.png", new("ico"))).State == "done", "an icon from a wide picture");

// PDF, there and back
converter.Clear(true); converter.Clear(false);
Check(await converter.AddAsync([root]) is { } left && left.Contains("1 file was"), "a whole folder, saying what is left out");       // converter.json
foreach (var i in converter.Items.Where(i => i.Kind != ConvertKind.Picture || Path.GetExtension(i.Path) is not (".png" or ".heic")).ToList()) converter.Remove(i.Id);
await File.WriteAllTextAsync(At("bad.png"), "not a picture");
await converter.AddAsync([At("bad.png")]);
converter.Choose(ConvertKind.Picture, new("pdf", OneFile: true));
var good = converter.Items.Count - 1;
await converter.RunAsync();
var pdf = converter.Items.First(i => i.State == "done").Result!;
Check(good > 2 && converter.Items.Count(i => i.State == "done" && i.Result == pdf) == good && converter.Items.Single(i => i.State == "failed").Path == At("bad.png"), $"one PDF from {good} pictures, without the bad one");
File.Move(pdf, At("album.pdf"));
var pages = await Turn("album.pdf", new("jpg", Size: 640));
Check(pages.State == "done" && Directory.GetFiles(pages.Result!).Length == good && await Look(Directory.GetFiles(pages.Result!)[0]) is { Wide: 640 } , "a PDF's pages as pictures in a folder");

// Video and sound
async Task<ConvertRules.Media> Media(Converter.Item i) => i.Result is null ? new(0, []) : await ff.ReadAsync(i.Result, default);
var copied = await Media(await Turn("game.mkv", new("mp4")));
Check(copied is { Video.Codec: "h264", Audio.Count: 2, Seconds: > 1.9 and < 2.3 }, "a recording becomes MP4 with both sound tracks");
var hdr = await Media(await Turn("hdr.mov", new("mp4", "balanced")));
Check(hdr.Video is { Codec: "h264" } v && v.Rest.Contains("yuv420p(tv, bt709"), $"an HDR video in ordinary colours: {hdr.Video?.Rest}");
foreach (var (format, codec) in new[] { ("mp4", "h264"), ("hevc", "hevc"), ("mkv", "h264"), ("webm", "vp9") })
    Check(await Media(await Turn("odd.avi", new(format, "small"))) is { Audio.Count: 1 } m && m.Video?.Codec == codec && m.Video.Rest.Contains("640x360"), $"odd sizes to {format}");
Check((await Media(await Turn("tall.mp4", new("mp4", "small", 240)))).Video?.Rest.Contains("240x426") == true, "240p of a tall video is 240 wide");
var gif = await Turn("game.mkv", new("gif", "small"));
Check((await Media(gif)).Video is { Codec: "gif" }, "GIF");
Check((await Media(await Turn(Path.GetFileName(gif.Result!), new("mp4")))).Video?.Codec == "h264", "and a GIF back to MP4");
foreach (var (format, codec) in new[] { ("mp3", "mp3"), ("m4a", "aac"), ("wav", "pcm_s16le") }) Check((await Media(await Turn("game.mkv", new(format)))).Audio is [var s] && s.Codec == codec, $"the sound of a video as {format}");
foreach (var (format, codec) in new[] { ("mp3", "mp3"), ("m4a", "aac"), ("wav", "pcm_s16le"), ("flac", "flac"), ("opus", "opus") }) Check((await Media(await Turn("song.flac", new(format)))).Audio is [var s] && s.Codec == codec, $"a song as {format}");
Check(await Turn("tall.mp4", new("mp3")) is { State: "failed", Note: "There is no sound in this file." }, "no sound to take");
Check(await Turn("broken.mp4", new("mp4")) is { State: "failed" } b && b.Note!.Contains("damaged"), "a broken file says so");

// Stopping
await Make("long.mp4", "-f", "lavfi", "-i", "testsrc2=s=1280x720:d=60", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p");
converter.Clear(true); converter.Clear(false);
await converter.AddAsync([At("long.mp4")]);
converter.Choose(ConvertKind.Video, new("webm"));
var running = converter.RunAsync();
for (var i = 0; i < 200 && converter.Items[0].Progress == 0; i++) await Task.Delay(50);
Check(converter.Busy && converter.Items[0].Progress > 0, "progress");
converter.Stop();
await running;
Check(converter.Items[0].State == "new" && !converter.Busy && !File.Exists(At("long.webm")) && Directory.GetFileSystemEntries(root, "*.part").Length == 0, "stopping leaves nothing behind");
converter.SetFolder(At("gone"));
await converter.RunAsync();
Check(converter.Items[0] is { State: "failed" } gone && gone.Note!.Contains("isn't there"), "a folder that is gone");
Check(new Converter(At("converter.json"), tools, run => run()) is { Folder: { } kept } other && kept == At("gone") && other.Choice(ConvertKind.Video).Format == "webm", "choices are remembered");

Directory.Delete(root, recursive: true);
Console.WriteLine(failures == 0 ? "Converter OK" : $"{failures} failed");
return failures == 0 ? 0 : 1;
