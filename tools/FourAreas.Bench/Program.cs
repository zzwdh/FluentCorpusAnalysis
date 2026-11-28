using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WordZ.Core.Analysis;
using WordZ.Core.Statistics;
using WordZ.Core.Storage;
using WordZ.Workflows;

internal static class Program
{
    private const string English = "The quick fox walks by the river. A red fox runs through the woods. Researchers study words and compare texts. ";
    private const string Chinese = "南京市长江大桥，研究生命起源。小明毕业于中国科学院。语料库分析与自然语言处理。 ";
    private const string Inflected = "Children were running with wolves. Mice went into houses. The geese flew higher, saw leaves and walked back. ";
    private static readonly string[] TechnicalFiles = ["ANALYSIS.md", "RESEARCH-STATISTICS.md", "ARCHITECTURE.md", "STORAGE-IO.md", "NATIVE-ACCELERATION-2026-11-02.md", "STATISTICS.md"];
    private sealed record PlotSample(CalculationResult Result, ResearchPlotStatistics[] Statistics);
    private delegate void BatchWrite(TextDocument doc, string fingerprint, IReadOnlyList<AnalysisToken> tokens, AnalysisBackend backend, CancellationToken ct);
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }

    private static TextDocument[] Documents(string scenario, string root)
    {
        if (scenario is "unique" or "unique-index-hot" or "partial")
        {
            var builder = new StringBuilder(800_000);
            for (var i = 0; i < 65_536; i++)
                builder.Append("lex").Append((scenario == "partial" ? i % 16_384 : i).ToString("D8")).Append(' ');
            return [new("terms", "terms", builder.ToString())];
        }
        if (scenario == "technical")
            return TechnicalFiles.Select(file => new TextDocument(file, file, File.ReadAllText(Path.Combine(root, "docs", file)))).ToArray();
        if (scenario == "sqlite-write")
        {
            const string sentence = "Red/JJ fox/NN runs/VB over/IN naïve birds/NNS and/CC returns/VB. ";
            return [new("postings", "postings", string.Concat(Enumerable.Repeat(sentence, 8192)))];
        }
        string verse = scenario.StartsWith("chinese-") ? Chinese : scenario.StartsWith("lemma-") ? Inflected : English;
        int bytesPerDocument = scenario.StartsWith("plot-") ? 262144 : 65536;
        int repeats = (bytesPerDocument + Encoding.UTF8.GetByteCount(verse) - 1) / Encoding.UTF8.GetByteCount(verse);
        var body = string.Concat(Enumerable.Repeat(verse, repeats));
        return Enumerable.Range(0, 4).Select(i => new TextDocument("doc" + i, "doc" + i, body + " marker" + i + ".")).ToArray();
    }

    private static void Main(string[] args)
    {
        var (scenario, backend, root) = (args[0], Enum.Parse<AnalysisBackend>(args[1]), args[2]);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        var docs = Documents(scenario, root);
        bool isSql = scenario.StartsWith("sqlite-") || scenario == "unique-index-hot";
        string? database = isSql ? Path.Combine(Path.GetTempPath(), $"four-areas-{Guid.NewGuid():N}.db") : null;
        try { Run(scenario, backend, docs, database); }
        finally
        {
            if (database is not null) foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(database + suffix);
        }
    }

    private static void Run(string scenario, AnalysisBackend backend, TextDocument[] docs, string? database)
    {
        bool write = scenario == "sqlite-write", plot = scenario.StartsWith("plot-");
        bool chinese = scenario.StartsWith("chinese-"), lemma = scenario.StartsWith("lemma-");
        bool first = scenario.EndsWith("-first"), hot = scenario is "unique-index-hot" or "sqlite-hot";
        var cache = database is null ? null : new SqliteAnalysisTokenCache(database);
        var policy = new AnalysisExecutionOptions { AnalysisBackend = backend, MaxDegreeOfParallelism = 4 };
        var engine = new TextAnalysisService(tokenCache: cache, executionOptions: policy);
        var calc = new AnalysisCalculator(engine);
        var options = new TokenizationOptions(LemmatizeEnglish: lemma) { ReadPosTags = write };
        var overlays = scenario switch { "plot-2" => "red", "plot-5" => "red\nriver\nwalks\nwoods", _ => "" };
        AnalysisRequest Request(TextDocument[] documents) => new(plot ? "plot" : "frequency", documents, [], new("fox"),
            options, 3, 5, 5, research: ResearchParameters.Default with { PlotQueries = overlays });
        var independent = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Managed });
        var fingerprint = TextAnalysisService.TokenIndexFingerprint(options);
        IReadOnlyList<AnalysisToken>? postings = write ? independent.Tokenize(docs.Single(), options) : null;
        BatchWrite? batch = null;
        if (write && backend != AnalysisBackend.Auto)
        {
            var method = typeof(SqliteAnalysisTokenCache).GetMethod("Write", [typeof(TextDocument), typeof(string),
                typeof(IReadOnlyList<AnalysisToken>), typeof(AnalysisBackend), typeof(CancellationToken)]);
            batch = (method ?? throw new MissingMethodException("Explicit batch writer required")).CreateDelegate<BatchWrite>(cache);
        }

        object Calculate(AnalysisRequest request)
        {
            if (chinese || lemma) return request.Documents.Select(d => engine.Tokenize(d, options)).ToArray();
            var result = calc.Calculate(request);
            if (!plot) return result;
            var statistics = result.Plots!.SelectMany(p => p.Layers!.Select(layer =>
                ResearchPlot.AnalyzeTokenStarts(p.Document, p.TokenStarts!, layer.Matches, 10, request.NormalizationBase,
                    default, p.TokenEnds, backend))).ToArray();
            return new PlotSample(result, statistics);
        }
        void Write(TextDocument doc, IReadOnlyList<AnalysisToken> tokens)
        {
            if (batch is null) cache!.Write(doc, fingerprint, tokens);
            else batch(doc, fingerprint, tokens, backend, default);
        }

        if (!first)
        {
            var verse = chinese || scenario == "technical" ? Chinese + English : lemma ? Inflected : English;
            var warm = new TextDocument("warm", "warm", string.Concat(Enumerable.Repeat(verse, 32)));
            if (write) Write(warm, independent.Tokenize(warm, options));
            else _ = Calculate(Request([warm]));
        }
        var request = Request(docs);
        if (hot) _ = Calculate(request);
        var initialCacheHits = cache?.MemoryHits ?? 0;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        using var process = Process.GetCurrentProcess();
        var allocated = GC.GetTotalAllocatedBytes(true);
        var start = Stopwatch.GetTimestamp();
        object result;
        if (write)
        {
            Write(docs.Single(), postings!);
            result = postings!;
        }
        else result = Calculate(request);
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var managedAllocated = GC.GetTotalAllocatedBytes(true) - allocated;
        process.Refresh();
        var peak = process.PeakWorkingSet64;
        var nativeLoaded = process.Modules.Cast<ProcessModule>().Any(m => m.ModuleName == "fluent_corpus_engine.dll");
        long memoryHits = (cache?.MemoryHits ?? 0) - initialCacheHits;
        if (hot) Require(memoryHits >= docs.Length, "Hot index did not hit memory");
        if (scenario == "sqlite-cold") Require(memoryHits == 0, "Cold index unexpectedly hit memory");
        if (chinese || lemma || backend == AnalysisBackend.Rust) Require(nativeLoaded, "Rust native module missing");
        if (backend == AnalysisBackend.Managed) Require(!nativeLoaded, "Managed control loaded native module");
        long rows = result switch
        {
            CalculationResult r => r.Rows.Count, PlotSample p => p.Statistics.Length,
            IReadOnlyList<AnalysisToken>[] blocks => blocks.Sum(x => x.Count),
            IReadOnlyList<AnalysisToken> t => t.Count, _ => throw new InvalidOperationException()
        };
        Require(rows > 0 && (!write || rows >= 65_536), $"Invalid row count {rows}");
        if (scenario.StartsWith("unique")) Require(rows == 65_536, "Missing frequency rows");
        long persisted = 0;
        if (database is not null)
        {
            var reopened = new SqliteAnalysisTokenCache(database, hotCacheBudgetBytes: 0);
            foreach (var d in docs)
            {
                var stored = reopened.TryRead(d, fingerprint) ?? throw new InvalidDataException("Index not persisted");
                var expected = postings ?? independent.Tokenize(d, options);
                Require(stored.SequenceEqual(expected), "Persisted sequence or token field mismatch");
                persisted += stored.Count;
            }
            Require(reopened.MemoryHits == 0, "Expected a disk read");
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            scenario, backend = backend.ToString(), ms, peak, managedAllocated, rows, memoryHits, persisted, nativeLoaded,
            bytes = docs.Sum(d => Encoding.UTF8.GetByteCount(d.Text)), documents = docs.Length,
            digest = Digest(result), sourceDigest = Digest(docs)
        }));
    }

    private static string Digest(object value)
    {
        var settings = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
        settings.Converters.Add(new DocumentIdentity());
        using var hash = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        JsonSerializer.Serialize(stream, value, value.GetType(), settings);
        stream.FlushFinalBlock();
        return Convert.ToHexString(hash.Hash!);
    }

    // Rows reference the source corpus. Hash its bytes once per document and retain ID, name and order per row.
    private sealed class DocumentIdentity : JsonConverter<TextDocument>
    {
        private readonly Dictionary<TextDocument, string> _hashes = new(ReferenceEqualityComparer.Instance);
        public override TextDocument Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, TextDocument doc, JsonSerializerOptions options)
        {
            if (!_hashes.TryGetValue(doc, out var hash))
                _hashes.Add(doc, hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(doc.Text))));
            writer.WriteStartArray(); writer.WriteStringValue(doc.Id); writer.WriteStringValue(doc.Name);
            writer.WriteStringValue(hash); writer.WriteEndArray();
        }
    }
}
