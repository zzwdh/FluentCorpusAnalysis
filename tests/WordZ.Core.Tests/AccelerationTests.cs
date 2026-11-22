using System.Collections.Concurrent;
using System.Text.Json;
using WordZ.Core.Analysis;
using WordZ.Core.Storage;

namespace WordZ.Core.Tests;

public sealed class AccelerationTests
{
    [Fact]
    public void DocumentWorkersPreserveStatisticsRangesSequencesAndOriginalOffsets()
    {
        var documents = Enumerable.Range(0, 16).Select(i => new TextDocument(i.ToString(), "文档 " + i,
            i % 2 == 0 ? "The red fox runs. A red fox walks! café cafe\u0301 😀 我来到北京清华大学。" : "Blue fox red fox. The fox runs; café 𠮷语言研究。")).ToArray();
        var options = new TokenizationOptions(LemmatizeEnglish: true, Stopwords: new HashSet<string> { "the" })
        { CustomChineseWords = new[] { "语言研究" } };
        var serial = new TextAnalysisService(executionOptions: new() { MaxDegreeOfParallelism = 1 });
        var parallel = new TextAnalysisService(executionOptions: new() { MaxDegreeOfParallelism = 4 });
        var search = new SearchOptions("fox");
        Same(serial.AnalyzeCorpus(documents, options, sttrSegmentSize: 3), parallel.AnalyzeCorpus(documents, options, sttrSegmentSize: 3));
        Same(serial.WordFrequencies(documents, options), parallel.WordFrequencies(documents, options));
        Same(serial.NGrams(documents, 3, options), parallel.NGrams(documents, 3, options));
        Same(serial.Collocates(documents, search, tokenization: options), parallel.Collocates(documents, search, tokenization: options));
        Same(serial.LexicalMembers(documents, options), parallel.LexicalMembers(documents, options));
        Same(serial.Kwic(documents, search, tokenization: options), parallel.Kwic(documents, search, tokenization: options));
        Same(serial.ResearchKwic(documents, search, options: options), parallel.ResearchKwic(documents, search, options: options));
        Same(serial.ResearchSequences(documents, 3, openSlotPositions: new[] { 1 }, options: options),
            parallel.ResearchSequences(documents, 3, openSlotPositions: new[] { 1 }, options: options));
        Same(serial.ResearchCollocates(documents, search, options: options), parallel.ResearchCollocates(documents, search, options: options));
        foreach (var hit in parallel.ResearchKwic(documents, search, options: options))
            Assert.Equal(hit.Hit.Match, documents.Single(d => d.Id == hit.Hit.DocumentId).Text.Substring(hit.Hit.Start, hit.Hit.Length));
        // Duplicate IDs must still be counted once and retain their first source position.
        Same(parallel.AnalyzeCorpus(documents), parallel.AnalyzeCorpus(documents.Concat(documents).ToArray()));
    }

    [Fact]
    public void ParallelWorkIsBoundedAndWorkerScopesAreRestoredOnTheirOwningThread()
    {
        var tracker = new WorkerTracker();
        var engine = new TextAnalysisService(executionOptions: new()
        { MaxDegreeOfParallelism = 3, EnterWorkerScope = tracker.Enter });
        var documents = Enumerable.Range(0, 12).Select(i => new TextDocument(i.ToString(), "d", "red fox red fox")).ToArray();
        Assert.Equal(48, engine.AnalyzeCorpus(documents).Overview.Tokens);
        Assert.InRange(tracker.Peak, 1, 3); Assert.Equal(12, tracker.Entered);
        Assert.Equal(0, tracker.Active); Assert.Empty(tracker.WrongThreads);
        tracker.Reset();
        engine.ExecutionOptions = engine.ExecutionOptions with { EnergySaver = true };
        engine.AnalyzeCorpus(documents);
        Assert.Equal(1, tracker.Peak);
        tracker.Reset();
        engine.ExecutionOptions = engine.ExecutionOptions with { EnergySaver = false, MemoryBudgetBytes = 1 };
        engine.AnalyzeCorpus(documents);
        Assert.Equal(1, tracker.Peak); // The budget restricts workers, not valid single-document inputs.
    }

    [Fact]
    public void CancellationStopsWorkersAndReleasesAllScopes()
    {
        using var cancellation = new CancellationTokenSource();
        var tracker = new WorkerTracker();
        var calls = 0;
        var engine = new TextAnalysisService(executionOptions: new()
        {
            MaxDegreeOfParallelism = 4,
            EnterWorkerScope = () =>
            {
                var scope = tracker.Enter();
                if (Interlocked.Increment(ref calls) == 3) cancellation.Cancel();
                return scope;
            }
        });
        var documents = Enumerable.Range(0, 20).Select(i => new TextDocument(i.ToString(), "d", "red fox red fox")).ToArray();
        Assert.ThrowsAny<OperationCanceledException>(() => engine.AnalyzeCorpus(documents, cancellationToken: cancellation.Token));
        Assert.Equal(0, tracker.Active); Assert.Empty(tracker.WrongThreads);
    }

    [Fact]
    public void ARunningAnalysisAdoptsPowerChangesAtTheNextDocumentBatch()
    {
        var tracker = new WorkerTracker(); var laterConcurrency = new ConcurrentBag<int>();
        var entered = 0;
        var engine = new TextAnalysisService();
        engine.ExecutionOptions = new()
        {
            MaxDegreeOfParallelism = 3,
            EnterWorkerScope = () =>
            {
                var number = Interlocked.Increment(ref entered);
                if (number == 1) engine.ExecutionOptions = engine.ExecutionOptions with { EnergySaver = true };
                var scope = tracker.Enter();
                if (number > 3) laterConcurrency.Add(Volatile.Read(ref tracker.Active));
                return scope;
            }
        };
        var documents = Enumerable.Range(0, 12).Select(i => new TextDocument(i.ToString(), "d", "red fox")).ToArray();
        Assert.Equal(24, engine.AnalyzeCorpus(documents).Overview.Tokens);
        Assert.Equal(9, laterConcurrency.Count); Assert.All(laterConcurrency, active => Assert.Equal(1, active));
        Assert.Equal(0, tracker.Active);
    }

    [Theory]
    [InlineData("ASCII123's next café cafe\u0301 𠮷中文 😀 Z9", "ASCII123's")]
    [InlineData("A\u0301BC next", "A\u0301BC")]
    [InlineData("abc’def 中文xyz 123", "abc’def")]
    public void VectorizedAsciiRunsResumeUnicodeAndApostropheRules(string source, string firstToken)
    {
        var tokens = new TextAnalysisService().Tokenize(new("1", "source", source));
        Assert.Equal(firstToken, tokens[0].Surface);
        foreach (var token in tokens) Assert.Equal(token.Surface, source.Substring(token.Start, token.Length));
        Assert.Equal(0, tokens[0].Start);
    }

    [Fact]
    public void HotTokensAreImmutableBoundedAndInvalidatedBySourceRulesAndRemoval()
    {
        using var workspace = new Workspace();
        var cache = new SqliteAnalysisTokenCache(workspace.File("index.db"));
        var engine = new TextAnalysisService();
        var a = new TextDocument("a", "a", "red fox");
        var b = a with { Id = "b" }; var c = a with { Id = "c" };
        var tokens = engine.Tokenize(a).ToList();
        cache.Write(a, "rules", tokens);
        var oneEntry = cache.HotCacheBytes;
        Assert.True(oneEntry > 0);
        cache.HotCacheBudgetBytes = oneEntry * 2;
        tokens.Clear();
        var hot = cache.TryRead(a, "rules")!;
        Assert.Equal(2, hot.Count);
        Assert.Throws<NotSupportedException>(() => ((IList<AnalysisToken>)hot).Clear());
        cache.Write(b, "rules", engine.Tokenize(b)); cache.TryRead(a, "rules");
        cache.Write(c, "rules", engine.Tokenize(c));
        Assert.True(cache.HotCacheBytes <= cache.HotCacheBudgetBytes);
        var before = cache.MemoryHits;
        Assert.NotNull(cache.TryRead(b, "rules"));
        Assert.Equal(before, cache.MemoryHits); // B was least recently used and came from disk.
        Assert.Null(cache.TryRead(a with { Text = "blue fox" }, "rules"));
        Assert.Null(cache.TryRead(a, "other rules"));
        cache.Write(a with { Text = "blue fox" }, "rules", engine.Tokenize(a with { Text = "blue fox" }));
        Assert.Null(cache.TryRead(a, "rules"));
        cache.RemoveDocuments(new[] { "a" }); Assert.Null(cache.TryRead(a with { Text = "blue fox" }, "rules"));
        cache.PruneDocuments(new HashSet<string> { "c" }); Assert.Null(cache.TryRead(b, "rules"));
        cache.ClearMemoryCache(); Assert.Equal(0, cache.HotCacheBytes);
        Assert.NotNull(cache.TryRead(c, "rules"));
        cache.HotCacheBudgetBytes = 0; Assert.Equal(0, cache.HotCacheBytes);
        cache.Clear(); Assert.Null(cache.TryRead(c, "rules"));
    }

    [Fact]
    public async Task BatchLoadPreservesRequestedOrderAndAllDocumentFieldsAcrossQueryChunks()
    {
        using var workspace = new Workspace();
        var repository = new CorpusRepository(workspace.File("library.db")); await repository.InitializeAsync();
        var entries = new List<long>();
        for (var i = 0; i < 405; i++) entries.Add((await repository.ImportDocumentAsync("文本" + i, "body 😀 " + i, "source" + i)).Id);
        await repository.DeleteDocumentAsync(entries[10]);
        var requested = entries.AsEnumerable().Reverse().Concat(new[] { entries[4], long.MaxValue }).ToArray();
        var loaded = await repository.LoadDocumentsAsync(requested);
        Assert.Equal(entries.AsEnumerable().Reverse(), loaded.Select(d => d.Id));
        Assert.NotNull(loaded.Single(d => d.Id == entries[10]).DeletedAt);
        Assert.Equal(await repository.LoadDocumentAsync(entries[0]), loaded[^1]);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.LoadDocumentsAsync(entries, cancelled.Token));
        Assert.Empty(await repository.LoadDocumentsAsync(Array.Empty<long>()));
    }

    private static void Same<T>(T expected, T actual) => Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));

    private sealed class WorkerTracker
    {
        public int Active, Peak, Entered;
        public ConcurrentBag<int> WrongThreads { get; } = new();
        public IDisposable Enter()
        {
            var active = Interlocked.Increment(ref Active); Interlocked.Increment(ref Entered);
            int peak;
            while (active > (peak = Volatile.Read(ref Peak)) && Interlocked.CompareExchange(ref Peak, active, peak) != peak) { }
            Thread.Sleep(10);
            return new WorkerScope(this, Environment.CurrentManagedThreadId);
        }
        public void Reset() { Assert.Equal(0, Active); Peak = 0; Entered = 0; }
        private sealed class WorkerScope(WorkerTracker owner, int thread) : IDisposable
        {
            public void Dispose()
            {
                if (thread != Environment.CurrentManagedThreadId) owner.WrongThreads.Add(thread);
                Interlocked.Decrement(ref owner.Active);
            }
        }
    }

    private sealed class Workspace : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "wordz-acceleration-" + Guid.NewGuid().ToString("N"));
        public Workspace() => Directory.CreateDirectory(_root);
        public string File(string name) => Path.Combine(_root, name);
        public void Dispose()
        {
            var full = Path.GetFullPath(_root);
            if (!full.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("wordz-acceleration-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected temporary workspace.");
            Directory.Delete(full, recursive: true);
        }
    }
}
