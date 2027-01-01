using System.Text.RegularExpressions;

namespace Drop;

public static partial class Text
{
    private static readonly HashSet<string> Small = [.. "the a an and or to of in on for my me i is are it this that please can you with from at do في من على الى إلى لي يا هل ما و او أو هذا هذه عن".Split(' ')];

    /// Words to compare by: small letters, without the little ones, and Arabic without its marks and article.
    public static IEnumerable<string> Words(string text)
    {
        foreach (Match m in Word().Matches(text.ToLowerInvariant()))
        {
            if (Small.Contains(m.Value)) continue;
            var w = Marks().Replace(m.Value, "").Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ى', 'ي').Replace('ة', 'ه');
            if (w.Length > 4 && w.StartsWith("ال")) w = w[2..];
            if (w.Length > 0) yield return w;
        }
    }

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}#+]+")] private static partial Regex Word();
    [GeneratedRegex(@"[\u064B-\u0652\u0640]")] private static partial Regex Marks();
}
