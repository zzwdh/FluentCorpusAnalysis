using System.Text.RegularExpressions;
using WordZ.Core.Analysis;
using WordZ.Core.Statistics;

namespace WordZ.Core.Tests;

public sealed class AnalysisTests
{
    private static readonly TextAnalysisService Analysis = new();
    private static TextDocument Doc(string text, string id = "one") => new(id, id + ".txt", text);

    [Fact]
    public void ChineseSegmentationKeepsOriginalOffsetsAfterEmojiAndMixedText()
    {
        var doc = Doc("🙂我来到北京清华大学。English中文和 cafe\u0301。");
        var tokens = Analysis.Tokenize(doc);
        Assert.Contains(tokens, t => t.Surface == "北京");
        Assert.Contains(tokens, t => t.Surface == "清华大学");
        Assert.Contains(tokens, t => t.Surface == "English" && t.Normalized == "english");
        Assert.Contains(tokens, t => t.Surface == "cafe\u0301" && t.Normalized == "café");
        Assert.All(tokens, t => Assert.Equal(t.Surface, doc.Text.Substring(t.Start, t.Length)));
        Assert.True(tokens[0].Start >= 2);
        for (var i = 1; i < tokens.Count; i++) Assert.True(tokens[i - 1].End <= tokens[i].Start);
    }

    [Fact]
    public void UnicodeWordsAndSupplementaryLettersRemainWhole()
    {
        var doc = Doc("CAFÉ café Ελληνικά Привет 𐐀𐐨 don't");
        var tokens = Analysis.Tokenize(doc);
        Assert.Equal(6, tokens.Count);
        Assert.Equal("café", tokens[0].Normalized);
        Assert.Equal("café", tokens[1].Normalized);
        Assert.Contains(tokens, t => t.Surface == "𐐀𐐨" && t.Length == 4);
        Assert.Contains(tokens, t => t.Surface == "don't");
        Assert.All(tokens, t => Assert.Equal(t.Surface, doc.Text.Substring(t.Start, t.Length)));
        var caseSensitive = Analysis.Tokenize(doc, new(CaseSensitive: true));
        Assert.Equal("CAFÉ", caseSensitive[0].Normalized);
    }

    [Fact]
    public void LemmaSearchMatchesRunRanRunningAndReturnsOriginalWords()
    {
        var doc = Doc("run ran running runner Run RAN RUNNING");
        var options = new TokenizationOptions(LemmatizeEnglish: true);
        var hits = Analysis.Kwic([doc], new("run"), tokenization: options);
        Assert.Equal(new[] { "run", "ran", "running", "Run", "RAN", "RUNNING" }, hits.Select(h => h.Match));
        Assert.All(hits, h => Assert.Equal(h.Match, doc.Text.Substring(h.Start, h.Length)));
        var frequency = Analysis.WordFrequencies([doc], options);
        Assert.Equal(7, frequency.TotalTokens);
        Assert.Equal(6, Assert.Single(frequency.Rows, r => r.Word == "run").Frequency);
        Assert.Equal(1, Assert.Single(frequency.Rows, r => r.Word == "runner").Frequency);
        Assert.Equal(2, Analysis.Search(doc, new("run")).Count);
    }

    [Fact]
    public void LemmaLiteralPhraseMapsEveryTokenBackToOriginalPositions()
    {
        var doc = Doc("Yesterday she ran quickly; today she is running quickly.");
        var hits = Analysis.Kwic([doc], new("run quickly"), tokenization: new(LemmatizeEnglish: true));
        Assert.Equal(new[] { "ran quickly", "running quickly" }, hits.Select(h => h.Match));
        Assert.All(hits, hit => Assert.Equal(hit.Match, doc.Text.Substring(hit.Start, hit.Length)));
    }

    [Theory]
    [InlineData("news", "news")]
    [InlineData("gas", "gas")]
    [InlineData("species", "species")]
    [InlineData("ran", "run")]
    [InlineData("running", "run")]
    [InlineData("children", "child")]
    [InlineData("walked", "walk")]
    [InlineData("xqzzlings", "xqzzlings")]
    public void WordNetChecksLexicalEvidenceInsteadOfBlindSuffixRemoval(string surface, string lemma)
        => Assert.Equal(lemma, new WordNetEnglishLemmatizer().Lemmatize(surface));

    [Fact]
    public void LiteralSearchEscapesRegexAndOffersWholeWordAndCaseOptions()
    {
        var doc = Doc("cat scatter Cat cat. a+b aab");
        Assert.Equal(3, Analysis.Search(doc, new("cat")).Count);
        Assert.Equal(2, Analysis.Search(doc, new("cat", CaseSensitive: true)).Count);
        Assert.Equal(4, Analysis.Search(doc, new("cat", WholeWord: false)).Count);
        var symbol = Assert.Single(Analysis.Search(doc, new("a+b", WholeWord: false)));
        Assert.Equal("a+b", doc.Text.Substring(symbol.Start, symbol.Length));
    }

    [Fact]
    public void LiteralPhrasesAllowWhitespaceButDoNotSkipPunctuation()
    {
        var doc = Doc("one\t two; one, two; one\n two");
        var hits = Analysis.Kwic([doc], new("one two"));
        Assert.Equal(2, hits.Count);
        Assert.Equal("one\t two", hits[0].Match);
        Assert.Equal("one\n two", hits[1].Match);
    }

    [Fact]
    public void WholeWordChineseSearchUsesSegmentationBoundaries()
    {
        var doc = Doc("清华大学和北京大学");
        Assert.Empty(Analysis.Search(doc, new("清华")));
        Assert.Single(Analysis.Search(doc, new("清华", WholeWord: false)));
        var hit = Assert.Single(Analysis.Search(doc, new("清华大学")));
        Assert.Equal("清华大学", doc.Text.Substring(hit.Start, hit.Length));
    }

    [Fact]
    public void WildcardsStayWithinWordsAndRegexCanDescribeAlternatives()
    {
        var doc = Doc("cat cats cut coat scat dog");
        var wildcard = Analysis.Kwic([doc], new("c?t", SearchMode.Wildcard));
        Assert.Equal(new[] { "cat", "cut" }, wildcard.Select(h => h.Match));
        var star = Analysis.Kwic([doc], new("cat*", SearchMode.Wildcard));
        Assert.Equal(new[] { "cat", "cats" }, star.Select(h => h.Match));
        var regex = Analysis.Kwic([doc], new("c(?:a|u)t", SearchMode.Regex));
        Assert.Equal(new[] { "cat", "cut" }, regex.Select(h => h.Match));
    }

    [Fact]
    public void RegexOnLemmaViewKeepsSourceOffsets()
    {
        var doc = Doc("ran, running; cats");
        var hits = Analysis.Kwic([doc], new("run|cat", SearchMode.Regex), tokenization: new(LemmatizeEnglish: true));
        Assert.Equal(new[] { "ran", "running", "cats" }, hits.Select(h => h.Match));
        Assert.All(hits, hit => Assert.Equal(hit.Match, doc.Text.Substring(hit.Start, hit.Length)));
    }

    [Fact]
    public void RegexHasFiniteTimeout()
    {
        var doc = Doc(new string('a', 100_000) + "!");
        Assert.Throws<RegexMatchTimeoutException>(() => Analysis.Search(doc,
            new("^(a+)+$", SearchMode.Regex, WholeWord: false, RegexTimeoutMilliseconds: 1)));
    }

    [Fact]
    public void CancellationEndsTokenizationSearchAndSequenceCounting()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        var doc = Doc("one two three");
        Assert.Throws<OperationCanceledException>(() => Analysis.Tokenize(doc, cancellationToken: source.Token));
        Assert.Throws<OperationCanceledException>(() => Analysis.Search(doc, new("one"), cancellationToken: source.Token));
        Assert.Throws<OperationCanceledException>(() => Analysis.NGrams([doc], 2, cancellationToken: source.Token));
    }

    [Fact]
    public void InvalidRegexAndExcessiveMatchesAreExplicitErrors()
    {
        Assert.Throws<RegexParseException>(() => Analysis.Search(Doc("one"), new("[", SearchMode.Regex)));
        Assert.Throws<InvalidOperationException>(() => Analysis.Search(Doc("one one one"), new("one", MaxMatches: 2)));
        Assert.Empty(Analysis.Search(Doc("one"), new("^", SearchMode.Regex, WholeWord: false)));
    }

    [Fact]
    public void NGramsRespectSentenceAndDocumentBoundaries()
    {
        var docs = new[] { Doc("one two. three four"), Doc("five six", "two") };
        var rows = Analysis.NGrams(docs, 2);
        Assert.Equal(new[] { "five six", "one two", "three four" }, rows.Select(r => r.Phrase).OrderBy(p => p));
        Assert.DoesNotContain(rows, r => r.Phrase == "two three" || r.Phrase == "four five");
        var acrossSentences = Analysis.NGrams(docs, 2, new(RespectSentenceBoundaries: false));
        Assert.Contains(acrossSentences, r => r.Phrase == "two three");
        Assert.DoesNotContain(acrossSentences, r => r.Phrase == "four five");
    }

    [Fact]
    public void ClustersContainTheEntireSearchPhraseAndCountEachSequenceOnce()
    {
        var doc = Doc("a cat sat a cat sat");
        var rows = Analysis.Clusters([doc], new("cat"), 2);
        Assert.Equal(2, Assert.Single(rows, r => r.Phrase == "a cat").Frequency);
        Assert.Equal(2, Assert.Single(rows, r => r.Phrase == "cat sat").Frequency);
        Assert.DoesNotContain(rows, r => r.Phrase == "sat a");
        Assert.Empty(Analysis.Clusters([doc], new("a cat sat"), 2));
        var repeatedNodes = Analysis.Clusters([Doc("cat cat cat")], new("cat"), 2);
        Assert.Equal(2, Assert.Single(repeatedNodes).Frequency);
    }

    [Fact]
    public void ReusedDocumentsAreCountedOnceAcrossNamedSets()
    {
        var doc = Doc("one two one");
        var frequencies = Analysis.WordFrequencies([doc, doc]);
        Assert.Equal(3, frequencies.TotalTokens);
        Assert.Equal(1, frequencies.DocumentCount);
        Assert.Equal(2, Assert.Single(frequencies.Rows, r => r.Word == "one").Frequency);
        Assert.Equal(1, Assert.Single(frequencies.Rows, r => r.Word == "one").DocumentCount);
    }

    [Fact]
    public void OverlappingWindowsSeparateRawFrequencyIncidenceAndUniquePopulation()
    {
        var result = Analysis.Collocates([Doc("cat x x cat x")], new("cat"), leftWindow: 1, rightWindow: 2);
        var x = Assert.Single(result.Candidates, c => c.Word == "x");
        Assert.Equal(2, result.HitCount);
        Assert.Equal(5, result.TotalTokens);
        Assert.Equal(2, result.NodeTokenCount);
        Assert.Equal(4, x.Frequency);
        Assert.Equal(3, x.CorpusFrequency);
        Assert.Equal(2, x.HitWindowCount);
        Assert.Equal(1.0, x.CoOccurrenceRate);
        Assert.Equal(3, x.UniqueWindowFrequency);
        Assert.Equal(3, result.UniqueExposureTokens);
        AssertValidContingencyTable(result, x);
    }

    [Fact]
    public void MultipleOccurrencesInOneWindowIncreaseFrequencyButNotIncidence()
    {
        var result = Analysis.Collocates([Doc("node x x node y node z")], new("node"), leftWindow: 0, rightWindow: 2);
        var x = Assert.Single(result.Candidates, c => c.Word == "x");
        Assert.Equal(3, result.HitCount);
        Assert.Equal(2, x.Frequency);
        Assert.Equal(1, x.HitWindowCount);
        Assert.Equal(1.0 / 3, x.CoOccurrenceRate, 12);
        Assert.Equal(2, x.UniqueWindowFrequency);
        Assert.All(result.Candidates, candidate => AssertValidContingencyTable(result, candidate));
    }

    [Fact]
    public void DenseNodesAllowSelfCollocationWithoutInvalidStatisticalMargins()
    {
        var result = Analysis.Collocates([Doc("cat cat cat")], new("cat"), leftWindow: 1, rightWindow: 1);
        var cat = Assert.Single(result.Candidates);
        Assert.Equal("cat", cat.Word);
        Assert.Equal(4, cat.Frequency);
        Assert.Equal(3, cat.CorpusFrequency);
        Assert.Equal(3, cat.HitWindowCount);
        Assert.Equal(3, cat.UniqueWindowFrequency);
        Assert.Equal(3, result.UniqueExposureTokens);
        Assert.Equal(1, cat.CoOccurrenceRate);
        AssertValidContingencyTable(result, cat);
    }

    [Fact]
    public void CollocationRespectsSentenceBoundariesAndEmptyResultsAreDefined()
    {
        var result = Analysis.Collocates([Doc("left node. other right")], new("node"), leftWindow: 1, rightWindow: 2);
        Assert.Equal("left", Assert.Single(result.Candidates).Word);
        var noHits = Analysis.Collocates([Doc("left right")], new("missing"));
        Assert.Equal(0, noHits.HitCount);
        Assert.Equal(0, noHits.UniqueExposureTokens);
        Assert.Empty(noHits.Candidates);
    }

    private static void AssertValidContingencyTable(CollocationResult result, CollocateCandidate candidate)
    {
        var a = candidate.UniqueWindowFrequency;
        var b = result.UniqueExposureTokens - a;
        var c = candidate.CorpusFrequency - a;
        var d = result.TotalTokens - result.UniqueExposureTokens - c;
        Assert.True(a >= 0 && b >= 0 && c >= 0 && d >= 0);
        Assert.Equal(result.TotalTokens, a + b + c + d);
        var statistics = CollocationMeasures.Calculate(a, result.UniqueExposureTokens, candidate.CorpusFrequency, result.TotalTokens);
        Assert.True(double.IsFinite(statistics.LogLikelihood));
        Assert.True(statistics.LogLikelihood >= 0);
        Assert.InRange(statistics.PValue, 0, 1);
    }
}
