using System.Diagnostics;
using Drop;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;

var failed = 0;
void Check(bool ok, string what, object? got = null)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(ok || got is null ? "" : $"  (got {got})")}");
    if (!ok) failed++;
}

// Areas
var screen = new Area(-1920, 0, 1920, 1080);
Check(new Area(-2000, 1000, 300, 300).Inside(screen) == new Area(-1920, 1000, 220, 80), "an area is cut at the monitor's edge");
Check(new Area(0, 0, 50, 50).Inside(screen) is { Width: 0 }, "an area on another monitor is empty");
Check(new Area(-1000, 500, 301, 201).ForVideo(screen) is { Width: 300, Height: 200 }, "a video's sides are even");
Check(new Area(-30, 1070, 20, 5).ForVideo(screen) == new Area(-256, 936, 256, 144), "a tiny area grows and stays on the monitor", new Area(-30, 1070, 20, 5).ForVideo(screen));
Check(ScreenRecorder.FileSize(2560, 1440) == (2560, 1440) && ScreenRecorder.FileSize(5120, 1440) == (4096, 1152) && ScreenRecorder.FileSize(3840, 2160) == (3840, 2160), "only very wide screens are made smaller");
Check(ScreenRecorder.Bitrate(1920, 1080, 60, false) is > 15_000_000 and < 17_000_000 && ScreenRecorder.Bitrate(1920, 1080, 60, true) < 7_000_000, "bit rates");

// Sound: two sources mixed on one timeline, silence where there is none
using (var audio = new CaptureAudio(false, false))
{
    var began = Stopwatch.GetTimestamp();
    long At(double seconds) => began + (long)(seconds * Stopwatch.Frequency);
    float[] Same(float value, int milliseconds) { var s = new float[CaptureAudio.Rate / 1000 * milliseconds * 2]; Array.Fill(s, value); return s; }
    long pc = -1, mic = -1;
    audio.Put(Same(.9f, 20), began, ref pc);
    audio.Begin(began);
    pc = -1;
    audio.Put(Same(.25f, 40), At(.1), ref pc);
    audio.Put(Same(.25f, 40), At(.145), ref pc);          // 5 ms late: follows without a gap
    audio.Put(Same(.5f, 20), At(.12), ref mic);
    audio.Put(Same(.9f, 20), At(.24), ref mic);
    audio.Put(Same(.9f, 20), At(.24), ref pc);      // after a real pause: at its own time, and never louder than full
    var heard = new List<int>();
    while (audio.Take(TimeSpan.FromSeconds(.3)) is var (pcm, at))
    {
        if (at != TimeSpan.FromMilliseconds(20 * heard.Count)) Check(false, "the times of the sound", at);
        heard.Add((int)Math.Round(BitConverter.ToInt16(pcm, pcm.Length / 2) / 327.67));
    }
    Check(heard.SequenceEqual([0, 0, 0, 0, 0, 25, 75, 25, 25, 0, 0, 0, 100, 0, 0]), "sound is mixed at its place", string.Join(" ", heard));
}

// A window with a colour in each quarter; the last one blinks.
if (!ScreenRecorder.Supported) { Console.WriteLine("FAIL this Windows can't capture"); return 1; }
Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
Form form = null!;
RecordBar bar = null!;
var up = new ManualResetEventSlim();
var ui = new Thread(() =>
{
    form = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = new(200, 0, 640, 400), TopMost = true, ShowInTaskbar = false, BackColor = Color.FromArgb(200, 40, 40) };
    form.Controls.Add(new Panel { Bounds = new(440, 0, 200, 200), BackColor = Color.FromArgb(30, 170, 60) });
    form.Controls.Add(new Panel { Bounds = new(0, 200, 440, 200), BackColor = Color.FromArgb(40, 60, 200) });
    var blink = new Panel { Bounds = new(440, 200, 200, 200), BackColor = Color.White };
    form.Controls.Add(blink);
    var timer = new System.Windows.Forms.Timer { Interval = 400 };
    timer.Tick += (_, _) => blink.BackColor = blink.BackColor == Color.White ? Color.Black : Color.White;
    form.Shown += (_, _) => { timer.Start(); bar = new RecordBar(); up.Set(); };
    Application.Run(form);
}) { IsBackground = true };
ui.SetApartmentState(ApartmentState.STA);
ui.Start();
up.Wait();
Thread.Sleep(800);

bool Near((int R, int G, int B) c, int r, int g, int b) => Math.Abs(c.R - r) + Math.Abs(c.G - g) + Math.Abs(c.B - b) < 60;
(int R, int G, int B) Pixel(byte[] bgra, int width, int x, int y) { var i = (y * width + x) * 4; return (bgra[i + 2], bgra[i + 1], bgra[i]); }

var (monitor, all) = Monitors.At(300, 100);
Console.WriteLine($"     the screen is {all.Width} x {all.Height}");
var window = new Area(all.X + 200, all.Y, 640, 400);

try
{
    var (pixels, width, height) = await ScreenRecorder.SnapAsync(monitor);
    Check((width, height) == (all.Width, all.Height), "a picture of the whole screen", (width, height));
    Check(Near(Pixel(pixels, width, 250, 100), 200, 40, 40) && Near(Pixel(pixels, width, 700, 100), 30, 170, 60) && Near(Pixel(pixels, width, 250, 300), 40, 60, 200), "with the right colours", Pixel(pixels, width, 250, 100));

    // The bar with Stop lies over the red part
    form.Invoke(() => { bar.Show(monitor, all, new(all.X + 220, all.Y + 20, 300, 160)); bar.Say("0:01", "Stop"); });
    Thread.Sleep(500);
    Check(Win.IsWindowVisible(Win.FindWindow("GrimRecording", null)), "the bar shows while recording");
    (pixels, width, _) = await ScreenRecorder.SnapAsync(monitor);
    var seen = Enumerable.Range(220, 400).SelectMany(x => Enumerable.Range(10, 60).Select(y => Pixel(pixels, width, x, y))).Count(c => !Near(c, 200, 40, 40));
    Check(seen == 0, "Windows leaves the bar and the line out of pictures", $"{seen} other pixels");
}
catch (Exception ex) { Check(false, "a picture of the screen", ex); }

async Task Record(string what, Area area, int fps, bool sound, double seconds, Func<byte[], int, int, int, bool> look)
{
    var path = Path.Combine(Path.GetTempPath(), $"grim-{Guid.NewGuid():N}.mp4");
    try
    {
        var recorder = await ScreenRecorder.StartAsync(path, new(monitor, all, area) { Fps = fps, Sound = sound, Small = !sound });
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        Check(File.Exists(path + ".part") && !File.Exists(path), $"{what}: called .part until it is complete");
        var length = recorder.Elapsed.TotalSeconds;
        var saving = Stopwatch.StartNew();
        await recorder.StopAsync();
        Console.WriteLine($"     {length:0.0} s, {recorder.Written} pictures, {recorder.Dropped} left out, saved in {saving.Elapsed.TotalSeconds:0.0} s, {new FileInfo(path).Length / 1024} KB, sound: {recorder.SoundProblem ?? "fine"}");
        Check(!File.Exists(path + ".part"), $"{what}: nothing is left behind");
        var clip = await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(path));
        var video = clip.GetVideoEncodingProperties();
        var size = ScreenRecorder.FileSize(recorder.Recorded.Width, recorder.Recorded.Height);
        Check((video.Width, video.Height) == ((uint)size.Width, (uint)size.Height), $"{what}: its size", $"{video.Width} x {video.Height}");
        Check(Math.Abs(clip.OriginalDuration.TotalSeconds - length) < .4, $"{what}: its length", clip.OriginalDuration);
        Check(clip.EmbeddedAudioTracks.Count == (sound ? 1 : 0), $"{what}: {(sound ? "sound" : "no sound")}", clip.EmbeddedAudioTracks.Count);
        Check(recorder.Written > recorder.Dropped, $"{what}: most pictures are in it");
        var film = new MediaComposition();
        film.Clips.Add(clip);
        for (var n = 0; n < 6; n++)
        {
            using var stream = await film.GetThumbnailAsync(TimeSpan.FromSeconds(.3 + n * .4), size.Width, size.Height, VideoFramePrecision.NearestFrame);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            if (!look(data.DetachPixelData(), (int)decoder.PixelWidth, (int)decoder.PixelHeight, n)) { Check(false, $"{what}: the picture at {.3 + n * .4:0.0} s"); return; }
        }
        Check(true, $"{what}: the right pictures");
    }
    catch (Exception ex) { Check(false, what, ex); }
    finally { try { File.Delete(path); File.Delete(path + ".part"); } catch (IOException) { } }
}

var blinks = new HashSet<bool>();
await Record("a window's place", window, 30, true, 3, (p, w, h, _) =>
{
    var last = Pixel(p, w, 540, 300);
    blinks.Add(last.R > 128);
    var ok = Near(Pixel(p, w, 50, 100), 200, 40, 40) && Near(Pixel(p, w, 540, 100), 30, 170, 60) && Near(Pixel(p, w, 50, 300), 40, 60, 200);
    if (!ok) Console.WriteLine($"     {Pixel(p, w, 50, 100)} {Pixel(p, w, 540, 100)} {Pixel(p, w, 50, 300)}");
    return ok;
});
Check(blinks.Count == 2, "what moves on the screen moves in the video");
await Record("the whole screen", all, 60, false, 3, (p, w, h, _) => Near(Pixel(p, w, 250, 100), 200, 40, 40) && Near(Pixel(p, w, 408 + 10, 30), 200, 40, 40));

form.Invoke(() => { bar.Dispose(); form.Close(); });
Console.WriteLine(failed == 0 ? "Capture OK" : $"{failed} failed");
return failed == 0 ? 0 : 1;

static class Win
{
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] public static extern nint FindWindow(string? kind, string? title);
    [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsWindowVisible(nint window);
}
