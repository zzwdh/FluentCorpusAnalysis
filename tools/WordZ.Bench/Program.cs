using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using WordZ.Core.Analysis;
using WordZ.Core.Storage;

internal static partial class Program
{
    private const int MiB = 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static async Task<int> Main(string[] args)
    {
        if (args is ["--engine-wide-sample", var operation, var corpus, var engineBackend])
            return RunEngineWideSample(operation, corpus, engineBackend);
        if (args is ["--fixed-ngram-sample", var size, var fixture, var route, var backend])
            return RunFixedNGramSample(int.Parse(size), fixture, route, backend);
        var workerIndex = Array.IndexOf(args, "--worker");
        var outputIndex = Array.IndexOf(args, "--output");
        var output = outputIndex >= 0 && outputIndex + 1 < args.Length ? Path.GetFullPath(args[outputIndex + 1])
            : Path.GetFullPath(Path.Combine("verification", "capacity-200mb.json"));
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        if (workerIndex >= 0) return RunWorker(args[workerIndex + 1], output);

        var report = new CapacityReport { StartedUtc = DateTimeOffset.UtcNow };
        var scenarios = args.Contains("--acceleration")
            ? new[] { "acceleration-serial", "acceleration-parallel", "acceleration-cache" }
            : new[] { "english-200mib", "chinese-5mib", "diverse-english-10mib" };
        foreach (var scenario in scenarios)
        {
            var workerOutput = Path.Combine(Path.GetDirectoryName(output)!, "capacity-" + scenario + ".json");
            Console.WriteLine($"Starting isolated worker: {scenario}");
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate benchmark executable.");
            var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
                info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            info.ArgumentList.Add("--worker"); info.ArgumentList.Add(scenario);
            info.ArgumentList.Add("--output"); info.ArgumentList.Add(workerOutput);
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Cannot start benchmark worker.");
            var stdout = Pump(process.StandardOutput, Console.Out);
            var stderr = Pump(process.StandardError, Console.Error);
            await process.WaitForExitAsync();
            await Task.WhenAll(stdout, stderr);
            ScenarioResult result;
            if (File.Exists(workerOutput))
                result = JsonSerializer.Deserialize<ScenarioResult>(await File.ReadAllTextAsync(workerOutput), JsonOptions)
                    ?? new ScenarioResult { Scenario = scenario, Status = "failed", Error = "Worker report was empty." };
            else result = new() { Scenario = scenario, Status = "failed", Error = "Worker terminated without a checkpoint report (possible fatal allocation failure)." };
            result.WorkerExitCode = process.ExitCode;
            if (process.ExitCode != 0 && result.Status != "failed") { result.Status = "failed"; result.Error ??= "Worker terminated before all steps completed."; }
            report.Scenarios.Add(result);
            Save(output, report);
            if (process.ExitCode != 0) Console.Error.WriteLine($"Worker {scenario} failed with exit code {process.ExitCode}; preserving its real capacity and partial results.");
        }
        report.CompletedUtc = DateTimeOffset.UtcNow;
        report.Status = report.Scenarios.All(s => s.Status == "passed") ? "passed" : "failed";
        Save(output, report);
        Console.WriteLine($"Saved {output}; status={report.Status}");
        return report.Status == "passed" ? 0 : 1;
    }

    private static async Task Pump(StreamReader reader, TextWriter destination)
    { while (await reader.ReadLineAsync() is { } line) await destination.WriteLineAsync(line); }

    private static int RunWorker(string scenario, string output)
    {
        var result = new ScenarioResult { Scenario = scenario, StartedUtc = DateTimeOffset.UtcNow, Status = "running" };
        Save(output, result);
        try
        {
            var analysis = new TextAnalysisService();
            if (scenario == "english-200mib") RunEnglish200(analysis, result, output);
            else if (scenario == "chinese-5mib") RunChinese5(analysis, result, output);
            else if (scenario == "diverse-english-10mib") RunDiverse10(analysis, result, output);
            else if (scenario == "acceleration-serial" || scenario == "acceleration-parallel")
                RunAcceleration(new TextAnalysisService(executionOptions: new() { MaxDegreeOfParallelism = scenario == "acceleration-serial" ? 1 : 4 }), result, output);
            else if (scenario == "acceleration-cache") RunAccelerationCache(result, output);
            else throw new ArgumentException("Unknown scenario: " + scenario);
            result.Status = "passed";
            result.CompletedUtc = DateTimeOffset.UtcNow;
            Save(output, result);
            return 0;
        }
        catch (Exception error)
        {
            result.Status = "failed";
            result.Error = error.ToString();
            result.CompletedUtc = DateTimeOffset.UtcNow;
            Save(output, result);
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void RunEnglish200(TextAnalysisService analysis, ScenarioResult result, string output)
    {
        const string sentence = "the quick brown fox jumps over the lazy dog. corpus analysis counts words and preserves original positions. ";
        var documents = new List<TextDocument>(200);
        long expectedTokens = 0, expectedNGrams = 0;
        for (var i = 0; i < 200; i++)
        {
            var marker = $"zzmarker{i:D3} ";
            var builder = new StringBuilder(MiB).Append(marker);
            var repetitions = (MiB - marker.Length) / sentence.Length;
            for (var j = 0; j < repetitions; j++) builder.Append(sentence);
            builder.Append(' ', MiB - builder.Length);
            documents.Add(new($"english-{i:D3}", $"English {i:D3}.txt", builder.ToString()));
            expectedTokens += 1L + repetitions * 17L;
            expectedNGrams += 1L + repetitions * 13L;
        }
        var bytes = documents.Sum(d => (long)Encoding.UTF8.GetByteCount(d.Text));
        Require(bytes == 200L * MiB, "English fixture must be exactly 200 MiB UTF-8.");
        result.Fixture = new()
        {
            Description = "200 distinct documents, each exactly 1 MiB UTF-8 ASCII; repeated 17-word/two-sentence vocabulary plus one unique marker per document. Lowercase grouping, no lemma; sentence boundaries enabled.",
            Utf8BodyBytes = bytes, DocumentCount = documents.Count, ExpectedTokens = expectedTokens,
            ExpectedSearchHits = 200, VocabularyScope = "Highly repeated vocabulary with 200 unique markers; not a guarantee for every 200 MiB corpus."
        };
        Save(output, result);
        Measure(result, output, "word-frequencies", () =>
        {
            var frequencies = analysis.WordFrequencies(documents);
            Require(frequencies.TotalTokens == expectedTokens, "Unexpected total token count.");
            return new() { TotalTokens = frequencies.TotalTokens, ResultRows = frequencies.Rows.Count };
        });
        var search = new SearchOptions(@"zzmarker\d{3}", SearchMode.Regex);
        Measure(result, output, "rare-marker-kwic", () =>
        {
            var hits = analysis.Kwic(documents, search);
            Require(hits.Count == 200, "Each document must contribute exactly one marker hit.");
            Require(hits.All(h => documents[int.Parse(h.DocumentId.AsSpan("english-".Length))].Text.Substring(h.Start, h.Length) == h.Match), "KWIC source offsets must recover original markers.");
            return new() { TotalTokens = expectedTokens, SearchHits = hits.Count, ResultRows = hits.Count };
        });
        Measure(result, output, "ngram-3", () =>
        {
            var rows = analysis.NGrams(documents, 3);
            var count = rows.Sum(r => r.Frequency);
            Require(count == expectedNGrams, "NGram count must match independent sentence-length arithmetic.");
            return new() { TotalTokens = expectedTokens, ResultRows = rows.Count, SequenceOccurrences = count };
        });
        Measure(result, output, "rare-marker-collocates-left5-right5", () =>
        {
            var collocates = analysis.Collocates(documents, search, 5, 5);
            Require(collocates.HitCount == 200, "Expected 200 collocation nodes.");
            Require(collocates.UniqueExposureTokens == 1000, "Each leading marker exposes exactly five following tokens.");
            return new() { TotalTokens = collocates.TotalTokens, SearchHits = collocates.HitCount,
                ResultRows = collocates.Candidates.Count, UniqueExposureTokens = collocates.UniqueExposureTokens };
        });
    }

    private static void RunChinese5(TextAnalysisService analysis, ScenarioResult result, string output)
    {
        const string sentence = "我来到北京清华大学。中文语料分析需要可靠的分词、检索和统计结果。\n";
        var document = FixedUtf8Document("chinese", sentence, 5 * MiB);
        result.Fixture = new() { Description = "One exactly 5 MiB UTF-8 document with repeated simplified-Chinese sentences, Jieba accurate mode/HMM; no custom dictionary.",
            Utf8BodyBytes = Encoding.UTF8.GetByteCount(document.Text), DocumentCount = 1,
            VocabularyScope = "Repeated general Chinese vocabulary; validates offline dictionary load, segmentation and original offsets, not domain-specific Chinese accuracy." };
        Measure(result, output, "chinese-tokenization-and-offset-validation", () =>
        {
            var tokens = analysis.Tokenize(document);
            Require(tokens.Count > 0, "Chinese fixture must produce words.");
            Require(tokens.Any(t => t.Surface == "北京"), "Expected dictionary segmentation for 北京.");
            Require(tokens.Any(t => t.Surface == "清华大学"), "Expected dictionary segmentation for 清华大学.");
            Require(tokens.All(t => document.Text.AsSpan(t.Start, t.Length).SequenceEqual(t.Surface.AsSpan())), "All Chinese tokens must map to source offsets.");
            return new() { TotalTokens = tokens.Count, ResultRows = tokens.Count };
        });
        Measure(result, output, "chinese-word-frequencies", () =>
        {
            var frequencies = analysis.WordFrequencies([document]);
            Require(frequencies.Rows.Any(r => r.Word == "北京"), "Chinese frequencies must retain segmented 北京.");
            return new() { TotalTokens = frequencies.TotalTokens, ResultRows = frequencies.Rows.Count };
        });
    }

    private static void RunDiverse10(TextAnalysisService analysis, ScenarioResult result, string output)
    {
        var builder = new StringBuilder(10 * MiB);
        long expectedTokens = 0;
        while (builder.Length + 12 <= 10 * MiB)
        { builder.Append("lex").Append(expectedTokens.ToString("D8")).Append(' '); expectedTokens++; }
        builder.Append(' ', 10 * MiB - builder.Length);
        var document = new TextDocument("diverse", "Diverse English.txt", builder.ToString());
        result.Fixture = new() { Description = "One exactly 10 MiB UTF-8 ASCII document of unique lex######## tokens, a single sentence; substantially higher type/token ratio than the 200 MiB fixture.",
            Utf8BodyBytes = Encoding.UTF8.GetByteCount(document.Text), DocumentCount = 1, ExpectedTokens = expectedTokens,
            VocabularyScope = "Synthetic alphanumeric unique vocabulary, not natural-language distribution or arbitrary 200 MiB high-diversity capacity." };
        Measure(result, output, "diverse-word-frequencies", () =>
        {
            var frequencies = analysis.WordFrequencies([document]);
            Require(frequencies.TotalTokens == expectedTokens && frequencies.Rows.Count == expectedTokens, "Every diversity token must be unique.");
            return new() { TotalTokens = frequencies.TotalTokens, ResultRows = frequencies.Rows.Count };
        });
        Measure(result, output, "diverse-ngram-3", () =>
        {
            var rows = analysis.NGrams([document], 3);
            Require(rows.Count == expectedTokens - 2 && rows.All(r => r.Frequency == 1), "Every diversity trigram must occur once.");
            return new() { TotalTokens = expectedTokens, ResultRows = rows.Count, SequenceOccurrences = rows.Sum(r => r.Frequency) };
        });
    }

    private static TextDocument FixedUtf8Document(string id, string repeatedText, int targetBytes)
    {
        var sentenceBytes = Encoding.UTF8.GetByteCount(repeatedText);
        var repetitions = targetBytes / sentenceBytes;
        var builder = new StringBuilder(repeatedText.Length * repetitions + targetBytes % sentenceBytes);
        for (var i = 0; i < repetitions; i++) builder.Append(repeatedText);
        builder.Append(' ', targetBytes % sentenceBytes);
        return new(id, id + ".txt", builder.ToString());
    }

    private static TextDocument[] AccelerationDocuments(int count, int bytesPerDocument, out long expectedTokens)
    {
        const string sentence = "the quick brown fox jumps over the lazy dog. corpus analysis counts words and preserves original positions. ";
        var documents = new TextDocument[count]; expectedTokens = 0;
        for (var index = 0; index < count; index++)
        {
            var marker = $"zzmarker{index:D3} ";
            var repetitions = (bytesPerDocument - marker.Length) / sentence.Length;
            var builder = new StringBuilder(bytesPerDocument).Append(marker);
            for (var repeat = 0; repeat < repetitions; repeat++) builder.Append(sentence);
            builder.Append(' ', bytesPerDocument - builder.Length);
            documents[index] = new(index.ToString(), $"Benchmark {index}", builder.ToString());
            expectedTokens += 1L + repetitions * 17L;
        }
        return documents;
    }

    private static void RunAcceleration(TextAnalysisService analysis, ScenarioResult result, string output)
    {
        var documents = AccelerationDocuments(16, MiB / 2, out var expectedTokens);
        result.Fixture = new() { Description = $"16 x 512 KiB ASCII repeated-vocabulary documents; workers={analysis.ExecutionOptions.MaxDegreeOfParallelism}; 64 MiB estimated parallel-work budget. All source text is already loaded. Both policies use the new SIMD path; comparison isolates document parallelism.",
            Utf8BodyBytes = documents.Sum(d => (long)Encoding.UTF8.GetByteCount(d.Text)), DocumentCount = documents.Length, ExpectedTokens = expectedTokens,
            VocabularyScope = "Bounded CPU engine comparison; no import, UI, disk cache, arbitrary vocabulary or GPU speed claim." };
        // Warm the same paths before either measured policy to reduce tier/JIT bias.
        var warm = new[] { new TextDocument("warm", "warm", "the red fox runs. the red fox walks.") };
        analysis.AnalyzeCorpus(warm); analysis.ResearchSequences(warm, 3); analysis.ResearchCollocates(warm, new("fox")); analysis.ResearchKwic(warm, new SearchOptions("fox"));
        Measure(result, output, "corpus-profile", () =>
        {
            var profile = analysis.AnalyzeCorpus(documents);
            Require(profile.Overview.Tokens == expectedTokens, "Profile must preserve exact token counts.");
            return new() { TotalTokens = profile.Overview.Tokens, ResultRows = profile.Rows.Count };
        });
        var search = new SearchOptions(@"zzmarker\d{3}", SearchMode.Regex);
        Measure(result, output, "research-kwic", () =>
        {
            var rows = analysis.ResearchKwic(documents, search);
            Require(rows.Count == documents.Length && rows.All(r => documents[int.Parse(r.Hit.DocumentId)].Text.Substring(r.Hit.Start, r.Hit.Length) == r.Hit.Match), "KWIC counts and source offsets must agree.");
            return new() { TotalTokens = expectedTokens, ResultRows = rows.Count, SearchHits = rows.Count };
        });
        Measure(result, output, "research-ngram-3", () =>
        {
            var sequences = analysis.ResearchSequences(documents, 3);
            return new() { TotalTokens = expectedTokens, ResultRows = sequences.Rows.Count, SequenceOccurrences = sequences.Rows.Sum(r => r.Frequency) };
        });
        Measure(result, output, "research-collocates", () =>
        {
            var collocates = analysis.ResearchCollocates(documents, search);
            Require(collocates.HitCount == documents.Length, "Collocate node count must agree.");
            return new() { TotalTokens = collocates.TotalTokens, SearchHits = collocates.HitCount, ResultRows = collocates.Candidates.Count, UniqueExposureTokens = collocates.UniqueExposureTokens };
        });
    }

    private static void RunAccelerationCache(ScenarioResult result, string output)
    {
        var documents = AccelerationDocuments(4, 64 * 1024, out var expectedTokens);
        var database = Path.Combine(Path.GetDirectoryName(output)!, "benchmark-index-" + Guid.NewGuid().ToString("N") + ".db");
        var cache = new SqliteAnalysisTokenCache(database);
        var engine = new TextAnalysisService(tokenCache: cache, executionOptions: new() { MaxDegreeOfParallelism = 1 });
        result.Fixture = new() { Description = "4 x 64 KiB ASCII documents, serial corpus profile: first index construction, disk token restore after clearing memory, then bounded hot-cache reuse. Index is derived and benchmark-specific.",
            Utf8BodyBytes = 4 * 64 * 1024, DocumentCount = 4, ExpectedTokens = expectedTokens,
            VocabularyScope = "Repeated ASCII words only. Cold index step includes SQLite posting writes; warm step includes dictionary aggregation." };
        StepCounts Run()
        {
            var profile = engine.AnalyzeCorpus(documents);
            Require(profile.Overview.Tokens == expectedTokens, "Indexed profile must preserve exact token counts.");
            return new() { TotalTokens = profile.Overview.Tokens, ResultRows = profile.Rows.Count };
        }
        Measure(result, output, "cold-index-build-and-profile", Run);
        cache.ClearMemoryCache();
        Measure(result, output, "disk-index-profile", Run);
        Measure(result, output, "memory-index-profile", Run);
        Require(cache.MemoryHits >= documents.Length, "The memory comparison must actually hit the hot token cache.");
        Require(cache.HotCacheBytes <= cache.HotCacheBudgetBytes, "Hot cache must respect its retention budget.");
    }

    private static void Measure(ScenarioResult scenario, string output, string name, Func<StepCounts> action)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        var beforeWorkingSet = process.WorkingSet64;
        var allocatedBefore = GC.GetTotalAllocatedBytes();
        var beforeGc = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
        Console.WriteLine($"[{scenario.Scenario}] {name}: start; workingSet={beforeWorkingSet / (double)MiB:F1} MiB");
        var watch = Stopwatch.StartNew();
        var counts = action();
        watch.Stop();
        process.Refresh();
        var step = new StepResult { Name = name, ElapsedMilliseconds = watch.Elapsed.TotalMilliseconds,
            WorkingSetBeforeBytes = beforeWorkingSet, WorkingSetAfterBytes = process.WorkingSet64,
            ProcessPeakWorkingSetBytes = process.PeakWorkingSet64, ManagedHeapAfterBytes = GC.GetTotalMemory(false),
            AllocatedBytes = GC.GetTotalAllocatedBytes() - allocatedBefore,
            GcCollections = new[] { GC.CollectionCount(0) - beforeGc[0], GC.CollectionCount(1) - beforeGc[1], GC.CollectionCount(2) - beforeGc[2] }, Counts = counts };
        scenario.Steps.Add(step);
        Save(output, scenario);
        Console.WriteLine($"[{scenario.Scenario}] {name}: {watch.Elapsed.TotalSeconds:F3}s; processPeak={step.ProcessPeakWorkingSetBytes / (double)MiB:F1} MiB; tokens={counts.TotalTokens}; hits={counts.SearchHits}; rows={counts.ResultRows}");
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Save<T>(string path, T value) => File.WriteAllText(path, JsonSerializer.Serialize(value, JsonOptions));

    private sealed class CapacityReport
    {
        public string Status { get; set; } = "running";
        public DateTimeOffset StartedUtc { get; set; }
        public DateTimeOffset? CompletedUtc { get; set; }
        public string OperatingSystem { get; set; } = RuntimeInformation.OSDescription;
        public string Architecture { get; set; } = RuntimeInformation.ProcessArchitecture.ToString();
        public string Framework { get; set; } = RuntimeInformation.FrameworkDescription;
        public int ProcessorCount { get; set; } = Environment.ProcessorCount;
        public long AvailableMemoryAtStartBytes { get; set; } = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        public string MeasurementScope { get; set; } = "Each fixture runs in an isolated process. Per-step processPeakWorkingSetBytes is the cumulative OS process peak since that worker started, including generated source text and previous steps, not an isolated per-operation allocation. AllocatedBytes reports allocation churn; managedHeapAfterBytes can include collectable results. Build is Release, fixture generation excluded from timed steps. This is a native engine benchmark, not UI responsiveness or install acceptance.";
        public List<ScenarioResult> Scenarios { get; set; } = [];
    }
    private sealed class ScenarioResult
    {
        public string Scenario { get; set; } = "";
        public string Status { get; set; } = "running";
        public int WorkerExitCode { get; set; }
        public DateTimeOffset StartedUtc { get; set; }
        public DateTimeOffset? CompletedUtc { get; set; }
        public string? Error { get; set; }
        public FixtureDescription? Fixture { get; set; }
        public List<StepResult> Steps { get; set; } = [];
    }
    private sealed class FixtureDescription
    {
        public string Description { get; set; } = "";
        public long Utf8BodyBytes { get; set; }
        public int DocumentCount { get; set; }
        public long? ExpectedTokens { get; set; }
        public long? ExpectedSearchHits { get; set; }
        public string VocabularyScope { get; set; } = "";
    }
    private sealed class StepResult
    {
        public string Name { get; set; } = "";
        public double ElapsedMilliseconds { get; set; }
        public long WorkingSetBeforeBytes { get; set; }
        public long WorkingSetAfterBytes { get; set; }
        public long ProcessPeakWorkingSetBytes { get; set; }
        public long ManagedHeapAfterBytes { get; set; }
        public long AllocatedBytes { get; set; }
        public int[] GcCollections { get; set; } = [];
        public StepCounts Counts { get; set; } = new();
    }
    private sealed class StepCounts
    {
        public long TotalTokens { get; set; }
        public long? SearchHits { get; set; }
        public long ResultRows { get; set; }
        public long? SequenceOccurrences { get; set; }
        public long? UniqueExposureTokens { get; set; }
    }
}
