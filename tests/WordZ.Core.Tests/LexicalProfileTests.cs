using WordZ.Core.Analysis;

namespace WordZ.Core.Tests;

public sealed class LexicalProfileTests
{
    private readonly TextAnalysisService _engine = new();
    private static readonly IReadOnlyDictionary<string, string> Map = new Dictionary<string, string> { ["runs"] = "run", ["ran"] = "run", ["dogs"] = "dog" };

    [Fact]
    public void EditableHeadwordsAggregateMembersAndPreserveOriginalSpans()
    {
        var doc = new TextDocument("a", "original", "runs ran dogs dog");
        var options = new TokenizationOptions { Grouping = LexicalGrouping.Headword, HeadwordMap = Map };
        var words = _engine.WordFrequencies(new[] { doc }, options);
        Assert.Equal(2, words.Rows.Single(r => r.Word == "run").Frequency);
        Assert.Equal(2, words.Rows.Single(r => r.Word == "dog").Frequency);
        var members = _engine.LexicalMembers(new[] { doc }, options);
        Assert.Equal(new[] { "ran", "runs" }, members.Where(m => m.Group == "run").Select(m => m.Surface).Order().ToArray());
        var matches = _engine.ResearchMatches(doc, new(new SearchOptions(""), new[] { "run" }), options);
        Assert.Equal(new[] { "runs", "ran" }, matches.Select(m => doc.Text.Substring(m.Start, m.Length)).ToArray());
    }

    [Fact]
    public void PosAndHeadwordPosUseExistingAnnotationsAndKeepLexicalOffsets()
    {
        var doc = new TextDocument("a", "tagged", "runs/VB ran/VBD dogs/NNS dog/NN");
        var options = new TokenizationOptions { ReadPosTags = true, Grouping = LexicalGrouping.Pos, HeadwordMap = Map };
        var tokens = _engine.Tokenize(doc, options);
        Assert.Equal(4, tokens.Count); Assert.Equal(new[] { "vb", "vbd", "nns", "nn" }, tokens.Select(t => t.Normalized));
        Assert.All(tokens, t => Assert.Equal(t.Surface, doc.Text.Substring(t.Start, t.Length)));
        var posHit = Assert.Single(_engine.Search(doc, new("vbd"), options)); Assert.Equal("ran", doc.Text.Substring(posHit.Start, posHit.Length));
        options = options with { Grouping = LexicalGrouping.HeadwordPos };
        var hit = Assert.Single(_engine.ResearchMatches(doc, new(new SearchOptions("runs") { MatchSurface = true }, new[] { "run/vb" }), options));
        Assert.Equal("runs", doc.Text.Substring(hit.Start, hit.Length));
        Assert.Equal("run/vb", _engine.LexicalMembers(new[] { doc }, options).Single(m => m.Surface == "runs").Group);
    }

    [Fact]
    public void PosGroupingCannotBeEnabledWithoutAnnotatedInputMode()
        => Assert.Throws<ArgumentException>(() => _engine.Tokenize(new("a", "plain", "plain"), new() { Grouping = LexicalGrouping.Pos }));

    [Fact]
    public void MultipleStopAndAllowListsFilterCandidatesWithoutJoiningOrChangingRawPopulation()
    {
        var doc = new TextDocument("a", "source", "alpha the beta gamma");
        var options = new TokenizationOptions(Stopwords: new HashSet<string> { "the" })
        {
            StopwordLists = new IReadOnlySet<string>[] { new HashSet<string> { "gamma" } },
            AllowwordLists = new IReadOnlySet<string>[] { new HashSet<string> { "alpha", "beta" }, new HashSet<string> { "beta" } }
        };
        var union = _engine.AnalyzeCorpus(new[] { doc }, options);
        Assert.Equal(4, union.Overview.Tokens); Assert.Equal(2, union.Overview.IncludedTokens);
        Assert.Equal(new[] { "alpha", "beta" }, union.Rows.Select(r => r.Word).Order().ToArray());
        Assert.DoesNotContain(_engine.ResearchSequences(new[] { doc }, 2, options: options).Rows, row => row.Pattern == "alpha beta");
        Assert.Equal("beta", Assert.Single(_engine.WordFrequencies(new[] { doc }, options with { AllowlistMode = WordListCombination.All }).Rows).Word);
    }

    [Fact]
    public void PunctuationInclusionIsExplicitAndUnicodeSafe()
    {
        var doc = new TextDocument("a", "source", "word 😀!?");
        Assert.Single(_engine.WordFrequencies(new[] { doc }).Rows);
        var options = new TokenizationOptions { ExcludePunctuation = false };
        Assert.Equal(4, _engine.WordFrequencies(new[] { doc }, options).TotalTokens);
        Assert.Equal(2, _engine.Tokenize(doc, options).Single(t => t.Surface == "😀").Length);
    }

    [Fact]
    public void CustomUnicodeTokenPatternAndChineseDictionaryStayInTheirProfile()
    {
        var source = new TextDocument("a", "source", "abc-123 x");
        var configured = new TokenizationOptions { TokenPattern = @"[\p{L}\p{N}-]+" };
        Assert.Equal(new[] { "abc-123", "x" }, _engine.Tokenize(source, configured).Select(t => t.Surface));
        Assert.Equal(3, _engine.Tokenize(source).Count);
        var chinese = new TextDocument("b", "source", "数据语料标注系统正在运行");
        var baseline = _engine.Tokenize(chinese).Select(t => t.Surface).ToArray();
        var custom = _engine.Tokenize(chinese, new() { CustomChineseWords = new[] { "数据语料标注系统" } });
        Assert.Equal("数据语料标注系统", custom[0].Surface);
        Assert.Equal(baseline, _engine.Tokenize(chinese).Select(t => t.Surface).ToArray());
        Assert.All(custom, t => Assert.Equal(t.Surface, chinese.Text.Substring(t.Start, t.Length)));
    }

    [Theory]
    [InlineData(".*")]
    [InlineData("(?=a)")]
    [InlineData("\\p{Cs}")]
    public void InvalidZeroLengthOrSurrogateTokenRulesAreRejected(string pattern)
        => Assert.Throws<ArgumentException>(() => _engine.Tokenize(new("a", "source", "a😀"), new() { TokenPattern = pattern }));

    [Fact]
    public void ProfileFingerprintIsStableForMapOrderingAndChangesWithAnalysisRules()
    {
        var a = new TokenizationOptions { HeadwordMap = new Dictionary<string, string> { ["ran"] = "run", ["dogs"] = "dog" } };
        var b = a with { HeadwordMap = new Dictionary<string, string> { ["dogs"] = "dog", ["ran"] = "run" }, UsePersistentIndex = false };
        Assert.Equal(TextAnalysisService.TokenizationFingerprint(a), TextAnalysisService.TokenizationFingerprint(b));
        Assert.NotEqual(TextAnalysisService.TokenizationFingerprint(a), TextAnalysisService.TokenizationFingerprint(a with { Grouping = LexicalGrouping.Headword }));
    }

    [Fact]
    public void ConflictingFoldedHeadwordsAreRejectedRegardlessOfMapOrder()
    {
        var a = new TokenizationOptions { Grouping = LexicalGrouping.Headword,
            HeadwordMap = new Dictionary<string, string> { ["Cats"] = "animal", ["cats"] = "cat" } };
        var b = a with { HeadwordMap = new Dictionary<string, string> { ["cats"] = "cat", ["Cats"] = "animal" } };
        Assert.Equal(TextAnalysisService.TokenizationFingerprint(a), TextAnalysisService.TokenizationFingerprint(b));
        Assert.Throws<ArgumentException>(() => _engine.Tokenize(new("a", "source", "Cats cats"), a));
        Assert.Throws<ArgumentException>(() => _engine.Tokenize(new("a", "source", "Cats cats"), b));
    }

    [Fact]
    public void CaseSensitiveHeadwordsKeepDistinctCaseMappingsRegardlessOfMapOrder()
    {
        var a = new TokenizationOptions(CaseSensitive: true) { Grouping = LexicalGrouping.Headword,
            HeadwordMap = new Dictionary<string, string> { ["Cats"] = "animal", ["cats"] = "cat" } };
        var b = a with { HeadwordMap = new Dictionary<string, string> { ["cats"] = "cat", ["Cats"] = "animal" } };
        var document = new TextDocument("a", "source", "Cats cats");
        Assert.Equal(TextAnalysisService.TokenizationFingerprint(a), TextAnalysisService.TokenizationFingerprint(b));
        Assert.Equal(new[] { "animal", "cat" }, _engine.Tokenize(document, a).Select(token => token.Normalized));
        Assert.Equal(_engine.Tokenize(document, a).ToArray(), _engine.Tokenize(document, b).ToArray());
    }

    [Fact]
    public void EquivalentFoldedHeadwordsKeepTheSameFingerprintAndMeaningRegardlessOfMapOrder()
    {
        var a = new TokenizationOptions { Grouping = LexicalGrouping.Headword,
            HeadwordMap = new Dictionary<string, string> { ["Café"] = "DRINK", ["cafe\u0301"] = "drink" } };
        var b = a with { HeadwordMap = new Dictionary<string, string> { ["cafe\u0301"] = "drink", ["Café"] = "DRINK" } };
        var document = new TextDocument("a", "source", "Café cafe\u0301");
        Assert.Equal(TextAnalysisService.TokenizationFingerprint(a), TextAnalysisService.TokenizationFingerprint(b));
        Assert.Equal(new[] { "drink", "drink" }, _engine.Tokenize(document, a).Select(token => token.Normalized));
        Assert.Equal(_engine.Tokenize(document, a).ToArray(), _engine.Tokenize(document, b).ToArray());
    }
}
