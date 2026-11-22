using System.Text.Json;
using WordZ.Core.Analysis;
using WordZ.Core.Statistics;
using WordZ.Core.Storage;

namespace WordZ.Core.Tests;

public sealed class SequenceBoundaryAndPreparedProfileTests
{
    private static readonly TokenizationOptions Rules = new() { TokenPattern = "a b|b c|[a-z]" };
    private static readonly TextDocument[] Documents = [new("a", "Space", "a b c"), new("b", "Tab", "a\tb c")];

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void OrdinaryAndResearchSequencesKeepTokenBoundariesAndRanges(int workers)
    {
        var engine = new TextAnalysisService(executionOptions: new() { MaxDegreeOfParallelism = workers });
        var ordinary = engine.NGrams(Documents, 2, Rules);
        Assert.Equal(2, ordinary.Count);
        Assert.All(ordinary, row => { Assert.Equal(1, row.Frequency); Assert.Equal(1, row.DocumentCount); Assert.Equal(2, row.Tokens!.Count); });
        Assert.Contains(ordinary, row => row.Tokens!.SequenceEqual(new[] { "a b", "c" }));
        Assert.Contains(ordinary, row => row.Tokens!.SequenceEqual(new[] { "a", "b c" }));
        var research = engine.ResearchSequences(Documents, 2, options: Rules);
        Assert.Equal(2, research.Population);
        Assert.Equal(2, research.Rows.Count);
        Assert.Equal(2, research.Rows.Select(row => row.Pattern).Distinct().Count());
        foreach (var row in research.Rows)
        {
            Assert.Equal(1, row.Frequency); Assert.Equal(1, row.DocumentRange); Assert.Equal(1, row.SentenceRange);
            var lookup = new ResearchConcordanceQuery(new(""), row.PatternTokens) { OpenSlotPositions = [] };
            var hit = Assert.Single(engine.ResearchKwic(Documents, lookup, options: Rules));
            Assert.Equal(row.PatternTokens, engine.Tokenize(Documents.Single(document => document.Id == hit.Hit.DocumentId), Rules).Select(token => token.Normalized));
        }
    }

    [Fact]
    public void OpenSlotVariantsRetainDifferentBoundariesEvenWhenTheirJoinedTextMatches()
    {
        TextDocument[] documents = [new("a", "Space", "x a b c"), new("b", "Tab", "x a\tb c")];
        var engine = new TextAnalysisService();
        var row = Assert.Single(engine.ResearchSequences(documents, 3, openSlotPositions: [1, 2], options: Rules).Rows);
        Assert.Equal(2, row.Frequency); Assert.Equal(2, row.DocumentRange); Assert.Equal(2, row.Variants.Count);
        Assert.All(row.Variants, variant => Assert.Equal(1, variant.Frequency));
        foreach (var variant in row.Variants)
        {
            var lookup = new ResearchConcordanceQuery(new(""), variant.Tokens) { OpenSlotPositions = [] };
            Assert.Single(engine.ResearchKwic(documents, lookup, options: Rules));
        }
        var patternLookup = new ResearchConcordanceQuery(new(""), row.PatternTokens) { OpenSlotPositions = [1, 2] };
        Assert.Equal(2, engine.ResearchKwic(documents, patternLookup, options: Rules).Count);
    }

    [Fact]
    public void ComparisonUsesStructuredSequenceIdentityInsteadOfDisplayedText()
    {
        var engine = new TextAnalysisService();
        var target = engine.ResearchFrequencies([Documents[0]], ResearchItemSource.NGram, n: 2, options: Rules);
        var reference = engine.ResearchFrequencies([Documents[1]], ResearchItemSource.NGram, n: 2, options: Rules);
        var comparison = KeywordComparison.Compare(target, reference);
        Assert.Equal(2, comparison.Rows.Count);
        Assert.Contains(comparison.Rows, row => row.TargetFrequency == 1 && row.ReferenceFrequency == 0 && row.Tokens!.SequenceEqual(new[] { "a b", "c" }));
        Assert.Contains(comparison.Rows, row => row.TargetFrequency == 0 && row.ReferenceFrequency == 1 && row.Tokens!.SequenceEqual(new[] { "a", "b c" }));
    }

    [Fact]
    public void LiteralAsteriskAndOpenSlotSurviveSnapshotAndSerialization()
    {
        var engine = new TextAnalysisService();
        var document = new TextDocument("a", "Symbols", "* x a x");
        var options = new TokenizationOptions { ExcludePunctuation = false, TokenPattern = @"\*|[a-z]+" };
        var mutableSlots = new List<int>();
        var literal = AnalysisOptionsSnapshot.Concordance(new(new(""), ["*", "x"]) { OpenSlotPositions = mutableSlots });
        mutableSlots.Add(0);
        var restored = JsonSerializer.Deserialize<ResearchConcordanceQuery>(JsonSerializer.Serialize(literal))!;
        Assert.Empty(restored.OpenSlotPositions!);
        Assert.Equal("* x", document.Text.Substring(Assert.Single(engine.ResearchMatches(document, restored, options)).Start, 3));
        Assert.Equal(2, engine.ResearchMatches(document, restored with { OpenSlotPositions = [0] }, options).Count);
        Assert.Equal(2, engine.ResearchMatches(document, restored with { OpenSlotPositions = null }, options).Count);
    }

    [Fact]
    public void ProfilesCaptureMutableRulesAndDerivedRecordsCannotReuseStalePreparation()
    {
        var engine = new TextAnalysisService();
        var map = new Dictionary<string, string> { ["Cats"] = "animal", ["cats"] = "animal" };
        var options = new TokenizationOptions { Grouping = LexicalGrouping.Headword, HeadwordMap = map };
        var prepared = engine.PrepareTokenization(options);
        var fingerprint = TextAnalysisService.TokenIndexFingerprint(prepared);
        Assert.Same(prepared, engine.PrepareTokenization(prepared));
        Assert.Same(fingerprint, TextAnalysisService.TokenIndexFingerprint(prepared));
        map["cats"] = "pet";
        var document = new TextDocument("a", "Source", "Cats cats");
        Assert.All(engine.Tokenize(document, prepared), token => Assert.Equal("animal", token.Normalized));
        var changed = prepared with { CaseSensitive = true, HeadwordMap = map };
        Assert.NotEqual(fingerprint, TextAnalysisService.TokenIndexFingerprint(changed));
        Assert.Equal(new[] { "animal", "pet" }, engine.Tokenize(document, changed).Select(token => token.Normalized));
        Assert.Throws<ArgumentException>(() => engine.PrepareTokenization(options));
    }

    [Fact]
    public void ACorpusRequestCapturesRulesBeforeWorkersObserveExternalEdits()
    {
        var map = new Dictionary<string, string> { ["red"] = "original" };
        var engine = new TextAnalysisService(executionOptions: new()
        {
            MaxDegreeOfParallelism = 1,
            EnterWorkerScope = () => { map["red"] = "changed"; return new NoopScope(); }
        });
        var documents = Enumerable.Range(0, 12).Select(index => new TextDocument(index.ToString(), "Source", "red red")).ToArray();
        var result = engine.AnalyzeCorpus(documents, new() { HeadwordMap = map, Grouping = LexicalGrouping.Headword });
        var row = Assert.Single(result.Rows);
        Assert.Equal("original", row.Word); Assert.Equal(24, row.Frequency); Assert.Equal(12, row.DocumentCount);
    }

    [Fact]
    public void PersistentIndexesKeepStructuredSequencesIdenticalWhenWarm()
    {
        var directory = Path.Combine(Path.GetTempPath(), "wordz-sequence-boundary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var cache = new SqliteAnalysisTokenCache(Path.Combine(directory, "index.db"));
            var engine = new TextAnalysisService(tokenCache: cache);
            var cold = engine.ResearchSequences(Documents, 2, options: Rules);
            var hot = engine.ResearchSequences(Documents, 2, options: Rules);
            cache.ClearMemoryCache();
            var disk = engine.ResearchSequences(Documents, 2, options: Rules);
            Assert.Equal(JsonSerializer.Serialize(cold), JsonSerializer.Serialize(hot));
            Assert.Equal(JsonSerializer.Serialize(cold), JsonSerializer.Serialize(disk));
            Assert.Equal(2, disk.Rows.Count);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class NoopScope : IDisposable { public void Dispose() { } }
}
