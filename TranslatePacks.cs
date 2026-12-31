using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace Drop;

/// The translations Grim fetched. They are Firefox's own (Mozilla, MPL-2.0; https://github.com/mozilla/translations), free, and work without internet once they are here.
/// Each file is pinned: a changed one is refused. The program that uses them is Web\translate\engine.js.
public sealed class TranslatePacks(string folder)
{
    private const string From = "https://storage.googleapis.com/moz-fx-translations-data--303e-prod-translations-data/models/";
    private static readonly string[] Names = ["model.bin", "words.bin", "vocab.bin"];

    /// Size is what is downloaded, Hash the SHA-256 of the unpacked file.
    private sealed record Part(string File, int Size, string Hash);
    private sealed record Step(string Pair, string Build, Part[] Parts)
    {
        /// A newer build goes in a folder of its own.
        public string Folder => $"{Pair}-{Parts[0].Hash[..8]}";
    }

    private static readonly Step[] Steps =
    [
        new("ar-en", "experiments-ar-v2.2-split-vocab-aug-nocase_FWFsHyk-SD-j-i9Z-rLj-w",
        [
            new("model.aren.intgemm.alphas.bin.gz", 30454343, "f3888b9db780da4d681aaf987adfcd6ea54f82dd14ed2594b2b7ac7d253b6290"),
            new("lex.50.50.aren.s2t.bin.gz", 2260042, "8aef44303621870863d20a27f3606470dc4677214374ad6ba56c2abe07b4f428"),
            new("vocab.aren.spm.gz", 416700, "51b4ee3f828d10015464523d0b4f5a6c086b0b2a9bde716a581001cf6c260366"),
        ]),
        new("en-ar", "experiments-ar-v2.1-student_C4jFEo1gRkWiAvM13-4hcw",
        [
            new("model.enar.intgemm.alphas.bin.gz", 32224151, "988c78be70a37ae8a63eb8e8ecbef5fc6854522a6f3275a08e2c693e261f8518"),
            new("lex.50.50.enar.s2t.bin.gz", 1633784, "ac28575c27b29839009c67ccadb3968c2bf15638dc077bbfe6b042b4e5506a6c"),
            new("vocab.enar.spm.gz", 418930, "8d93c54aa5e2044c416ec680b5ff9af0227bd698521666e8b1a1ea1b041fbae8"),
        ]),
        new("fr-en", "retrain_hr_EFgIftH_RrCyzl5gjemVNg",
        [
            new("model.fren.intgemm.alphas.bin.gz", 23175075, "15f997bc0d13808b0b0fbd0786e684a3c8a52adcd8071844b76123fdacbf2b90"),
            new("lex.50.50.fren.s2t.bin.gz", 2649934, "87c6752ea908f5f0347c10ac0cf7d80d9c2f4f20c81c90168f3e8230b56d4440"),
            new("vocab.fren.spm.gz", 409706, "783abf3abe075afdf8d85d233994bef2c3a064e935ab1bed946820aff6ac002a"),
        ]),
        new("de-en", "llmaat_pretrain_nllb50m_ZNXyv1GbQsqpuUKBTaQQDw",
        [
            new("model.deen.intgemm.alphas.bin.gz", 31896384, "8e8d6dea65ba238cebd6dd5cf55a461f7a75aeb056380b01a4ff589a69104ba2"),
            new("lex.50.50.deen.s2t.bin.gz", 2607709, "7683b233d9a4f1bb9cc8d45a6e1a43a21ffa4d5639c3a284d47339c048829a94"),
            new("vocab.deen.spm.gz", 416232, "a650e68768004d1ff215625d6b33568b4180fa40aaecb537ff7cbb9e0713ef03"),
        ]),
        new("es-en", "retrain_hr_HbNjJ60BTwmVTbhfFxuduA",
        [
            new("model.esen.intgemm.alphas.bin.gz", 23288494, "4aed7734152ae0045d1a69ae49c86cfda18f53c61f90e95e1d1de1c7c7c3b033"),
            new("lex.50.50.esen.s2t.bin.gz", 2543246, "e2610211d3b9577d012638fe7e7e74ed7b4b708ce96b9e792e67c282a6492daa"),
            new("vocab.esen.spm.gz", 409312, "5ae254fa9b15aa182e70fd2a6186b1333c63a29a48043a9224c6aa4fcac058ad"),
        ]),
        new("it-en", "retrain_hr_d1nPDwVeSD6t-HdtWA4xNg",
        [
            new("model.iten.intgemm.alphas.bin.gz", 23301774, "21b70978ce2f3b4da7a06b5de86a09abe3acd30b9eee1b2ebb3582b9bad790bf"),
            new("lex.50.50.iten.s2t.bin.gz", 2532929, "0700d6d70b30490e68ff9deca0b45b80310745b491855bde3a13e1692d0cbce1"),
            new("vocab.iten.spm.gz", 407598, "3ef0211d4ae6db21440892f180f2019fe2bfc110a330ffa9d2eca9665e4f2bc5"),
        ]),
        new("pt-en", "retrain_hr_drxrs5bGSsOWvfK9lyZISw",
        [
            new("model.pten.intgemm.alphas.bin.gz", 22700409, "7b854f1ec5a485dd33efd7c1bc01dd7d5a57f566957c5e47722af333f0ce9157"),
            new("lex.50.50.pten.s2t.bin.gz", 2487847, "2685d8b6530be92a4db4cc61f15a097eb114552be15cb6c1699e9d2d99d24470"),
            new("vocab.pten.spm.gz", 408686, "d9f46182823d5bbc84201252b2dfcac28f63e561f0ec827ed858f241864c9def"),
        ]),
        new("ru-en", "next26_RSpwfHrcSUC_rKTnhOEXzw",
        [
            new("model.ruen.intgemm.alphas.bin.gz", 22805722, "aa0efa194b3dbd2da129ba0b8db8ef139126cb0914e57072f62061294746f1e2"),
            new("lex.50.50.ruen.s2t.bin.gz", 2139703, "c944e753f298bbdf6506388de7257fb48cbd12c83e2807e2c284fc323771895b"),
            new("vocab.ruen.spm.gz", 441622, "de8af5f87e231ee4016cec4bb482e6b584cb1ca34dcb624fc7b8398f25bb35df"),
        ]),
        new("tr-en", "statmt_xxxxxxxxRxSxxxxxxxxxxA",
        [
            new("model.tren.intgemm.alphas.bin.gz", 12362908, "bd18594ac5a7f1d9997e7ea5bd80272082219cf8b1ce604766e4f207eb86abbf"),
            new("lex.50.50.tren.s2t.bin.gz", 2470683, "d3374ab5267a73ee1aa1d926a298bd349426835f40856991ee959bc5cd4f9fce"),
            new("vocab.tren.spm.gz", 409060, "ed328e589a3ccd70fd3ce7773fc3c01d8b7b18c687464cacf17fd40a8c0daadd"),
        ]),
        new("fa-en", "h1-2025_dyvKzoMQToKWHx7bbP-TtQ",
        [
            new("model.faen.intgemm.alphas.bin.gz", 13071390, "aa326306c177e11129de5bfeba518abc499c0b6005492766748a9c9ea6f4c712"),
            new("lex.50.50.faen.s2t.bin.gz", 1939291, "4828cb060bd4375f8aabb85fed39c18aca52b738838394546f2ddbf707a6f28e"),
            new("vocab.faen.spm.gz", 416123, "bf36943053883d6c0fc98c2985f676a0a37042e796bad0e3df0a813d9d5393f4"),
        ]),
        new("ja-en", "cjk_icu_base_U4VUAW3STh-bF0Sr-dX69g",
        [
            new("model.jaen.intgemm.alphas.bin.gz", 43084737, "a9bf800679bba570520e1161d7b4fbfcb957add32ca35812134add85689752ad"),
            new("lex.50.50.jaen.s2t.bin.gz", 4819431, "8f858a72fcbaa476c582577b04d6f5f89d645d2335b0b4a794c2706d4b1f75ff"),
            new("vocab.jaen.spm.gz", 746616, "5cb217758bae05877bb3f0c2f612e4e7c1e4cb03c10db11f4a47098d7ae62919"),
        ]),
        new("ko-en", "cjk_icu_base_BnKgBdd0Rzq87oUYN3L9-A",
        [
            new("model.koen.intgemm.alphas.bin.gz", 43140465, "1c902d6f7a8d7e3efe6ff4f7d4960a369957bca4ce2ce4a6e8572c231d525090"),
            new("lex.50.50.koen.s2t.bin.gz", 4380580, "471cd980c4ba08c240246f9361f64eb5d627848a135b5731d665f9efaa1e26ae"),
            new("vocab.koen.spm.gz", 706864, "1c72b740ab793cdc3a8f16913dd6b4e806c77421077dd2d85edeb7be38418598"),
        ]),
        new("zh-en", "cjk_icu_base_LQeOIbF7Sbq3XA8lsRPotw",
        [
            new("model.zhen.intgemm.alphas.bin.gz", 44369188, "3535442962ec8f4a553cc19b206befcac689ee9cddaea44fa91e21527fc30ac2"),
            new("lex.50.50.zhen.s2t.bin.gz", 4824122, "cdcad3592dc2bc4676c34c4d37203f7649ee989195cf083cbb60f1ea011f976b"),
            new("vocab.zhen.spm.gz", 738862, "dff594318ab7d8b7b60b844ab98ebe6b932ae8045fab15235404c787715965b3"),
        ]),
    ];

    /// The host the engine's page finds this folder at.
    public const string Host = "grim-translate.example";
    public string Folder => folder;

    private static IEnumerable<Step> Of(string language) => Steps.Where(s => s.Pair.StartsWith(language + "-", StringComparison.Ordinal) || s.Pair == "en-" + language);
    private bool Here(Step step) => Names.All(n => File.Exists(Path.Combine(folder, step.Folder, n)));

    /// English is always there: it needs nothing of its own.
    public bool Ready(string language) => language == "en" || Of(language).Any() && Of(language).All(Here);
    public static int Megabytes(string language) => (int)Math.Ceiling(Of(language).SelectMany(s => s.Parts).Sum(p => p.Size) / 1e6);

    /// Where the engine finds "ar-en", or null when it isn't here.
    public string? Address(string pair) => Steps.FirstOrDefault(s => s.Pair == pair) is { } step && Here(step) ? $"https://{Host}/{step.Folder}/" : null;

    /// `progress` goes from 0 to 1. What came before an interruption stays, so the next try goes on from there.
    public async Task FetchAsync(IReadOnlyCollection<string> languages, Action<double> progress, CancellationToken ct)
    {
        var steps = languages.SelectMany(Of).Where(s => !Here(s)).ToList();
        var total = steps.SelectMany(s => s.Parts).Sum(p => (long)p.Size);
        long done = 0;
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        foreach (var step in steps)
        {
            var place = Path.Combine(folder, step.Folder);
            Directory.CreateDirectory(place);
            for (var i = 0; i < Names.Length; i++)
            {
                var (part, file) = (step.Parts[i], Path.Combine(place, Names[i]));
                var before = done;
                if (!File.Exists(file))
                {
                    var temporary = file + ".tmp";
                    try
                    {
                        using var answer = await http.GetAsync($"{From}{step.Pair}/{step.Build}/exported/{part.File}", HttpCompletionOption.ResponseHeadersRead, ct);
                        answer.EnsureSuccessStatusCode();
                        await using (var net = new Counted(await answer.Content.ReadAsStreamAsync(ct), n => progress(Math.Min(1, (done = before + Math.Min(n, part.Size)) / (double)total))))
                        await using (var unpacked = new GZipStream(net, CompressionMode.Decompress))
                        await using (var to = File.Create(temporary))
                            await unpacked.CopyToAsync(to, 1 << 17, ct);
                        await using (var made = File.OpenRead(temporary))
                            if (!Convert.ToHexString(await SHA256.HashDataAsync(made, ct)).Equals(part.Hash, StringComparison.OrdinalIgnoreCase))
                                throw new IOException("The translation isn't the expected file, so it wasn't used.");
                        File.Move(temporary, file, overwrite: true);
                    }
                    finally { try { File.Delete(temporary); } catch (Exception ex) { Log.Quiet(ex); } }
                }
                done = before + part.Size;
                progress(Math.Min(1, done / (double)total));
            }
            // The build before this one.
            foreach (var old in Directory.EnumerateDirectories(folder, step.Pair + "-*").Where(d => Path.GetFileName(d) != step.Folder)) Directory.Delete(old, recursive: true);
        }
        if (steps.Count > 0) Log.Info("translate", $"Fetched {string.Join(", ", steps.Select(s => s.Pair))}");
    }

    public void Remove(string language)
    {
        foreach (var step in Of(language))
            if (Directory.Exists(Path.Combine(folder, step.Folder))) Directory.Delete(Path.Combine(folder, step.Folder), recursive: true);
    }

    /// Tells how much came over the network, before it's unpacked.
    private sealed class Counted(Stream from, Action<long> read) : Stream
    {
        private long _total;
        private int Count(int n) { if (n > 0) read(_total += n); return n; }
        public override int Read(byte[] buffer, int offset, int count) => Count(from.Read(buffer, offset, count));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => Count(await from.ReadAsync(buffer, ct));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) from.Dispose(); base.Dispose(disposing); }
    }
}
