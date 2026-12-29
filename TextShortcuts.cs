using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Drop;

/// Text shortcuts: ";mail" becomes a whole address in any app. The list, its rules, and what a shortcut turns into.
/// The keyboard is TextShortcutKeys.cs. Knows nothing about Windows: tests\shortcuts runs this file anywhere.
public sealed class TextShortcuts
{
    public const int MostItems = 300, LongestKeys = 24, LongestText = 5000;

    public sealed class Item
    {
        public string Keys { get; set; } = "";
        public string Text { get; set; } = "";
    }

    private sealed class Saved
    {
        public bool On { get; set; } = true;
        public List<Item> Items { get; set; } = [];
    }

    private readonly string _file;
    private readonly Saved _saved;

    public TextShortcuts(string file)
    {
        _file = file;
        try { _saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) ?? new(); }
        catch { _saved = new(); }
        // A file edited by hand, or from a backup: only what could have been made here.
        List<Item> good = [];
        foreach (var item in _saved.Items ?? [])
            if (item is not null && good.Count < MostItems && Problem(item.Keys, item.Text, good) is null) good.Add(item);
        _saved.Items = good;
    }

    public event Action? Changed;
    public IReadOnlyList<Item> Items => _saved.Items;

    public bool On
    {
        get => _saved.On;
        set { _saved.On = value; Save(); }
    }

    /// Adds a shortcut, or changes the one that was called `old`. Returns what is wrong with it, or null.
    public string? Put(string? old, string keys, string text)
    {
        keys = keys.Trim();
        text = text.ReplaceLineEndings("\n");
        var others = _saved.Items.Where(i => i.Keys != old).ToList();
        if (Problem(keys, text, others) is { } problem) return problem;
        if (others.Count >= MostItems) return $"There can be {MostItems} shortcuts at most.";
        // A new list, not a change in this one: the keyboard thread may be reading it.
        _saved.Items = [.. others.Append(new Item { Keys = keys, Text = text }).OrderBy(i => i.Keys, StringComparer.OrdinalIgnoreCase)];
        Save();
        return null;
    }

    public void Remove(string keys)
    {
        _saved.Items = _saved.Items.Where(i => i.Keys != keys).ToList();
        Save();
    }

    /// It starts with a symbol so that ordinary words never set it off, and none may hide inside another,
    /// because a shortcut works the moment its last letter is typed.
    public static string? Problem(string? keys, string? text, IReadOnlyCollection<Item> others)
    {
        if (string.IsNullOrEmpty(keys) || keys.Length < 2) return "Type a symbol and at least one more letter, such as ;mail.";
        if (keys.Length > LongestKeys) return $"A shortcut can have {LongestKeys} letters at most.";
        if (keys.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || char.IsSurrogate(c))) return "A shortcut can't have spaces or emoji.";
        if (!char.IsPunctuation(keys[0]) && !char.IsSymbol(keys[0])) return "Start it with a symbol, such as ; or /, so it doesn't go off in ordinary words.";
        if (string.IsNullOrEmpty(text)) return "Type the text it becomes.";
        if (text.Length > LongestText) return $"The text can have {LongestText:N0} letters at most.";
        foreach (var other in others)
        {
            if (other.Keys.Equals(keys, StringComparison.OrdinalIgnoreCase)) return $"{other.Keys} is already a shortcut.";
            if (Hides(other.Keys, keys)) return $"{other.Keys} would go off first. Choose something that doesn't have it inside.";
            if (Hides(keys, other.Keys)) return $"This would go off before {other.Keys}. Choose something that isn't part of it.";
        }
        return null;
    }

    /// `inner` is complete before `outer` is.
    private static bool Hides(string inner, string outer) =>
        outer.IndexOf(inner, StringComparison.OrdinalIgnoreCase) is var at && at >= 0 && at + inner.Length < outer.Length;

    /// What gets typed: {date} and {time} filled in, and how many steps back the cursor goes for {cursor}.
    public static (string Text, int Back) Expand(string text, DateTime now)
    {
        text = text.Replace("{date}", now.ToString("d", CultureInfo.CurrentCulture), StringComparison.OrdinalIgnoreCase)
                   .Replace("{time}", now.ToString("t", CultureInfo.CurrentCulture), StringComparison.OrdinalIgnoreCase);
        const string cursor = "{cursor}";
        var at = text.IndexOf(cursor, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return (text, 0);
        var after = text[(at + cursor.Length)..].Replace(cursor, "", StringComparison.OrdinalIgnoreCase);
        return (text[..at] + after, new StringInfo(after).LengthInTextElements);
    }

    private void Save()
    {
        try
        {
            var temporary = _file + ".new";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_saved));
            File.Move(temporary, _file, overwrite: true);
        }
        catch (Exception ex) { Log.Error("shortcuts", "Couldn't save", ex); }
        Changed?.Invoke();
    }

    /// The last few letters typed, only in memory, and only as many as the longest shortcut has.
    public sealed class Typed
    {
        private readonly StringBuilder _last = new();

        public void Forget() => _last.Clear();
        public void Back() { if (_last.Length > 0) _last.Length--; }

        /// One more letter. Returns the shortcut it completes, if any.
        public Item? Add(char letter, IReadOnlyList<Item> items)
        {
            if (char.IsWhiteSpace(letter) || char.IsControl(letter)) { Forget(); return null; }
            _last.Append(letter);
            if (_last.Length > LongestKeys) _last.Remove(0, _last.Length - LongestKeys);
            var typed = _last.ToString();
            Item? best = null;
            foreach (var item in items)
                if (typed.EndsWith(item.Keys, StringComparison.OrdinalIgnoreCase) && item.Keys.Length > (best?.Keys.Length ?? 0)) best = item;
            if (best is not null) Forget();
            return best;
        }
    }
}
