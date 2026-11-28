using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using WordZ.Core.Analysis;
using WordZ.Core.Storage;
using WordZ.Workflows;

internal static partial class Program
{
    private static int RunFixedNGramSample(int n, string fixture, string route, string backend)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(n, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(n, 5);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var policy = Enum.Parse<FixedNGramBackend>(backend);
        var documents = NGramDocuments(fixture);
        var database = fixture == "hot-256k" ? Path.Combine(Path.GetTempPath(), $"wordz-ngram-{Guid.NewGuid():N}.db") : null;
        try
        {
            var cache = database is null ? null : new SqliteAnalysisTokenCache(database);
            var engine = new TextAnalysisService(tokenCache: cache, executionOptions: new() { FixedNGramBackend = policy, AnalysisBackend = Enum.Parse<AnalysisBackend>(backend), MaxDegreeOfParallelism = 4 });
            var calculator = new AnalysisCalculator(engine);
            AnalysisRequest Request(TextDocument[] docs) => new("ngram", docs, [], new(""), new(), n, 5, 5);
            var request = Request(documents);
            object Calculate(AnalysisRequest input) => route switch
            {
                "projection" => calculator.Calculate(input),
                "engine" => engine.ResearchSequences(input.Documents, n, options: input.Tokenization),
                _ => throw new ArgumentException("Unknown N-gram route: " + route)
            };
            var warmup = fixture == "small" ? new TextDocument("warm", "warm.txt", "one two three four five six.")
                : FixedUtf8Document("warm", fixture == "mixed-256k" ? "语料研究文本 alpha 中文统计 beta. " : "the quick brown fox jumps. ", 32768);
            _ = Calculate(Request([warmup]));
            if (cache is not null)
                foreach (var document in documents) engine.Tokenize(document, request.Tokenization);
            var hitsBefore = cache?.MemoryHits ?? 0;

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var process = Process.GetCurrentProcess();
            process.Refresh();
            var privateBefore = process.PrivateMemorySize64;
            var cpuBefore = process.TotalProcessorTime;
            var allocBefore = GC.GetTotalAllocatedBytes(precise: true);
            var started = Stopwatch.GetTimestamp();
            var result = Calculate(request);
            var elapsed = Stopwatch.GetElapsedTime(started);
            var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocBefore;
            process.Refresh();
            var cpu = process.TotalProcessorTime - cpuBefore;
            var privateAfter = process.PrivateMemorySize64;
            var peakWorkingSet = process.PeakWorkingSet64;
            var peakCommit = process.PeakPagedMemorySize64;
            var hotHits = (cache?.MemoryHits ?? 0) - hitsBefore;
            Require(cache is null || hotHits == documents.Length, "Every document must have hit the production hot token cache.");
            var loadedRustLibrary = process.Modules.Cast<ProcessModule>().Any(module =>
                string.Equals(module.ModuleName, "fluent_corpus_engine.dll", StringComparison.OrdinalIgnoreCase));
            if (policy == FixedNGramBackend.Rust || policy == FixedNGramBackend.Managed || fixture == "small")
                Require(loadedRustLibrary == (policy == FixedNGramBackend.Rust), "Unexpected native module state after the timed call.");
            var (rows, occurrences, digest) = DigestNGrams(result);
            Require(rows > 0 && occurrences >= rows, "Empty or inconsistent N-gram results.");
            if (fixture == "unique-64k")
                Require(rows == 65536 - n + 1 && occurrences == rows, "Every window from the unique fixture must produce a different row.");
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                n, fixture, route, backend, loadedRustLibrary, documents = documents.Length, utf8BodyBytes = documents.Sum(d => Encoding.UTF8.GetByteCount(d.Text)),
                rows, occurrences, digest, hotHits, elapsedMs = elapsed.TotalMilliseconds, cpuMs = cpu.TotalMilliseconds,
                managedAllocatedBytes = allocated, privateBytesBefore = privateBefore, privateBytesAfter = privateAfter,
                processPeakWorkingSetBytes = peakWorkingSet, processPeakPagedBytes = peakCommit,
                framework = RuntimeInformation.FrameworkDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                logicalProcessors = Environment.ProcessorCount
            }));
            return 0;
        }
        finally
        {
            if (database is not null)
            {
                SqliteConnection.ClearAllPools();
                foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(database + suffix);
            }
        }
    }

    private static TextDocument[] NGramDocuments(string fixture)
    {
        switch (fixture)
        {
            case "repeat-8m": return AccelerationDocuments(16, MiB / 2, out _);
            case "hot-256k": return AccelerationDocuments(4, MiB / 16, out _);
            case "mixed-256k":
                return Enumerable.Range(0, 4).Select(i => FixedUtf8Document(i.ToString(), "语料研究文本 alpha 中文统计 beta. corpus analysis 词组，汉字测试 gamma. ", MiB / 16)).ToArray();
            case "unique-64k":
                var text = new StringBuilder();
                for (var index = 0; index < 65536; index++) text.Append("lex").Append(index.ToString("D8")).Append(' ');
                return [new("unique", "unique.txt", text.ToString())];
            case "small": return [new("small", "small.txt", "a red fox jumps. a quick brown fox jumps. a red fox sleeps.")];
            default: throw new ArgumentException("Unknown N-gram fixture: " + fixture);
        }
    }

    // The digest deliberately excludes wall time and source text shared by every projected row.
    // Length-prefixed fields retain token identity, ordered results and variation details.
    private static (int Rows, long Occurrences, string Digest) DigestNGrams(object result)
    {
        using var hash = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        void WriteTokens(IReadOnlyList<string> tokens)
        {
            writer.Write(tokens.Count);
            foreach (var token in tokens) writer.Write(token);
        }
        void WriteProjectedRow(ResultRow row)
        {
            writer.Write(row.Values.Count);
            foreach (var value in row.Values) writer.Write(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
            WriteTokens(row.Lookup!.SequenceTokens!);
        }
        long occurrences = 0;
        int count;
        if (result is ResearchSequenceResult sequences)
        {
            count = sequences.Rows.Count;
            writer.Write(sequences.Population);
            writer.Write(sequences.DocumentCount);
            foreach (var row in sequences.Rows)
            {
                writer.Write(row.Pattern);
                WriteTokens(row.PatternTokens);
                writer.Write(row.Frequency);
                writer.Write(row.DocumentRange);
                writer.Write(row.SentenceRange);
                writer.Write(row.Variants.Count);
                writer.Write(row.Slots.Count);
                foreach (var variant in row.Variants)
                {
                    writer.Write(variant.Phrase);
                    WriteTokens(variant.Tokens!);
                    writer.Write(variant.Frequency);
                    writer.Write(variant.DocumentRange);
                }
                occurrences += row.Frequency;
            }
        }
        else
        {
            var projected = (CalculationResult)result;
            count = projected.Rows.Count;
            writer.Write(projected.Summary!);
            foreach (var row in projected.Rows)
            {
                WriteProjectedRow(row);
                writer.Write(row.Detail!.Rows.Count);
                foreach (var detail in row.Detail.Rows) WriteProjectedRow(detail);
                occurrences += Convert.ToInt64(row.Values[1]);
            }
        }
        writer.Flush();
        stream.FlushFinalBlock();
        return (count, occurrences, Convert.ToHexString(hash.Hash!));
    }
}
