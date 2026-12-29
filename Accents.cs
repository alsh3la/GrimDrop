using Windows.UI;

namespace Drop;

/// The accent colours for the parts of Grim that aren't web pages (the Shelf). The pages have theirs in Web\accents.css.
public static class Accents
{
    public const string Default = "violet";

    private static readonly Dictionary<string, Color> Fills = new()
    {
        [Default] = Rgb(0x77, 0x52, 0xF2),
        ["blue"] = Rgb(0x2B, 0x6B, 0xE0),
        ["teal"] = Rgb(0x0D, 0x7C, 0x80),
        ["green"] = Rgb(0x24, 0x80, 0x3F),
        ["orange"] = Rgb(0xB4, 0x53, 0x0F),
        ["pink"] = Rgb(0xC7, 0x36, 0x7F),
        ["graphite"] = Rgb(0x67, 0x64, 0x77),
    };

    /// A name Grim knows; anything else is the default.
    public static string Known(string? name) => name is not null && Fills.ContainsKey(name) ? name : Default;

    /// The fill colour, dark enough for white text.
    public static Color Fill(string? name) => Fills[Known(name)];

    private static Color Rgb(byte r, byte g, byte b) => Color.FromArgb(255, r, g, b);
}
