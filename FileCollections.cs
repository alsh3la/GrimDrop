namespace Drop;

/// A saved filter. Files show up in it by themselves; nothing is moved or copied.
public sealed class FileCollection
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "folder";
    /// On the Files overview.
    public bool Pinned { get; set; }
    public bool Any { get; set; }
    public List<FileTest> Tests { get; set; } = [];

    public FileRule Rule => new(Any, Tests);

    public static List<FileCollection> ReadyMade(string downloads) =>
    [
        new() { Id = "week", Name = "Added this week", Icon = "clock", Pinned = true, Tests = [new("age", "less", "7")] },
        new() { Id = "phone", Name = "From your devices this month", Icon = "phone", Pinned = true, Tests = [new("device", "is", ""), new("age", "less", "30")] },
        new() { Id = "big", Name = "Larger than 1 GB", Icon = "chip", Pinned = true, Tests = [new("size", "more", "1000")] },
        new() { Id = "installers", Name = "Old installers in Downloads", Icon = "wrench", Tests = [new("kind", "is", "app"), new("folder", "is", downloads), new("age", "more", "30")] },
        new() { Id = "documents", Name = "Recent documents", Icon = "book", Tests = [new("kind", "is", "document"), new("age", "less", "30")] },
    ];

    private static readonly HashSet<string> Whats = ["kind", "folder", "size", "age", "name", "device", "length", "tag", "favorite"];

    /// From the page: only what the editor can make.
    public static FileRule Clean(bool any, IEnumerable<FileTest> tests) =>
        new(any, tests.Where(t => Whats.Contains(t.What) && t.Is is "is" or "not" or "more" or "less").Take(20).ToList());
}
