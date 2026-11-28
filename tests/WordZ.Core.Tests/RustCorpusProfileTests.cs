using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using WordZ.Core.Analysis;
using WordZ.Core.Storage;

namespace WordZ.Core.Tests;

public sealed class RustCorpusProfileTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 3)]
    [InlineData(4, 1000)]
    public void ProfileSimpleFrequenciesAndResearchFrequenciesMatch(int workers, int segmentSize)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var managed = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Managed, MaxDegreeOfParallelism = workers });
        var rust = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Rust, MaxDegreeOfParallelism = workers });
        TextDocument[] documents = [
            new("1", "one", "Red red fox. red FOX. Skip! ΣΆ 汉字 𠀀 red"),
            new("2", "two", "Dr. Red: fox fox; Skip 𠀀"),
            new("2", "duplicate", "ignored content"),
            new("3", "empty", ""),
            new("4", "punctuation", "?!")
        ];
        var options = new TokenizationOptions(Stopwords: new HashSet<string> { "skip" }) { ExcludePunctuation = false };
        var expected = managed.AnalyzeCorpus(documents, options, 100_000, segmentSize);
        Assert.Equal(expected.Overview, rust.AnalyzeCorpus(documents, options, 100_000, segmentSize).Overview);
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(rust.AnalyzeCorpus(documents, options, 100_000, segmentSize)));
        Assert.Equal(JsonSerializer.Serialize(managed.WordFrequencies(documents, options)),
            JsonSerializer.Serialize(rust.WordFrequencies(documents, options)));
        Assert.Equal(JsonSerializer.Serialize(managed.ResearchFrequencies(documents, ResearchItemSource.Word, options: options)),
            JsonSerializer.Serialize(rust.ResearchFrequencies(documents, ResearchItemSource.Word, options: options)));
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    public void SourceProfilesPreserveOrdinalOrderSentenceRangesAndFilters(bool caseSensitive, bool excludePunctuation, bool multi)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        string words = string.Join(" ", Enumerable.Range(0, 4096).Reverse().Select(id => $"Item{id:D5}"));
        string repeated = string.Concat(Enumerable.Repeat(" Dr. Gray skips. don't Skip\r\nStops; Stops? ", 150));
        var first = new TextDocument("first", "first", words + repeated);
        var docs = multi ? new[] { first, new TextDocument("second", "second", repeated + words) } : new[] { first };
        var options = new TokenizationOptions(CaseSensitive: caseSensitive, Stopwords: excludePunctuation ? null : new HashSet<string> { "skip" })
            { ExcludePunctuation = excludePunctuation };
        var managed = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Managed });
        var rust = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Rust });
        var expected = managed.AnalyzeCorpus(docs, options, sttrSegmentSize: 37);
        var actual = rust.AnalyzeCorpus(docs, options, sttrSegmentSize: 37);
        Assert.Equal(expected.Overview, actual.Overview);
        Assert.Equal(expected.Rows.ToArray(), actual.Rows.ToArray());
        Assert.Equal(managed.WordFrequencies(docs, options).Rows.ToArray(), rust.WordFrequencies(docs, options).Rows.ToArray());
    }

    [Fact]
    public void LexicalDetailsPreserveMemberIdentityOrderAndDocumentRanges()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        TextDocument[] docs = [new("a", "a", "red/NN Red/JJ red/JJ red/JJ"),
            new("b", "b", "Red/NN red/JJ red/NN"), new("a", "duplicate", "excluded/NN")];
        var options = new TokenizationOptions { Grouping = LexicalGrouping.Headword, ReadPosTags = true };
        var managed = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Managed });
        var rust = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Rust });
        var expected = managed.LexicalMembers(docs, options);
        Assert.True(expected.Count > 1);
        Assert.Equal(expected.ToArray(), rust.LexicalMembers(docs, options).ToArray());
    }

    [Fact]
    public void SingleDocumentProfileRunsInsideConfiguredWorkerScope()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        int entered = 0;
        MemoryStream? scope = null;
        var engine = new TextAnalysisService(executionOptions: new()
        {
            AnalysisBackend = AnalysisBackend.Rust,
            EnterWorkerScope = () => { entered++; return scope = new MemoryStream(); }
        });
        var profile = engine.AnalyzeCorpus([new("doc", "doc", "b a a")]);
        Assert.Equal(["a", "b"], profile.Rows.Select(row => row.Word).ToArray());
        Assert.Equal(1, entered);
        Assert.False(scope!.CanWrite);
    }

    [Fact]
    public void HotEncodingTracksDocumentIdentityAndReappliesWordFilters()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var database = Path.Combine(Path.GetTempPath(), $"wordz-profile-{Guid.NewGuid():N}.db");
        try
        {
            var cache = new SqliteAnalysisTokenCache(database);
            var engine = new TextAnalysisService(tokenCache: cache, executionOptions: new() { AnalysisBackend = AnalysisBackend.Rust });
            var first = new TextDocument("doc", "first", "alpha beta beta");
            _ = engine.AnalyzeCorpus([first]);
            var ranked = engine.AnalyzeCorpus([first], sttrSegmentSize: 1);
            Assert.Equal(["beta", "alpha"], ranked.Rows.Select(row => row.Word).ToArray());
            Assert.Equal(["beta", "alpha"], engine.WordFrequencies([first]).Rows.Select(row => row.Word).ToArray());
            Assert.Equal(1d, ranked.Overview.STTR);
            var filtered = engine.AnalyzeCorpus([first], new(Stopwords: new HashSet<string> { "beta" }));
            Assert.Equal(3, filtered.Overview.Tokens);
            Assert.Equal("alpha", Assert.Single(filtered.Rows).Word);
            Assert.True(cache.MemoryHits >= 2);
            var changed = engine.AnalyzeCorpus([first with { Text = "gamma gamma" }]);
            Assert.Equal("gamma", Assert.Single(changed.Rows).Word);
            Assert.Equal(2, changed.Overview.Tokens);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(database + suffix);
        }
    }
}
