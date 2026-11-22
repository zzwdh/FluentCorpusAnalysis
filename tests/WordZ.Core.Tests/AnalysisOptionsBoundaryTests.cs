using System.Text.Json;
using WordZ.Core.Analysis;
using WordZ.Core.Storage;

namespace WordZ.Core.Tests;

public sealed class AnalysisOptionsBoundaryTests
{
    [Fact]
    public void ResultFiltersReuseDiskTokensWithoutChangingPopulationOrSourcePositions()
    {
        using var workspace = new Workspace();
        var document = new TextDocument("1", "original", "The red fox. Red fox 😀");
        var indexPath = workspace.File("index.db");
        var seed = new SqliteAnalysisTokenCache(indexPath, hotCacheBudgetBytes: 0);
        var sourceTokens = new TextAnalysisService(tokenCache: seed).Tokenize(document).ToArray();
        var filters = new[]
        {
            new TokenizationOptions(Stopwords: new HashSet<string> { "the" }),
            new TokenizationOptions { StopwordLists = new[] { (IReadOnlySet<string>)new HashSet<string> { "red" } } },
            new TokenizationOptions { AllowwordLists = new[] { (IReadOnlySet<string>)new HashSet<string> { "red", "fox" }, new HashSet<string> { "fox" } } },
            new TokenizationOptions { AllowwordLists = new[] { (IReadOnlySet<string>)new HashSet<string> { "red", "fox" }, new HashSet<string> { "fox" } }, AllowlistMode = WordListCombination.All },
            new TokenizationOptions(RespectSentenceBoundaries: false)
        };
        foreach (var options in filters)
        {
            Assert.NotEqual(TextAnalysisService.TokenizationFingerprint(), TextAnalysisService.TokenizationFingerprint(options));
            Assert.Equal(TextAnalysisService.TokenIndexFingerprint(), TextAnalysisService.TokenIndexFingerprint(options));
            // Each iteration creates a new engine and cache with no memory entries. A hit must
            // come from the persisted index written before any result filters were selected.
            var disk = new SqliteAnalysisTokenCache(indexPath, hotCacheBudgetBytes: 0);
            disk.ClearMemoryCache();
            var counting = new CountingCache(disk);
            var indexed = new TextAnalysisService(tokenCache: counting);
            var baseline = new TextAnalysisService();
            var actual = indexed.AnalyzeCorpus(new[] { document }, options, sttrSegmentSize: 2);
            Same(baseline.AnalyzeCorpus(new[] { document }, options, sttrSegmentSize: 2), actual);
            Assert.Equal(5, actual.Overview.Tokens);
            Assert.Equal(3, actual.Overview.Types);
            Assert.Equal(2, actual.Overview.SentenceCount);
            Assert.Equal(sourceTokens, indexed.Tokenize(document, options).ToArray());
            var expectedHits = baseline.Search(document, new("red"), options);
            var actualHits = indexed.Search(document, new("red"), options);
            Assert.Equal(expectedHits.ToArray(), actualHits.ToArray());
            Assert.All(actualHits, hit => Assert.Equal("red", document.Text.Substring(hit.Start, hit.Length).ToLowerInvariant()));
            Same(baseline.ResearchSequences(new[] { document }, 2, options: options),
                indexed.ResearchSequences(new[] { document }, 2, options: options));
            Assert.Equal(0, counting.Writes);
            Assert.True(disk.GetStatus().Hits > 0);
            Assert.Equal(0, disk.GetStatus().Misses);
            Assert.Equal(0, disk.MemoryHits);
        }
    }

    [Theory]
    [InlineData("case")]
    [InlineData("lemma")]
    [InlineData("headword")]
    [InlineData("pos")]
    [InlineData("delimiter")]
    [InlineData("pattern")]
    [InlineData("punctuation")]
    [InlineData("chinese")]
    public void TokenRulesInvalidateThePersistentIndex(string rule)
    {
        using var workspace = new Workspace();
        var document = new TextDocument("1", "original", "Dogs/NN red-fox 数据语料标注系统!");
        var path = workspace.File("index.db");
        var original = new SqliteAnalysisTokenCache(path, hotCacheBudgetBytes: 0);
        new TextAnalysisService(tokenCache: original).Tokenize(document);
        var options = rule switch
        {
            "case" => new TokenizationOptions(CaseSensitive: true),
            "lemma" => new TokenizationOptions(LemmatizeEnglish: true),
            "headword" => new TokenizationOptions { Grouping = LexicalGrouping.Headword, HeadwordMap = new Dictionary<string, string> { ["Dogs"] = "canine" } },
            "pos" => new TokenizationOptions { ReadPosTags = true, Grouping = LexicalGrouping.Pos },
            "delimiter" => new TokenizationOptions { PosDelimiter = "|", ReadPosTags = true },
            "pattern" => new TokenizationOptions { TokenPattern = @"[\p{L}\p{N}-]+" },
            "punctuation" => new TokenizationOptions { ExcludePunctuation = false },
            "chinese" => new TokenizationOptions { CustomChineseWords = new[] { "数据语料标注系统" } },
            _ => throw new ArgumentOutOfRangeException(nameof(rule))
        };
        Assert.NotEqual(TextAnalysisService.TokenIndexFingerprint(), TextAnalysisService.TokenIndexFingerprint(options));
        var cache = new CountingCache(new SqliteAnalysisTokenCache(path, hotCacheBudgetBytes: 0));
        var expected = new TextAnalysisService().Tokenize(document, options);
        var actual = new TextAnalysisService(tokenCache: cache).Tokenize(document, options);
        Assert.Equal(expected.ToArray(), actual.ToArray());
        Assert.Equal(1, cache.Writes);
        var reopened = new CountingCache(new SqliteAnalysisTokenCache(path, hotCacheBudgetBytes: 0));
        Assert.Equal(expected.ToArray(), new TextAnalysisService(tokenCache: reopened).Tokenize(document, options).ToArray());
        Assert.Equal(0, reopened.Writes);
    }

    [Fact]
    public void TokenizationSnapshotOwnsNestedCollectionsAndPreservesStandardComparers()
    {
        var stopwords = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "The" };
        var additionalStops = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { "a" };
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "dog", "数据语料标注系统" };
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Dogs"] = "dog" };
        var chinese = new List<string> { "数据语料标注系统" };
        var stops = new List<IReadOnlySet<string>> { additionalStops };
        var allows = new List<IReadOnlySet<string>> { allowed };
        var options = new TokenizationOptions(Stopwords: stopwords)
        {
            Grouping = LexicalGrouping.Headword, HeadwordMap = map, CustomChineseWords = chinese,
            StopwordLists = stops, AllowwordLists = allows, TokenPatternTimeoutMilliseconds = 750
        };
        var snapshot = AnalysisOptionsSnapshot.Tokenization(options);
        var fingerprint = TextAnalysisService.TokenizationFingerprint(snapshot);
        var document = new TextDocument("1", "source", "Dogs the a 数据语料标注系统");
        var expected = new TextAnalysisService().AnalyzeCorpus(new[] { document }, snapshot);
        stopwords.Clear(); additionalStops.Clear(); allowed.Clear(); map["Dogs"] = "wolf";
        chinese[0] = "数据"; stops.Clear(); allows.Clear();
        Assert.Equal(fingerprint, TextAnalysisService.TokenizationFingerprint(snapshot));
        Assert.NotEqual(fingerprint, TextAnalysisService.TokenizationFingerprint(options));
        Same(expected, new TextAnalysisService().AnalyzeCorpus(new[] { document }, snapshot));
        Assert.True(snapshot.Stopwords!.Contains("THE"));
        Assert.True(snapshot.StopwordLists![0].Contains("A"));
        Assert.Equal("dog", snapshot.HeadwordMap!["DOGS"]);
        Assert.Equal("数据语料标注系统", Assert.Single(snapshot.CustomChineseWords!));
        Assert.False(snapshot.Stopwords is ISet<string>);
        Assert.False(snapshot.HeadwordMap is IDictionary<string, string>);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)snapshot.CustomChineseWords!)[0] = "changed");
        Assert.Throws<NotSupportedException>(() => ((IList<IReadOnlySet<string>>)snapshot.AllowwordLists!).Clear());
        var secondSnapshot = AnalysisOptionsSnapshot.Tokenization(snapshot);
        Assert.True(secondSnapshot.Stopwords!.Contains("THE"));
        Assert.Equal("dog", secondSnapshot.HeadwordMap!["DOGS"]);
    }

    [Fact]
    public void QuerySnapshotOwnsAdvancedQueriesConditionsAndSequenceTokens()
    {
        var queries = new List<SearchOptions> { new("fox") };
        var conditions = new List<ContextCondition> { new(new("red"), 1, 0) };
        var sequence = new List<string> { "red", "fox" };
        var search = new SearchOptions("") { Advanced = new(queries, conditions) };
        var query = new ResearchConcordanceQuery(search, sequence);
        var snapshot = AnalysisOptionsSnapshot.Concordance(query);
        var document = new TextDocument("1", "source", "red fox blue fox");
        var expected = new TextAnalysisService().ResearchMatches(document, snapshot);
        Assert.Equal("red fox", document.Text.Substring(Assert.Single(expected).Start, expected[0].Length));
        queries[0] = new("blue"); conditions.Clear(); sequence.Clear();
        Assert.Equal("fox", Assert.Single(snapshot.Search.Advanced!.Queries).Query);
        Assert.Equal("red", Assert.Single(snapshot.Search.Advanced.ContextConditions).Search.Query);
        Assert.Equal(new[] { "red", "fox" }, snapshot.SequenceTokens);
        Assert.Equal(expected.ToArray(), new TextAnalysisService().ResearchMatches(document, snapshot).ToArray());
        Assert.Throws<NotSupportedException>(() => ((IList<SearchOptions>)snapshot.Search.Advanced.Queries).Clear());
    }

    [Fact]
    public void OwnedQuerySnapshotsReuseTheCompleteFrozenGraph()
    {
        var queries = Enumerable.Range(0, AdvancedQueryPlan.MaximumQueries).Select(index => new SearchOptions("term" + index)).ToArray();
        var conditions = Enumerable.Range(0, AdvancedQueryPlan.MaximumConditions).Select(index => new ContextCondition(new("context" + index))).ToArray();
        var sequence = new[] { "term0", "*" };
        var original = new ResearchConcordanceQuery(new SearchOptions("") { Advanced = new(queries, conditions) }, sequence);
        var snapshot = AnalysisOptionsSnapshot.Concordance(original);
        Assert.NotSame(original, snapshot);
        Assert.NotSame(original.Search.Advanced!.Queries, snapshot.Search.Advanced!.Queries);
        Assert.Equal(AdvancedQueryPlan.MaximumQueries, snapshot.Search.Advanced.Queries.Count);
        Assert.Equal(AdvancedQueryPlan.MaximumConditions, snapshot.Search.Advanced.ContextConditions.Count);
        for (var row = 0; row < 1000; row++)
        {
            Assert.Same(snapshot.Search, AnalysisOptionsSnapshot.Search(snapshot.Search));
            Assert.Same(snapshot, AnalysisOptionsSnapshot.Concordance(snapshot));
        }
        queries[0] = new("changed"); conditions[0] = new(new("changed")); sequence[0] = "changed";
        Assert.Equal("term0", snapshot.Search.Advanced.Queries[0].Query);
        Assert.Equal("context0", snapshot.Search.Advanced.ContextConditions[0].Search.Query);
        Assert.Equal("term0", snapshot.SequenceTokens![0]);
        Assert.Throws<NotSupportedException>(() => ((IList<SearchOptions>)snapshot.Search.Advanced.Queries).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<ContextCondition>)snapshot.Search.Advanced.ContextConditions).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)snapshot.SequenceTokens).Clear());
        var scalar = new SearchOptions("fox");
        Assert.Same(scalar, AnalysisOptionsSnapshot.Search(scalar));
        var scalarConcordance = new ResearchConcordanceQuery(scalar);
        Assert.Same(scalarConcordance, AnalysisOptionsSnapshot.Concordance(scalarConcordance));
    }

    [Fact]
    public void ExternalReadOnlyWrappersAreCopiedAndCannotBypassNestedQueryValidation()
    {
        var queries = new[] { new SearchOptions("fox") };
        var conditions = new[] { new ContextCondition(new("red")) };
        var sequence = new[] { "red", "fox" };
        var search = new SearchOptions("") { Advanced = new(Array.AsReadOnly(queries), Array.AsReadOnly(conditions)) };
        var original = new ResearchConcordanceQuery(search, Array.AsReadOnly(sequence));
        var first = AnalysisOptionsSnapshot.Concordance(original);
        queries[0] = new("blue"); conditions[0] = new(new("green")); sequence[0] = "blue";
        var second = AnalysisOptionsSnapshot.Concordance(original);
        Assert.NotSame(first, second);
        Assert.Equal("fox", first.Search.Advanced!.Queries[0].Query);
        Assert.Equal("red", first.Search.Advanced.ContextConditions[0].Search.Query);
        Assert.Equal("red", first.SequenceTokens![0]);
        Assert.Equal("blue", second.Search.Advanced!.Queries[0].Query);
        Assert.Equal("green", second.Search.Advanced.ContextConditions[0].Search.Query);
        Assert.Equal("blue", second.SequenceTokens![0]);
        var nested = new SearchOptions("invalid") { Advanced = new([], []) };
        var withExternalQueries = first.Search with
        {
            Advanced = first.Search.Advanced with { Queries = Array.AsReadOnly(new[] { nested }) }
        };
        var withExternalConditions = first.Search with
        {
            Advanced = first.Search.Advanced with { ContextConditions = Array.AsReadOnly(new[] { new ContextCondition(nested) }) }
        };
        Assert.Throws<ArgumentException>(() => AnalysisOptionsSnapshot.Search(withExternalQueries));
        Assert.Throws<ArgumentException>(() => AnalysisOptionsSnapshot.Search(withExternalConditions));
    }

    [Fact]
    public void ReusingAnEditedChineseDictionaryListRebuildsItsTrie()
    {
        var words = new List<string> { "数据语料标注系统" };
        var options = new TokenizationOptions { CustomChineseWords = words };
        var document = new TextDocument("1", "source", "数据语料标注系统正在运行");
        var engine = new TextAnalysisService();
        Assert.Equal("数据语料标注系统", engine.Tokenize(document, options)[0].Surface);
        words[0] = "数据语料";
        var actual = engine.Tokenize(document, options);
        Assert.Equal("数据语料", actual[0].Surface);
        Assert.Equal(new TextAnalysisService().Tokenize(document, options).ToArray(), actual.ToArray());
        Assert.All(actual, token => Assert.Equal(token.Surface, document.Text.Substring(token.Start, token.Length)));
    }

    private static void Same<T>(T expected, T actual)
        => Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));

    private sealed class CountingCache(IAnalysisTokenCache inner) : IAnalysisTokenCache
    {
        public int Writes { get; private set; }
        public IReadOnlyList<AnalysisToken>? TryRead(TextDocument document, string fingerprint, CancellationToken cancellationToken = default)
            => inner.TryRead(document, fingerprint, cancellationToken);
        public void Write(TextDocument document, string fingerprint, IReadOnlyList<AnalysisToken> tokens, CancellationToken cancellationToken = default)
        { Writes++; inner.Write(document, fingerprint, tokens, cancellationToken); }
        public IReadOnlyList<TextMatch>? TrySearchLiteral(TextDocument document, string fingerprint, string normalizedQuery, int maxMatches, CancellationToken cancellationToken = default)
            => inner.TrySearchLiteral(document, fingerprint, normalizedQuery, maxMatches, cancellationToken);
    }

    private sealed class Workspace : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "wordz-options-" + Guid.NewGuid().ToString("N"));
        public Workspace() => Directory.CreateDirectory(_root);
        public string File(string name) => Path.Combine(_root, name);
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
