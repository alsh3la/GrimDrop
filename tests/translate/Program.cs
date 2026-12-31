using System.Text;
using Drop;
using QRCoder;
using Line = Drop.TranslateRules.Line;

var failed = 0;
void Check(bool ok, string what, object? got = null)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(ok || got is null ? "" : $"  (got {got})")}");
    if (!ok) failed++;
}

// Lines into paragraphs
string Shown(IEnumerable<string> p) => string.Join(" | ", p);
var prose = TranslateRules.Paragraphs([new("Your changes have not been saved. Do you want to", 10, 10, 400, 18), new("save them before you close the window?", 10, 34, 310, 18), new("This can't be undone.", 10, 80, 170, 18)], false);
Check(prose is ["Your changes have not been saved. Do you want to save them before you close the window?", "This can't be undone."], "a sentence over two lines is one, a gap starts a new one", Shown(prose));
var list = TranslateRules.Paragraphs([new("New game", 10, 10, 80, 18), new("Load a saved game", 10, 34, 150, 18), new("Settings", 10, 58, 70, 18), new("Quit", 10, 82, 40, 18)], false);
Check(list.Count == 4, "the entries of a menu stay apart", Shown(list));
var arabic = TranslateRules.Paragraphs([new("سيتم إيقاف الخدمة مؤقتا يوم الخميس من الساعة", 20, 10, 380, 20), new("العاشرة مساء", 300, 36, 100, 20)], true);
Check(arabic is ["سيتم إيقاف الخدمة مؤقتا يوم الخميس من الساعة العاشرة مساء"], "Arabic lines line up at the right", Shown(arabic));
var points = TranslateRules.Paragraphs([new("• Close all of the other programs that are open now", 10, 10, 400, 18), new("• Restart", 10, 34, 80, 18)], false);
Check(points.Count == 2, "bullets stay apart", Shown(points));
Check(TranslateRules.Paragraphs([new("The transla-", 10, 10, 100, 18), new("tion", 10, 32, 30, 18)], false) is ["The translation"], "a divided word is put together");
Check(TranslateRules.Paragraphs([new("Big title here", 10, 10, 300, 44), new("small text under it", 10, 58, 300, 16)], false).Count == 2, "a title is on its own");
Check(TranslateRules.Unspace("保 存 し て Windows 11 の 設 定") == "保存して Windows 11 の設定", "no spaces inside Chinese and Japanese", TranslateRules.Unspace("保 存 し て Windows 11 の 設 定"));

// Languages
foreach (var (text, code) in new[]
{
    ("Press any key to continue", "en"), ("Settings", "en"), ("OK 100%", "en"), ("Café", "en"), ("Discord, Steam and Chrome", "en"), ("123", "en"),
    ("اضغط على أي مفتاح للمتابعة", "ar"), ("تحديث Windows 11 متاح", "ar"),
    ("Le serveur est en maintenance. Veuillez réessayer plus tard.", "fr"), ("Bitte speichern Sie Ihre Arbeit, bevor Sie fortfahren. Das ist nicht möglich.", "de"),
    ("¿Quieres guardar los cambios?", "es"), ("Vuoi salvare le modifiche? Questo file non è stato salvato.", "it"), ("Você não salvou as alterações. Deseja continuar?", "pt"), ("Lütfen devam etmek için bir tuşa basın.", "tr"),
    ("Продолжить?", "ru"), ("保存していないデータは失われます。", "ja"), ("未保存的数据将会丢失。", "zh"), ("저장하지 않은 데이터는 사라집니다.", "ko"),
}) Check(TranslateRules.Detect(text) == code, $"“{text}” is {code}", TranslateRules.Detect(text));
Check(TranslateRules.Score("اضغط على", "ar") > TranslateRules.Score("bai.l lc", "en"), "what the Arabic reader reads wins over an English reader's guess");
Check(TranslateRules.Into("en", "other") == "ar" && TranslateRules.Into("ar", "other") == "en" && TranslateRules.Into("fr", "other") == "ar" && TranslateRules.Into("fr", "en") == "en", "what it becomes");
Check(TranslateRules.Steps("fr", "ar") is ["fr-en", "en-ar"] && TranslateRules.Steps("ar", "en") is ["ar-en"] && TranslateRules.Steps("en", "en") is [], "the steps");
Check(TranslateRules.Packs("fr", "ar") is ["fr", "ar"] && TranslateRules.Packs("ar", "en") is ["ar"] && TranslateRules.Packs("fr", "en") is ["fr"], "the downloads");
Check(TranslateRules.CodeOf("zh-Hans-CN") == "zh" && TranslateRules.CodeOf("en-GB") == "en", "Windows' names of languages");

// The place of the answer
var screen = (-1920, 0, 1920, 1080);
Check(TranslateRules.Place((-1000, 100, 300, 50), screen, 480, 300, 10) == (-1000, 160), "under what was chosen");
Check(TranslateRules.Place((-1000, 900, 300, 100), screen, 480, 300, 10) == (-1000, 590), "over it at the bottom of the screen");
Check(TranslateRules.Place((-1900, 100, 300, 900), screen, 480, 300, 10) == (-1590, 100), "beside something tall");
Check(TranslateRules.Place((-100, 100, 90, 50), screen, 480, 300, 10) == (-490, 160), "never off the screen", TranslateRules.Place((-100, 100, 90, 50), screen, 480, 300, 10));
Check(TranslateRules.Place((-1920, 0, 1920, 1080), screen, 480, 300, 10) == (-490, 770), "in the corner for a whole screen");

// Pictures
var plain = new byte[300 * 100 * 4];
for (var i = 0; i < plain.Length; i += 4) (plain[i], plain[i + 1], plain[i + 2], plain[i + 3]) = (10, 120, 250, 255);
var (small, sw, sh) = TranslateRules.Fit(plain, 300, 100, 150);
Check((sw, sh) == (150, 50) && small.Length == 150 * 50 * 4 && small[0] == 10 && small[^2] == 250, "a big picture is made smaller", $"{sw} x {sh}");
Check(ReferenceEquals(TranslateRules.Fit(plain, 300, 100, 300).Pixels, plain), "a small one stays as it is");

// Codes: drawn on a screen, then read
(byte[], int, int) Screen(int width, int height, byte back, params (string Text, int X, int Y, int Dot, bool Dark)[] codes)
{
    var p = new byte[width * height * 4];
    Array.Fill(p, back);
    foreach (var (text, left, top, dot, dark) in codes)
    {
        using var data = new QRCodeGenerator().CreateQrCode(text, QRCodeGenerator.ECCLevel.M, forceUtf8: true);
        var m = data.ModuleMatrix;
        for (var y = 0; y < m.Count * dot; y++)
            for (var x = 0; x < m.Count * dot; x++)
                p.AsSpan(((top + y) * width + left + x) * 4, 3).Fill(m[y / dot][x / dot] != dark ? (byte)20 : (byte)240);
    }
    return (p, width, height);
}
List<CodeReader.Code> Read((byte[] P, int W, int H) s, bool whole = true) => CodeReader.Read(s.P, s.W, s.H, whole);
var clock = System.Diagnostics.Stopwatch.StartNew();
var one = Read(Screen(2560, 1440, 40, ("https://example.com/شاي?a=1", 1500, 700, 5, false)));
Check(one is [{ Kind: "link" }] && one[0].Text == "https://example.com/شاي?a=1", "a code on a big dark screen", $"{one.Count} in {clock.ElapsedMilliseconds} ms");
var two = Read(Screen(1920, 1080, 250, ("https://one.example", 200, 200, 4, false), ("second", 1400, 600, 6, false)));
Check(two.Count == 2, "two codes at once", two.Count);
Check(Read(Screen(1920, 1080, 20, ("dark mode", 900, 300, 5, true))) is [{ Text: "dark mode" }], "light on dark");
Check(Read(Screen(120, 120, 255, ("tiny", 20, 20, 2, false)), false) is [{ Text: "tiny" }], "a tiny one");
clock.Restart();
Check(Read(Screen(3840, 2160, 90)) is [], $"nothing on an empty 4K screen ({clock.ElapsedMilliseconds} ms)");

// What a code says
CodeReader.Code Of(string text) => CodeReader.Describe(text);
string Field(CodeReader.Code c, string name) => c.Fields.FirstOrDefault(f => f.Name == name).Value ?? "";
Check(Of("https://github.com/x") is { Kind: "link", Link: "https://github.com/x" } g && Field(g, "Opens") == "github.com" && Field(g, "Careful") == "", "a link");
Check(Field(Of("https://paypal.com@evil.example/x"), "Opens") == "evil.example" && Field(Of("https://paypal.com@evil.example/x"), "Careful") != "", "a link that hides its site");
Check(Field(Of("https://аpple.com"), "Opens").StartsWith("xn--") && Field(Of("https://аpple.com"), "Careful") != "", "a link with letters that only look usual");
Check(Of("www.example.com") is { Link: "https://www.example.com/" }, "an address without https");
foreach (var bad in new[] { "javascript:alert(1)", "file:///c:/windows/system32/calc.exe", "ms-settings:display", "steam://run/1", "data:text/html,x" }) Check(Of(bad) is { Kind: "text", Link: null }, $"{bad} is never opened");
var wifi = Of(@"WIFI:T:WPA;S:My \;home;P:pa\:ss\\word;;");
Check(wifi is { Kind: "wifi", Copy: @"pa:ss\word" } && Field(wifi, "Name") == "My ;home", "Wi-Fi", wifi.Copy);
Check(Of("mailto:a@b.example?subject=Hi%20you") is { Kind: "email", Copy: "a@b.example", Link: "mailto:a@b.example?subject=Hi%20you" }, "mail", Of("mailto:a@b.example?subject=Hi%20you").Link);
Check(Of("geo:24.7136,46.6753") is { Kind: "place" } p && p.Link!.EndsWith("24.7136%2C46.6753"), "a place");
Check(Of("otpauth://totp/x?secret=ABC") is { Kind: "login", Link: null }, "a sign-in secret");
var card = Of("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Sara Ali\r\nTEL;TYPE=CELL:+966 50\r\nitem1.EMAIL:s@a.example\r\nEND:VCARD");
Check(card.Kind == "contact" && Field(card, "Name") == "Sara Ali" && Field(card, "Phone") == "+966 50" && Field(card, "Email") == "s@a.example", "a contact");
Check(CodeReader.Describe("6281007000000", square: false) is { Kind: "product" }, "a barcode");

// The real download, and the same again without the network
if (!args.Contains("--offline"))
{
    var folder = Directory.CreateTempSubdirectory("grim-translate").FullName;
    try
    {
        var packs = new TranslatePacks(folder);
        Directory.CreateDirectory(Path.Combine(folder, "tr-en-00000000"));
        double last = 0;
        var forward = true;
        Check(!packs.Ready("tr") && packs.Ready("en") && packs.Address("tr-en") is null && TranslatePacks.Megabytes("tr") == 16, "nothing is here at first", TranslatePacks.Megabytes("tr"));
        await packs.FetchAsync(["tr"], v => { forward &= v >= last; last = v; }, default);
        Check(packs.Ready("tr") && forward && last == 1 && packs.Address("tr-en")!.StartsWith("https://grim-translate.example/tr-en-"), "Turkish is fetched and checked", last);
        Check(Directory.GetDirectories(folder).Length == 1, "the older build is gone");
        packs.Remove("tr");
        Check(!packs.Ready("tr"), "and removed again");
        Check(TranslateRules.Languages.Where(l => l.Code != "en").All(l => TranslatePacks.Megabytes(l.Code) > 10), "every language has a download");
    }
    finally { Directory.Delete(folder, recursive: true); }
}

Console.WriteLine(failed == 0 ? "All good" : $"{failed} failed");
return failed == 0 ? 0 : 1;
