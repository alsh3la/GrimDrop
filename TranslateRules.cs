using System.Text;
using System.Text.RegularExpressions;

namespace Drop;

/// What translating the screen decides without touching Windows: which lines belong together, which language a text is in, what it becomes, where the answer goes.
public static partial class TranslateRules
{
    /// A language Grim can translate from. Ocr is the end of the name of Windows' feature that reads it from the screen (Language.OCR~~~…).
    public sealed record Language(string Code, string Name, string Ocr);

    /// English needs no download of its own: everything goes to English or through it.
    public static readonly Language[] Languages =
    [
        new("en", "English", "en-US"), new("ar", "Arabic", "ar-SA"),
        new("fr", "French", "fr-FR"), new("de", "German", "de-DE"), new("es", "Spanish", "es-ES"), new("it", "Italian", "it-IT"), new("pt", "Portuguese", "pt-BR"), new("tr", "Turkish", "tr-TR"),
        new("ru", "Russian", "ru-RU"), new("ja", "Japanese", "ja-JP"), new("ko", "Korean", "ko-KR"), new("zh", "Chinese", "zh-CN"),
    ];

    public static Language? Find(string? code) => Languages.FirstOrDefault(l => l.Code == code);

    /// "zh-Hans-CN" is zh, "ar-SA" is ar.
    public static string CodeOf(string tag) => tag.Split('-')[0].ToLowerInvariant();

    // MARK: Lines into paragraphs

    /// A line as Windows read it, with its place in the picture.
    public readonly record struct Line(string Text, double X, double Y, double Width, double Height)
    {
        public double Right => X + Width;
        public double Bottom => Y + Height;
    }

    /// A sentence that runs over several lines has to be translated whole, but the entries of a menu must stay apart.
    /// A line belongs to the one above when it follows closely, is about as tall, starts at the same side, and the one above was full.
    public static List<string> Paragraphs(IReadOnlyList<Line> lines, bool rtl)
    {
        var done = new List<string>();
        var now = new List<Line>();
        void Close() { if (now.Count > 0) done.Add(Join(now.Select(l => l.Text))); now.Clear(); }
        foreach (var line in lines.Where(l => l.Text.Trim() != ""))
        {
            if (now.Count > 0)
            {
                var above = now[^1];
                double tall = Math.Max(above.Height, line.Height), left = now.Min(l => l.X), right = now.Max(l => l.Right), wide = Math.Max(right, line.Right) - Math.Min(left, line.X);
                var close = line.Y - above.Bottom < tall * .95 && line.Y > above.Y + above.Height * .4;
                var alike = Math.Min(above.Height, line.Height) > tall * .55;
                var side = Math.Abs(rtl ? line.Right - right : line.X - left) < tall * 2.2;
                // Full: the next line's first word wouldn't have fitted any more.
                var words = line.Text.Trim().Split(' ');
                var first = words.Length > 1 ? line.Width * (rtl ? words[^1] : words[0]).Length / Math.Max(1, line.Text.Length) : Math.Min(line.Width, tall * 4);
                var divided = above.Text.TrimEnd().EndsWith('-') && char.IsLower(line.Text.Trim()[0]);
                var full = divided || above.Width + first + tall * .6 >= wide * .97 && above.Width > tall * (char.IsUpper(line.Text.Trim()[0]) ? 18 : 10);      // short ones are a menu's
                if (!(close && alike && side && full) || Bullet().IsMatch(line.Text)) Close();
            }
            now.Add(line);
        }
        Close();
        return done;
    }

    private static string Join(IEnumerable<string> lines)
    {
        var all = new StringBuilder();
        foreach (var line in lines.Select(l => l.Trim()))
        {
            // "transla-" and "tion" are one word.
            if (all.Length > 2 && all[^1] == '-' && char.IsLower(all[^2]) && char.IsLower(line[0])) all.Length--;
            else if (all.Length > 0) all.Append(' ');
            all.Append(line);
        }
        return Unspace(all.ToString());
    }

    /// Windows puts a space between all the characters of Chinese and Japanese.
    public static string Unspace(string text) => Between().Replace(text, "");

    [GeneratedRegex(@"^\s*([•●▪◦–—*·-]|\d{1,2}[.)])\s")] private static partial Regex Bullet();
    [GeneratedRegex(@"(?<=[\u3000-\u30FF\u3400-\u9FFF\uFF00-\uFFEF]) (?=[\u3000-\u30FF\u3400-\u9FFF\uFF00-\uFFEF])")] private static partial Regex Between();

    // MARK: Which language

    private enum Script { None, Latin, Arabic, Cyrillic, Kana, Han, Hangul }

    private static Script Of(char c) => c switch
    {
        _ when !char.IsLetter(c) => Script.None,
        <= '\u024F' or >= '\u1E00' and <= '\u1EFF' => Script.Latin,
        >= '\u0400' and <= '\u052F' => Script.Cyrillic,
        >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF' => Script.Arabic,
        >= '\u3040' and <= '\u30FF' => Script.Kana,
        >= '\u3400' and <= '\u9FFF' => Script.Han,
        >= '\uAC00' and <= '\uD7AF' or >= '\u1100' and <= '\u11FF' => Script.Hangul,
        _ => Script.None,
    };

    /// How well this language's reader did: letters of its own script count whole, others less, because a reader makes up letters for a script it doesn't know.
    public static double Score(string text, string code) => text.Sum(c => (Of(c), code) switch
    {
        (Script.None, _) => char.IsDigit(c) ? .5 : 0,
        (Script.Arabic, "ar") or (Script.Cyrillic, "ru") or (Script.Kana or Script.Han, "ja") or (Script.Han, "zh") or (Script.Hangul, "ko") => 1.2,
        (Script.Latin, "ar" or "ru" or "ja" or "zh" or "ko") => .7,
        (Script.Latin, _) => 1,
        _ => .2,
    });

    // The commonest short words, which only one or two of these languages have.
    private static readonly Dictionary<string, HashSet<string>> Common = new()
    {
        ["en"] = [.. "the and of to is in that it you for was with are be this have not on your from or by an will can all we our they what when if has more do no my at as but press please settings file".Split(' ')],
        ["fr"] = [.. "le la les des et est une un du dans pour que qui pas vous nous sur avec ce cette sont ne au aux votre plus je il elle ou mais être par se veuillez".Split(' ')],
        ["de"] = [.. "der die das und ist nicht ein eine einen den dem sie ich wir mit auf für von zu im des sich auch es werden wird oder bitte ihre ihr bei nach aus wenn kann".Split(' ')],
        ["es"] = [.. "el la los las de que y es en un una por con para no se su del al lo como más pero sus este esta está son tu si ya hay muy sin".Split(' ')],
        ["it"] = [.. "il lo la gli le di che è un una per con non sono del della dei nel alla questo questa si come più ma anche ha tuo suo sei al dal essere".Split(' ')],
        ["pt"] = [.. "o os as de que e é em um uma para com não se seu sua do da dos das no na por mais mas como você foi ao são está isso ele ela".Split(' ')],
        ["tr"] = [.. "ve bir bu için ile da de ne var yok çok daha gibi olarak olan değil mi en her kadar sonra lütfen ben sen o biz siz ama veya".Split(' ')],
    };

    /// The language of a text. Short or mixed Latin text counts as English unless something clearly says otherwise.
    public static string Detect(string text)
    {
        var count = new int[7];
        foreach (var c in text) count[(int)Of(c)]++;
        int Letters(Script s) => count[(int)s];
        var all = count.Skip(1).Sum();
        if (all == 0) return "en";
        if (Letters(Script.Arabic) * 3 >= all) return "ar";
        if (Letters(Script.Cyrillic) * 3 >= all) return "ru";
        if (Letters(Script.Hangul) * 4 >= all) return "ko";
        // Japanese always has kana among the characters it shares with Chinese.
        if ((Letters(Script.Kana) + Letters(Script.Han)) * 4 >= all) return Letters(Script.Kana) * 10 >= Letters(Script.Han) && Letters(Script.Kana) > 0 ? "ja" : "zh";

        var words = Word().Matches(text.ToLowerInvariant()).Select(m => m.Value).ToList();
        var points = Common.ToDictionary(l => l.Key, l => (double)words.Count(l.Value.Contains));
        void Marks(string letters, params string[] codes) { var n = Math.Min(2, text.Count(c => letters.Contains(char.ToLowerInvariant(c)))) * .8; foreach (var c in codes) points[c] += n; }
        Marks("ß", "de"); Marks("äöü", "de"); Marks("ñ¿¡", "es"); Marks("ãõ", "pt"); Marks("ğışİ", "tr"); Marks("èêœùûë", "fr"); Marks("ç", "fr", "pt", "tr"); Marks("éà", "fr"); Marks("ìò", "it"); Marks("áíóú", "es", "pt"); Marks("öü", "tr");
        var best = points.Where(p => p.Key != "en").MaxBy(p => p.Value);
        return best.Value >= 1.6 && best.Value > points["en"] * 1.3 ? best.Key : "en";
    }

    [GeneratedRegex(@"\p{L}+")] private static partial Regex Word();

    /// What a text becomes. "other": Arabic becomes English, everything else Arabic.
    public static string Into(string from, string choice) => choice is "ar" or "en" ? choice : from == "ar" ? "en" : "ar";

    /// The downloads a translation needs.
    public static string[] Packs(string from, string into) => from == into ? [] : [.. new[] { from == "en" ? null : from, into == "ar" ? "ar" : null }.OfType<string>().Distinct()];

    /// The steps it takes, such as fr-en and then en-ar.
    public static string[] Steps(string from, string into) => from == into ? [] : from == "en" ? ["en-" + into] : into == "en" ? [from + "-en"] : [from + "-en", "en-" + into];

    // MARK: Where the answer goes

    /// Under what was chosen, or over it, beside it, or in the corner of the monitor when it takes the whole screen. All in screen pixels.
    public static (int X, int Y) Place((int X, int Y, int W, int H) chosen, (int X, int Y, int W, int H) screen, int width, int height, int gap)
    {
        int right = screen.X + screen.W - width - gap, bottom = screen.Y + screen.H - height - gap;
        int Across(int x) => Math.Max(screen.X + gap, Math.Min(x, right));
        int Down(int y) => Math.Max(screen.Y + gap, Math.Min(y, bottom));
        if (chosen.Y + chosen.H + gap <= bottom) return (Across(chosen.X), Down(chosen.Y + chosen.H + gap));
        if (chosen.Y - gap - height >= screen.Y) return (Across(chosen.X), chosen.Y - gap - height);
        if (chosen.X + chosen.W + gap <= right) return (chosen.X + chosen.W + gap, Down(chosen.Y));
        if (chosen.X - gap - width >= screen.X) return (chosen.X - gap - width, Down(chosen.Y));
        return (Math.Max(screen.X, right), Math.Max(screen.Y, bottom));
    }

    // MARK: Pictures

    /// Windows reads pictures up to a certain size: a bigger one is made smaller (BGRA).
    public static (byte[] Pixels, int Width, int Height) Fit(byte[] pixels, int width, int height, int most)
    {
        if (width <= most && height <= most) return (pixels, width, height);
        var k = Math.Max(width, height) / (double)most;
        int w = Math.Clamp((int)(width / k), 1, most), h = Math.Clamp((int)(height / k), 1, most);
        var small = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            var sy = Math.Min(height - 1.001, Math.Max(0, (y + .5) * height / h - .5));
            int y0 = (int)Math.Max(0, sy), y1 = Math.Min(height - 1, y0 + 1);
            double fy = Math.Max(0, sy - y0);
            for (var x = 0; x < w; x++)
            {
                var sx = Math.Max(0, (x + .5) * width / w - .5);
                int x0 = Math.Min(width - 1, (int)sx), x1 = Math.Min(width - 1, x0 + 1);
                double fx = sx - x0;
                for (var c = 0; c < 4; c++)
                {
                    double a = pixels[(y0 * width + x0) * 4 + c] * (1 - fx) + pixels[(y0 * width + x1) * 4 + c] * fx, b = pixels[(y1 * width + x0) * 4 + c] * (1 - fx) + pixels[(y1 * width + x1) * 4 + c] * fx;
                    small[(y * w + x) * 4 + c] = (byte)(a * (1 - fy) + b * fy + .5);
                }
            }
        });
        return (small, w, h);
    }
}
