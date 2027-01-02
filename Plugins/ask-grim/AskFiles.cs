using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using Word = UglyToad.PdfPig.Content.Word;

namespace Drop;

/// Reads the person's files as text for the AI: PDF, Word, Excel, PowerPoint and plain text. Files are only read, and nothing of them leaves this PC.
public static partial class AskFiles
{
    private static readonly string[] Plain = [".txt", ".md", ".csv", ".log", ".json", ".xml", ".srt", ".ini", ".yml", ".yaml", ".html", ".htm", ".rtf"];
    public static readonly string[] Types = [".pdf", ".docx", ".xlsx", ".pptx", .. Plain];
    private const long MostBytes = 80_000_000, MostInside = 30_000_000;
    private const int MostText = 600_000, MostPages = 400, MostFiles = 40_000;

    // MARK: Which file

    /// What to read for a question such as "summarize the insurance PDF from last week": the arguments of read_file. Null when no file is meant.
    public static JsonObject? Wanted(string question)
    {
        if (FullPath().Match(question) is { Success: true } path && Types.Contains(Path.GetExtension(path.Value).ToLowerInvariant())) return new() { ["words"] = path.Value };
        if (!Reads().IsMatch(question) || About().IsMatch(question)) return null;
        var named = Named().Match(question);
        if (!named.Success && !Noun().IsMatch(question)) return null;
        var a = new JsonObject { ["words"] = named.Success ? named.Value.Trim() : string.Join(' ', Regex.Matches(question, @"[\p{L}\p{M}\p{N}#+_-]+").Select(m => m.Value).Where(w => !AskChat.IsFiller(w) && !Filler().IsMatch(w))) };
        var type = named.Success ? "" : Pdf().IsMatch(question) ? "pdf" : WordFile().IsMatch(question) ? "docx" : Excel().IsMatch(question) ? "xlsx" : Slides().IsMatch(question) ? "pptx" : "";
        if (type != "") a["type"] = type;
        var days = Today().IsMatch(question) ? 1 : Yesterday().IsMatch(question) ? 2 : Week().IsMatch(question) ? 8 : Month().IsMatch(question) ? 32 : 0;
        if (days > 0) a["days"] = days;
        if (a["words"]!.ToString() == "" && AskChat.IsNewest(question)) a["newest"] = true;
        return a;
    }

    /// Where people keep documents. Not the whole drive: that takes long, and has other people's things.
    public static IEnumerable<string> Folders()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { Downloads() ?? Path.Combine(home, "Downloads"), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// The files that fit, the best first: with the most of the words in the name, then the newest.
    public static List<FileInfo> Find(IEnumerable<string> folders, string words, string type, int days, DateTime now)
    {
        if (words.Length > 3 && Path.IsPathFullyQualified(words)) return File.Exists(words) ? [new FileInfo(words)] : [];
        var ext = Types.FirstOrDefault(t => words.EndsWith(t, StringComparison.OrdinalIgnoreCase));
        if (ext is not null) words = words[..^ext.Length];
        var want = Roots(words);
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
        return [.. folders.SelectMany(f => new DirectoryInfo(f).EnumerateFiles("*", options)).Take(MostFiles)
            .Where(f => Types.Contains(f.Extension.ToLowerInvariant()) && (ext is null || f.Extension.Equals(ext, StringComparison.OrdinalIgnoreCase)) && (type == "" || f.Extension.Equals("." + type, StringComparison.OrdinalIgnoreCase)))
            .Where(f => days <= 0 || Later(f) >= now.AddDays(-days))
            .Select(f => (File: f, Score: Roots(Path.GetFileNameWithoutExtension(f.Name)).Count(want.Contains)))
            .Where(x => want.Count == 0 || x.Score * 2 >= want.Count)
            .OrderByDescending(x => x.Score).ThenByDescending(x => Later(x.File)).DistinctBy(x => x.File.FullName).Take(6).Select(x => x.File)];
    }
    /// A download keeps the date it was made; when it came here is when it was created.
    private static DateTime Later(FileInfo f) => f.LastWriteTime > f.CreationTime ? f.LastWriteTime : f.CreationTime;
    private static HashSet<string> Roots(string s) => AskMemory.Roots(s.Replace('_', ' ').Replace('-', ' ').Replace('.', ' '));

    // MARK: What is in it

    public static string Read(string path)
    {
        var size = new FileInfo(path).Length;
        if (size > MostBytes) throw new InvalidOperationException("That file is larger than 80 MB.");
        // Another program may have it open.
        using var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var text = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".pdf" => ReadPdf(from),
            ".docx" => Office(from, n => n == "word/document.xml", "p"),
            ".pptx" => Office(from, n => Regex.IsMatch(n, @"^ppt/slides/slide\d+\.xml$"), "p"),
            ".xlsx" => Sheets(from),
            ".html" or ".htm" => Internet.Article(Letters(from)),
            ".rtf" => Rtf().Replace(Letters(from), " "),
            _ => Letters(from),
        };
        text = text.Replace("\0", "").Trim();
        return text.Length > MostText ? text[..MostText] : text;
    }

    private static string Letters(Stream from)
    {
        var all = new byte[Math.Min(from.Length, 4_000_000)];
        from.ReadExactly(all);
        if (all.Length > 1 && ((all[0] == 0xff && all[1] == 0xfe) || (all[0] == 0xfe && all[1] == 0xff))) return (all[0] == 0xff ? Encoding.Unicode : Encoding.BigEndianUnicode).GetString(all, 2, all.Length - 2);
        try { return new UTF8Encoding(false, true).GetString(all); }
        catch (DecoderFallbackException) when (from.Length <= all.Length) { return CodePagesEncodingProvider.Instance.GetEncoding(1256)!.GetString(all); }       // older Arabic files
        catch (DecoderFallbackException) { return Encoding.UTF8.GetString(all); }
    }

    /// Word and PowerPoint: the paragraphs of the parts that have the words.
    private static string Office(Stream from, Func<string, bool> part, string paragraph)
    {
        using var zip = new ZipArchive(from, ZipArchiveMode.Read);
        var s = new StringBuilder();
        foreach (var entry in zip.Entries.Where(e => part(e.FullName)).OrderBy(e => e.FullName.Length).ThenBy(e => e.FullName, StringComparer.Ordinal))
        {
            using var x = Xml(entry);
            while (s.Length < MostText && x.Read())
            {
                if (x.NodeType == XmlNodeType.EndElement && x.LocalName == paragraph) s.Append('\n');
                else if (x.NodeType == XmlNodeType.Element && x.LocalName is "tab" or "br") s.Append(' ');
                else if (x.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace) s.Append(x.Value);
            }
            s.Append('\n');
        }
        return Blank().Replace(s.ToString(), "\n");
    }

    private static string Sheets(Stream from)
    {
        using var zip = new ZipArchive(from, ZipArchiveMode.Read);
        var words = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } shared)
        {
            using var x = Xml(shared);
            var one = new StringBuilder();
            while (x.Read())
            {
                if (x.NodeType == XmlNodeType.Text) one.Append(x.Value);
                else if (x.NodeType == XmlNodeType.EndElement && x.LocalName == "si") { words.Add(one.ToString()); one.Clear(); }
            }
        }
        var s = new StringBuilder();
        foreach (var sheet in zip.Entries.Where(e => Regex.IsMatch(e.FullName, @"^xl/worksheets/sheet\d+\.xml$")).OrderBy(e => e.FullName.Length).ThenBy(e => e.FullName, StringComparer.Ordinal).Take(8))
        {
            using var x = Xml(sheet);
            var (type, row) = ("", new List<string>());
            while (s.Length < MostText && x.Read())
            {
                if (x.NodeType == XmlNodeType.Element && x.LocalName == "c") type = x.GetAttribute("t") ?? "";
                else if (x.NodeType == XmlNodeType.Text) row.Add(type == "s" && int.TryParse(x.Value, out var n) && n >= 0 && n < words.Count ? words[n] : x.Value);
                else if (x.NodeType == XmlNodeType.EndElement && x.LocalName == "row") { if (row.Count > 0) s.AppendJoin(" | ", row).Append('\n'); row.Clear(); }
            }
            s.Append('\n');
        }
        return s.ToString();
    }

    private static XmlReader Xml(ZipArchiveEntry entry)
    {
        if (entry.Length > MostInside) throw new InvalidOperationException("That file has too much in it.");
        return XmlReader.Create(entry.Open(), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true });
    }

    /// The reader for PDF files is inside the add-on's own file: Grim loads nothing beside it.
    private static readonly Lazy<bool> Pdfs = new(() =>
    {
        var mine = typeof(AskFiles).Assembly;
        if (AssemblyLoadContext.GetLoadContext(mine) is { } home) home.Resolving += (at, name) =>
        {
            using var dll = mine.GetManifestResourceStream($"lib/{name.Name}.dll");
            return dll is null ? null : at.LoadFromStream(dll);
        };
        return true;
    });

    private static string ReadPdf(Stream from) { _ = Pdfs.Value; return PdfText(from); }

    [MethodImpl(MethodImplOptions.NoInlining)]                       // not looked at before the reader can be found
    private static string PdfText(Stream from)
    {
        PdfDocument pdf;
        try { pdf = PdfDocument.Open(from); }
        catch (Exception ex) { throw new InvalidOperationException(ex.GetType().Name.Contains("Encrypt") ? "That PDF has a password." : "That PDF is damaged, or of a kind that Grim can't read.", ex); }
        using (pdf)
        {
            var s = new StringBuilder();
            for (var n = 1; n <= Math.Min(pdf.NumberOfPages, MostPages) && s.Length < MostText; n++)
            {
                try { Lines(pdf.GetPage(n), s); } catch (Exception ex) { Log.Quiet(ex); }       // one bad page
                s.Append('\n');
            }
            return s.ToString();
        }
    }

    /// The lines from top to bottom, each in its own direction: a PDF only says where every letter stands, so Arabic would come out backwards.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Lines(Page page, StringBuilder s)
    {
        var line = new List<Word>();
        double at = 0, high = 0;
        void End()
        {
            if (line.Count == 0) return;
            var arabic = line.Sum(w => w.Text.Count(IsArabic)) * 2 > line.Sum(w => w.Text.Count(char.IsLetter));
            s.AppendJoin(' ', (arabic ? line.OrderByDescending(w => w.BoundingBox.Right) : line.OrderBy(w => w.BoundingBox.Left)).Select(Letters)).Append('\n');
            line.Clear();
        }
        foreach (var w in page.GetWords().Where(w => w.Text.Trim().Length > 0).OrderByDescending(w => w.BoundingBox.Bottom))
        {
            if (line.Count > 0 && at - w.BoundingBox.Bottom > Math.Max(2, high * .5)) End();
            if (line.Count == 0) (at, high) = (w.BoundingBox.Bottom, w.BoundingBox.Height);
            line.Add(w);
        }
        End();

        static string Letters(Word w) => w.Text.Any(IsArabic)
            ? string.Concat(w.Letters.OrderByDescending(l => l.BoundingBox.Left).Select(l => l.Value)).Normalize(NormalizationForm.FormKC)
            : w.Text;
    }
    private static bool IsArabic(char c) => c is >= '\u0600' and <= '\u06ff' or >= '\ufb50' and <= '\ufdff' or >= '\ufe70' and <= '\ufefe';

    /// Long texts in parts that fit, cut between lines.
    public static List<string> Parts(string text, int size, int most)
    {
        var parts = new List<string>();
        for (var i = 0; i < text.Length && parts.Count < most;)
        {
            var end = Math.Min(text.Length, i + size);
            if (end < text.Length && text.LastIndexOf('\n', end - 1, size / 4) is > 0 and var cut) end = cut + 1;
            parts.Add(text[i..end]);
            i = end;
        }
        return parts;
    }

    // MARK: Windows

    /// The text that was copied, or null.
    public static string? Copied()
    {
        if (!OperatingSystem.IsWindows()) return null;
        for (var n = 0; n < 5; n++, Thread.Sleep(30))
        {
            if (!OpenClipboard(0)) continue;                  // another program has it for a moment
            try
            {
                var at = GetClipboardData(13);
                if (at == 0) return null;
                var text = GlobalLock(at);
                if (text == 0) return null;
                try { return Marshal.PtrToStringUni(text); } finally { GlobalUnlock(at); }
            }
            finally { CloseClipboard(); }
        }
        return null;
    }

    private static string? Downloads()
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, 0, out var at) != 0) return null;
        try { return Marshal.PtrToStringUni(at); } finally { Marshal.FreeCoTaskMem(at); }
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint at);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint at);
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid which, uint flags, nint user, out nint path);

    [GeneratedRegex(@"[A-Za-z]:\\[^""<>|\n]+?\.[A-Za-z]{2,5}(?![\w.])")] private static partial Regex FullPath();
    [GeneratedRegex(@"[\p{L}\p{N}_()-]+(?:\.[\p{L}\p{N}_()-]+)*\.(?:pdf|docx|xlsx|pptx|txt|md|csv|log|rtf)\b", RegexOptions.IgnoreCase)] private static partial Regex Named();
    [GeneratedRegex(@"\b(summari[sz]e|summary|sum up|explain|read|go through|(main|key) points?|what (does|do|is|are|did)|what['’]?s)\b|لخص|لخّص|ملخص|تلخيص|اختصر|اشرح|اقرأ|اقرا|النقاط|وش (في|مكتوب)|ماذا (في|يقول)|ايش (في|مكتوب)", RegexOptions.IgnoreCase)] private static partial Regex Reads();
    [GeneratedRegex(@"\b(file|document|pdf|docx|word (file|doc)|excel|spreadsheet|xlsx|powerpoint|presentation|pptx|slides)\b|ملف|مستند|وورد|اكسل|إكسل|بوربوينت|عرض تقديمي|بي دي اف", RegexOptions.IgnoreCase)] private static partial Regex Noun();
    /// About files as such, or what Grim does in another way.
    [GeneratedRegex(@"\bwhat (is|are) (an? )?(pdfs?|docx|xlsx|files?|excel|powerpoint|word)\b|\b(files|pdfs|documents)\b|\b(newest|latest|biggest|largest) file in\b|\bhow (to|do|can)\b|ملفات|كيف", RegexOptions.IgnoreCase)] private static partial Regex About();
    [GeneratedRegex(@"^(file|document|doc|docx|pdf|excel|spreadsheet|xlsx|powerpoint|presentation|pptx|slides|word|called|named|name|choose|pick|downloaded|download|downloads|saved|got|received|folder|desktop|documents|today|yesterday|week|month|days?|main|key|points?|through|go|did|which|was|ملف|الملف|ملفي|مستند|المستند|وورد|الوورد|اكسل|إكسل|بي|دي|اف|اللي|الي|الذي|حملته|نزلته|اسمه|اليوم|امس|أمس|الاسبوع|الأسبوع|الشهر|الماضي|التنزيلات|المكتب|النقاط|المهمة|المهمه|مكتوب|يقول|ماذا|اختاره|أختاره|اختار)$", RegexOptions.IgnoreCase)] private static partial Regex Filler();
    [GeneratedRegex(@"\bpdf\b|بي دي اف", RegexOptions.IgnoreCase)] private static partial Regex Pdf();
    [GeneratedRegex(@"\b(docx|word)\b|وورد", RegexOptions.IgnoreCase)] private static partial Regex WordFile();
    [GeneratedRegex(@"\b(excel|xlsx|spreadsheet)\b|اكسل|إكسل", RegexOptions.IgnoreCase)] private static partial Regex Excel();
    [GeneratedRegex(@"\b(powerpoint|pptx|slides|presentation)\b|بوربوينت|عرض تقديمي", RegexOptions.IgnoreCase)] private static partial Regex Slides();
    [GeneratedRegex(@"\btoday\b|اليوم", RegexOptions.IgnoreCase)] private static partial Regex Today();
    [GeneratedRegex(@"\byesterday\b|أمس|امس", RegexOptions.IgnoreCase)] private static partial Regex Yesterday();
    [GeneratedRegex(@"\bweek\b|الأسبوع|الاسبوع", RegexOptions.IgnoreCase)] private static partial Regex Week();
    [GeneratedRegex(@"\bmonth\b|الشهر", RegexOptions.IgnoreCase)] private static partial Regex Month();
    [GeneratedRegex(@"\\[a-z]+-?\d* ?|[{}]|\\\*")] private static partial Regex Rtf();
    [GeneratedRegex(@"\n\s*\n+")] private static partial Regex Blank();
}
