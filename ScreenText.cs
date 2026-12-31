using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Drop;

/// Reads text for the translator with Windows' own OCR (offline): the language it is in, and its lines put together to paragraphs.
internal static class ScreenText
{
    public sealed record Reading(string Language, List<string> Paragraphs);

    /// The languages Windows has a reader for, such as "ar".
    public static HashSet<string> Known => [.. OcrEngine.AvailableRecognizerLanguages.Select(l => TranslateRules.CodeOf(l.LanguageTag))];

    /// `only`: someone chose the language, so no guessing. Null when there is no text.
    public static async Task<Reading?> ReadAsync(byte[] pixels, int width, int height, string? only = null)
    {
        (pixels, width, height) = TranslateRules.Fit(pixels, width, height, (int)OcrEngine.MaxImageDimension);
        using var picture = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
        var readers = OcrEngine.AvailableRecognizerLanguages.GroupBy(l => TranslateRules.CodeOf(l.LanguageTag))
            .Where(g => TranslateRules.Find(g.Key) is not null)
            .Select(g => (Code: g.Key, Engine: OcrEngine.TryCreateFromLanguage(g.First())))
            .Where(r => r.Engine is not null).ToList();
        if (only is not null && readers.Any(r => r.Code == only)) readers.RemoveAll(r => r.Code != only);
        if (readers.Count == 0 && OcrEngine.TryCreateFromUserProfileLanguages() is { } usual) readers.Add((TranslateRules.CodeOf(usual.RecognizerLanguage.LanguageTag), usual));

        var read = new List<(string Code, List<string> Paragraphs, string Text, double Score)>();
        foreach (var (code, engine) in readers)
        {
            var paragraphs = TranslateRules.Paragraphs(Lines(await engine!.RecognizeAsync(picture)), code == "ar");
            var text = string.Join("\n", paragraphs);
            read.Add((code, paragraphs, text, TranslateRules.Score(text, code)));
        }
        if (read.Count == 0 || read.MaxBy(r => r.Score) is not { Score: >= 1 } best) return null;
        var language = only ?? TranslateRules.Detect(best.Text);
        // The reader made for this language knows its accents best.
        if (read.FirstOrDefault(r => r.Code == language) is { Paragraphs: { } own } mine && mine.Score >= best.Score * .8) return new(language, own);
        return new(language, best.Paragraphs);
    }

    private static List<TranslateRules.Line> Lines(OcrResult result)
    {
        var lines = new List<TranslateRules.Line>();
        foreach (var line in result.Lines)
        {
            if (line.Words.Count == 0) continue;
            double left = line.Words.Min(w => w.BoundingRect.Left), top = line.Words.Min(w => w.BoundingRect.Top), right = line.Words.Max(w => w.BoundingRect.Right), bottom = line.Words.Max(w => w.BoundingRect.Bottom);
            lines.Add(new(string.Join(" ", line.Words.Select(w => w.Text)), left, top, right - left, bottom - top));
        }
        return lines;
    }
}
