using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using WordZ.Core.Analysis;
using WordZ.Core.Storage;
using WordZ.Core.Statistics;
using WordZ.Workflows;

internal static partial class Program
{
    private static int RunEngineWideSample(string operation, string fixture, string backend)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        var docs = fixture switch
        {
            "english-1m" => AccelerationDocuments(4, MiB / 4, out _),
            "mixed-256k" or "mixed-first" => NGramDocuments("mixed-256k"),
            "lemma-first" or "lemma-warm" => Enumerable.Range(0, 4).Select(i => FixedUtf8Document(i.ToString(),
                "Children were running with wolves. Mice went into houses. The geese flew higher, saw leaves, and walked back. ", MiB / 16)).ToArray(),
            "unique-64k" => NGramDocuments("unique-64k"),
            "sqlite-hot" or "sqlite-cold" => AccelerationDocuments(4, MiB / 64, out _),
            _ => throw new ArgumentException("Unknown benchmark corpus: " + fixture)
        };
        var policy = new AnalysisExecutionOptions { AnalysisBackend = Enum.Parse<AnalysisBackend>(backend),
            FixedNGramBackend = Enum.Parse<FixedNGramBackend>(backend), MaxDegreeOfParallelism = 4 };
        var db = fixture.StartsWith("sqlite-", StringComparison.Ordinal) ? Path.Combine(Path.GetTempPath(), $"wordz-wide-{Guid.NewGuid():N}.db") : null;
        try
        {
            var cache = db is null ? null : new SqliteAnalysisTokenCache(db);
            var engine = new TextAnalysisService(tokenCache: cache, executionOptions: policy);
            var calculator = new AnalysisCalculator(engine);
            var route = operation switch
            {
                "kwic-literal" or "kwic-regex" => "kwic",
                "ngram7" or "open-slots" => "ngram",
                "collocate-dense" or "collocate-rare" => "collocate",
                _ => operation
            };
            var search = operation switch
            {
                "kwic-regex" => new SearchOptions(@"zzmarker\d{3}", SearchMode.Regex),
                "kwic-literal" or "plot" or "collocate-rare" => new SearchOptions("zzmarker000"),
                _ => new SearchOptions("fox")
            };
            var research = ResearchParameters.Default with { OpenSlots = operation == "open-slots" ? "2,4" : "",
                PlotQueries = operation == "plot" ? "fox" : "" };
            var reference = new[] {FixedUtf8Document("reference", "the quick wolf counts new words. science study book. ", MiB / 32)};
            var options = new TokenizationOptions(LemmatizeEnglish: fixture.StartsWith("lemma-", StringComparison.Ordinal));
            AnalysisRequest Request(TextDocument[] input) =>
                new(route, input, operation == "keyword" ? reference : [], search, options, operation == "cluster" ? 4 : 7, 12, 12, research: research);
            object Calculate(AnalysisRequest input)
            {
                if (operation == "tokenize") return input.Documents.Select(d => engine.Tokenize(d, options)).ToArray();
                var projection = calculator.Calculate(input);
                if (operation != "plot") return projection;
                var statistics = projection.Plots!.SelectMany(plot => plot.Layers!.Select(layer =>
                    ResearchPlot.AnalyzeTokenStarts(plot.Document, plot.TokenStarts!, layer.Matches, 10,
                        input.NormalizationBase, default, plot.TokenEnds, policy.AnalysisBackend))).ToArray();
                return new PlotSample(projection, statistics);
            }
            var warm = fixture == "mixed-256k" ? FixedUtf8Document("warm", "语料 alpha 研究 beta. beta 中文测试. ", 4096)
                : AccelerationDocuments(1, 4096, out _)[0] with { Id = "warm" };
            var firstUse = fixture.EndsWith("-first", StringComparison.Ordinal);
            if (!firstUse) _ = Calculate(Request([warm]));
            var request = Request(docs);
            if (fixture == "sqlite-hot") _ = Calculate(request);
            var initialHits = cache?.MemoryHits ?? 0;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var process = Process.GetCurrentProcess();
            process.Refresh();
            var privateBefore = process.PrivateMemorySize64;
            var workingSetBefore = process.WorkingSet64;
            var cpuBefore = process.TotalProcessorTime;
            var before = GC.GetTotalAllocatedBytes(precise: true);
            var start = Stopwatch.GetTimestamp();
            var result = Calculate(request);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var managedAllocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - before;
            process.Refresh();
            var cpuMs = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds;
            var processPeakWorkingSetBytes = process.PeakWorkingSet64;
            var processPeakPagedBytes = process.PeakPagedMemorySize64;
            var privateAfter = process.PrivateMemorySize64;
            var workingSetAfter = process.WorkingSet64;
            var loadedNative = process.Modules.Cast<ProcessModule>().Any(module =>
                string.Equals(module.ModuleName, "fluent_corpus_engine.dll", StringComparison.OrdinalIgnoreCase));
            Require(loadedNative == (backend == "Rust"), "Unexpected native library load state.");
            var cacheHits = (cache?.MemoryHits ?? 0) - initialHits;
            if (fixture == "sqlite-hot") Require(cacheHits >= docs.Length, "Timed requests did not hit the hot token cache.");
            if (fixture == "sqlite-cold") Require(cacheHits == 0, "Cold index fixture unexpectedly hit the hot cache.");
            var rows = result switch
            {
                CalculationResult calc => calc.Rows.Count,
                PlotSample plot => plot.Statistics.Count,
                IReadOnlyList<AnalysisToken>[] tokenLists => tokenLists.Sum(list => list.Count),
                _ => throw new InvalidOperationException("Unexpected benchmark result.")
            };
            Require(rows > 0, $"Empty result for {operation} on {fixture}.");
            var digestOptions = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
            digestOptions.Converters.Add(new BenchmarkDocumentIdentity());
            string HashOutput(JsonSerializerOptions serializer)
            {
                using var sha = SHA256.Create();
                using var sink = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
                JsonSerializer.Serialize(sink, result, result.GetType(), serializer);
                sink.FlushFinalBlock();
                return Convert.ToHexString(sha.Hash!);
            }
            var exactDigest = HashOutput(digestOptions);
            var digest = exactDigest;
            if (route is "keyword" or "collocate" or "plot")
            {
                var numericOptions = new JsonSerializerOptions(digestOptions);
                numericOptions.Converters.Add(new StatisticPrecision());
                digest = HashOutput(numericOptions);
            }
            Console.WriteLine(JsonSerializer.Serialize(new { operation, fixture, backend, rows, cacheHits, loadedNative,
                documents = docs.Length, bytes = docs.Sum(d => Encoding.UTF8.GetByteCount(d.Text)),
                digest, exactDigest, elapsedMs, cpuMs, managedAllocatedBytes,
                processPeakWorkingSetBytes, processPeakPagedBytes, privateBefore, privateAfter,
                workingSetBefore, workingSetAfter, firstUse,
                framework = RuntimeInformation.FrameworkDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                logicalProcessors = Environment.ProcessorCount }));
            return 0;
        }
        finally
        {
            if (db is not null)
            {
                SqliteConnection.ClearAllPools();
                foreach (var suffix in new[] {"", "-wal", "-shm"}) File.Delete(db + suffix);
            }
        }
    }

    private sealed record PlotSample(CalculationResult Projection, IReadOnlyList<ResearchPlotStatistics> Statistics);

    // Elementary math on different CRT implementations can differ by a few ULPs.
    // Round only binary64 values in the secondary statistical equivalence hash.
    private sealed class StatisticPrecision : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type t, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
            writer.WriteStringValue((value == 0 ? 0 : value).ToString("G11", CultureInfo.InvariantCulture));
    }

    // Every result row can refer to the same multi-megabyte source. Preserve its
    // full content identity without serializing the entire corpus per result row.
    private sealed class BenchmarkDocumentIdentity : JsonConverter<TextDocument>
    {
        private readonly Dictionary<TextDocument, string> _hashes = new(ReferenceEqualityComparer.Instance);
        public override TextDocument Read(ref Utf8JsonReader reader, Type t, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, TextDocument document, JsonSerializerOptions options)
        {
            if (!_hashes.TryGetValue(document, out var sha))
                _hashes.Add(document, sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(document.Text))));
            writer.WriteStartArray();
            writer.WriteStringValue(document.Id);
            writer.WriteStringValue(document.Name);
            writer.WriteStringValue(sha);
            writer.WriteEndArray();
        }
    }
}
