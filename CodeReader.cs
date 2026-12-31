using System.Globalization;
using ZXing;
using ZXing.Common;
using ZXing.Multi;
using ZXing.Multi.QrCode;

namespace Drop;

/// Finds QR codes and barcodes in a picture (ZXing.Net), and tells what is in them. Nothing leaves the PC, and nothing is opened from here.
public static class CodeReader
{
    /// What a code holds, ready to show. Link is only a web or mail address that is safe to hand to the browser. Copy is the useful part, such as a Wi-Fi password.
    public sealed record Code(string Kind, string Title, string Text, string Copy, string? Link, (string Name, string Value)[] Fields);

    private static readonly BarcodeFormat[] Square = [BarcodeFormat.QR_CODE, BarcodeFormat.DATA_MATRIX, BarcodeFormat.AZTEC];
    // Not ITF, MSI and the like: they have no check of their own, so stripes in a picture would become numbers.
    private static readonly BarcodeFormat[] Striped = [BarcodeFormat.EAN_13, BarcodeFormat.EAN_8, BarcodeFormat.UPC_A, BarcodeFormat.UPC_E, BarcodeFormat.CODE_128, BarcodeFormat.CODE_39, BarcodeFormat.PDF_417];

    /// `whole`: the picture is a whole screen, so only square codes count.
    public static List<Code> Read(byte[] bgra, int width, int height, bool whole)
    {
        var found = new Dictionary<string, BarcodeFormat>();
        var light = new RGBLuminanceSource(bgra, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
        var hints = new Dictionary<DecodeHintType, object> { [DecodeHintType.TRY_HARDER] = true, [DecodeHintType.POSSIBLE_FORMATS] = (whole ? Square : [.. Square, .. Striped]).ToList() };

        void Look(LuminanceSource source)
        {
            foreach (Binarizer dots in new Binarizer[] { new HybridBinarizer(source), new GlobalHistogramBinarizer(source) })
            {
                var picture = new BinaryBitmap(dots);
                void Keep(Func<Result[]?> read)
                {
                    try { foreach (var r in read() ?? []) if (!string.IsNullOrEmpty(r.Text)) found.TryAdd(r.Text, r.BarcodeFormat); }
                    catch (Exception ex) when (ex is ReaderException or IndexOutOfRangeException or ArgumentException or InvalidOperationException) { Log.Quiet(ex); }
                }
                Keep(() => new QRCodeMultiReader().decodeMultiple(picture, hints));
                if (found.Count == 0) Keep(() => new GenericMultipleBarcodeReader(new MultiFormatReader()).decodeMultiple(picture, hints));
                if (found.Count > 0) return;
            }
        }

        Look(light);
        if (found.Count == 0) Look(light.invert());                     // light codes on dark
        // A tiny one: twice as large.
        if (found.Count == 0 && width <= 700 && height <= 700)
        {
            var (big, w, h) = Double(bgra, width, height);
            light = new RGBLuminanceSource(big, w, h, RGBLuminanceSource.BitmapFormat.BGRA32);
            Look(light);
        }
        return [.. found.Select(f => Describe(f.Key, Square.Contains(f.Value)))];
    }

    /// Twice as large, with a white edge for codes that were chosen too tightly.
    private static (byte[], int, int) Double(byte[] from, int width, int height)
    {
        const int edge = 24;
        int w = width * 2 + edge * 2, h = height * 2 + edge * 2;
        var to = new byte[w * h * 4];
        Array.Fill(to, (byte)255);
        for (var y = 0; y < height * 2; y++)
            for (var x = 0; x < width * 2; x++)
                from.AsSpan((y / 2 * width + x / 2) * 4, 4).CopyTo(to.AsSpan(((y + edge) * w + x + edge) * 4));
        return (to, w, h);
    }

    // MARK: What it says

    public static Code Describe(string text, bool square = true)
    {
        var t = text.Trim();
        bool Is(string start) => t.StartsWith(start, StringComparison.OrdinalIgnoreCase);
        if (!square) return new("product", "Barcode", t, t, null, []);

        if ((Is("http://") || Is("https://") || Is("www.")) && Uri.TryCreate(Is("www.") ? "https://" + t : t, UriKind.Absolute, out var web) && web.Host != "")
        {
            // The real name of the site: letters from another alphabet can look just like the usual ones, and what stands before an @ isn't the site.
            var fields = new List<(string, string)> { ("Opens", web.IdnHost) };
            if (web.UserInfo != "") fields.Add(("Careful", "the address has a name in front of the site"));
            else if (web.IdnHost.Contains("xn--")) fields.Add(("Careful", $"the site's name has unusual letters: {web.Host}"));
            else if (web.Scheme == "http") fields.Add(("Careful", "the connection isn't encrypted"));
            return new("link", "Link", t, t, web.AbsoluteUri, [.. fields]);
        }
        if (Is("WIFI:"))
        {
            var parts = Parts(t[5..]);
            string name = parts.GetValueOrDefault("S", ""), password = parts.GetValueOrDefault("P", "");
            var kind = parts.GetValueOrDefault("T", "").ToUpperInvariant();
            return new("wifi", "Wi-Fi network", t, password == "" ? name : password, null,
                [("Name", name), .. password == "" ? new[] { ("Password", "none") } : [("Password", password)], .. kind is "" or "NOPASS" ? Array.Empty<(string, string)>() : [("Security", kind == "SAE" ? "WPA3" : kind)]]);
        }
        if (Is("mailto:") || Is("MATMSG:"))
        {
            string to, subject;
            if (Is("MATMSG:")) { var p = Parts(t[7..]); (to, subject) = (p.GetValueOrDefault("TO", ""), p.GetValueOrDefault("SUB", "")); }
            else
            {
                var at = t.IndexOf('?');
                to = Uri.UnescapeDataString(at < 0 ? t[7..] : t[7..at]);
                subject = at < 0 ? "" : t[(at + 1)..].Split('&').Where(p => p.StartsWith("subject=", StringComparison.OrdinalIgnoreCase)).Select(p => Uri.UnescapeDataString(p[8..])).FirstOrDefault("");
            }
            return new("email", "Email address", t, to, to.Contains('@') ? "mailto:" + Uri.EscapeDataString(to).Replace("%40", "@") + (subject == "" ? "" : "?subject=" + Uri.EscapeDataString(subject)) : null,
                [("To", to), .. subject == "" ? Array.Empty<(string, string)>() : [("Subject", subject)]]);
        }
        if (Is("tel:")) return new("phone", "Phone number", t, t[4..], null, [("Number", t[4..])]);
        if (Is("sms:") || Is("smsto:"))
        {
            var rest = t[(t.IndexOf(':') + 1)..].Split([':', '?'], 2);
            return new("phone", "Text message", t, rest[0], null, [("To", rest[0]), .. rest.Length > 1 ? [("Message", Uri.UnescapeDataString(rest[1].StartsWith("body=", StringComparison.OrdinalIgnoreCase) ? rest[1][5..] : rest[1]))] : Array.Empty<(string, string)>()]);
        }
        if (Is("geo:"))
        {
            var place = t[4..].Split(['?', ';'])[0].Split(',');
            if (place.Length >= 2 && double.TryParse(place[0], CultureInfo.InvariantCulture, out var north) && double.TryParse(place[1], CultureInfo.InvariantCulture, out var east))
            {
                var at = string.Create(CultureInfo.InvariantCulture, $"{north},{east}");
                return new("place", "Place", t, at, "https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(at), [("At", at)]);
            }
        }
        if (Is("otpauth:")) return new("login", "Sign-in code for an authenticator app", t, t, null, [("Careful", "this is a secret key. Scan it with your phone's authenticator app instead.")]);
        if (Is("BEGIN:VCARD") || Is("MECARD:"))
        {
            var fields = new List<(string, string)>();
            if (Is("MECARD:"))
            {
                var p = Parts(t[7..]);
                foreach (var (key, name) in new[] { ("N", "Name"), ("TEL", "Phone"), ("EMAIL", "Email"), ("ORG", "Company"), ("URL", "Website") })
                    if (p.GetValueOrDefault(key) is { Length: > 0 } v) fields.Add((name, key == "N" ? string.Join(' ', v.Split(',').Reverse().Select(s => s.Trim())) : v));
            }
            else
                foreach (var line in t.ReplaceLineEndings("\n").Replace("\n ", "").Split('\n'))
                {
                    var at = line.IndexOf(':');
                    if (at < 0) continue;
                    var name = line[..at].Split(';')[0].Split('.')[^1].ToUpperInvariant() switch { "FN" => "Name", "TEL" => "Phone", "EMAIL" => "Email", "ORG" => "Company", "URL" => "Website", _ => null };
                    if (name is not null && line[(at + 1)..].Trim().Trim(';') is { Length: > 0 } value) fields.Add((name, value.Replace("\\,", ",").Replace("\\;", ";").Replace("\\n", " ")));
                }
            return new("contact", "Contact", t, string.Join('\n', fields.Select(f => f.Item2)), null, [.. fields]);
        }
        return new("text", "Text", t, t, null, []);
    }

    /// "S:My home;T:WPA;P:a\;b;;" where a backslash keeps the next character.
    private static Dictionary<string, string> Parts(string text)
    {
        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var now = new System.Text.StringBuilder();
        string? key = null;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length) now.Append(text[++i]);
            else if (text[i] == ':' && key is null) { key = now.ToString().Trim(); now.Clear(); }
            else if (text[i] == ';') { if (key is not null) parts.TryAdd(key, now.ToString()); key = null; now.Clear(); }
            else now.Append(text[i]);
        }
        if (key is not null) parts.TryAdd(key, now.ToString());
        return parts;
    }
}
