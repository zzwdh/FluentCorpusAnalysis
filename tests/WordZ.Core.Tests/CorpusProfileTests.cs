using WordZ.Core.Analysis;

namespace WordZ.Core.Tests;

public sealed class CorpusProfileTests
{
    private static readonly TextAnalysisService Analysis = new();
    private static TextDocument Doc(string id, string text) => new(id, id + ".txt", text);

    [Theory]
    [InlineData(null)]
    [InlineData(@"[\p{L}]+")]
    [InlineData(@"Mr\.|[\p{L}]+")]
    public void TitlePeriodsKeepNamesInTheSameSentence(string? tokenPattern)
    {
        var document = Doc("titles", "Mr.Jin met Dr. Jin.Ms.Lee greeted PROF. Ng! XMr.Jin left. Mr.\r\nJin returned.");
        var options = new TokenizationOptions { TokenPattern = tokenPattern };
        var profile = Analysis.AnalyzeCorpus([document], options);
        Assert.Equal(6, profile.Overview.SentenceCount);
        var jin = Assert.Single(profile.Rows, row => row.Word == "jin");
        Assert.Equal(4, jin.Frequency);
        Assert.Equal(3, jin.SentenceRange);

        var tokens = Analysis.Tokenize(document, options);
        Assert.Equal(tokens[0].SentenceIndex, tokens[1].SentenceIndex);
        Assert.All(tokens, token => Assert.Equal(token.Surface, document.Text.Substring(token.Start, token.Length)));
        var ngrams = Analysis.NGrams([document], 2, options);
        Assert.Contains(ngrams, row => row.Phrase == "dr jin");
        Assert.DoesNotContain(ngrams, row => row.Phrase is "jin ms" or "xmr jin");
    }

    [Fact]
    public void FrequencyRanksAndSentenceRangesDeduplicateWithinSentencesAndSelections()
    {
        var one = Doc("one", "cat cat dog. cat! ...\r\n");
        var two = Doc("two", "dog cat. dog dog");
        var result = Analysis.AnalyzeCorpus([one, two, one], normalizationBase: 10_000, sttrSegmentSize: 2);
        Assert.Equal(8, result.Overview.Tokens);
        Assert.Equal(2, result.Overview.Types);
        Assert.Equal(4, result.Overview.SentenceCount);
        Assert.Equal(2, result.Overview.DocumentCount);
        Assert.Equal(.25, result.Overview.TTR);
        Assert.Equal(new[] { "cat", "dog" }, result.Rows.Select(r => r.Word));
        Assert.Equal(new[] { 1, 2 }, result.Rows.Select(r => r.Rank));
        Assert.All(result.Rows, r =>
        {
            Assert.Equal(4, r.Frequency);
            Assert.Equal(5_000, r.NormalizedFrequency);
            Assert.Equal(3, r.SentenceRange);
            Assert.Equal(7_500, r.NormRange);
            Assert.Equal(2, r.DocumentCount);
        });
        var perMillion = Analysis.AnalyzeCorpus([one, two], normalizationBase: 1_000_000);
        Assert.Equal(500_000, perMillion.Rows[0].NormalizedFrequency);
        Assert.Equal(750_000, perMillion.Rows[0].NormRange);
    }

    [Fact]
    public void SttrAveragesCompleteEqualSegmentsAndNeverJoinsDocuments()
    {
        var profile = Analysis.AnalyzeCorpus([Doc("a", "a a b b c"), Doc("b", "d e f")], sttrSegmentSize: 2);
        Assert.Equal(8, profile.Overview.Tokens);
        Assert.Equal(6, profile.Overview.Types);
        Assert.Equal(.75, profile.Overview.TTR);
        Assert.Equal(3, profile.Overview.SttrSegmentCount);
        Assert.Equal(2, profile.Overview.SttrSegmentSize);
        Assert.Equal(2.0 / 3, profile.Overview.STTR!.Value, 12);
        var shortDocuments = Analysis.AnalyzeCorpus([Doc("a", "a"), Doc("b", "b")], sttrSegmentSize: 2);
        Assert.Null(shortDocuments.Overview.STTR);
        Assert.Equal(0, shortDocuments.Overview.SttrSegmentCount);
    }

    [Fact]
    public void EmptyCorpusAndPunctuationHaveNoInventedSentenceOrSttr()
    {
        var profile = Analysis.AnalyzeCorpus([Doc("empty", ".. !?\r\n；🙂")]);
        Assert.Empty(profile.Rows);
        Assert.Equal(0, profile.Overview.Tokens);
        Assert.Equal(0, profile.Overview.Types);
        Assert.Equal(0, profile.Overview.SentenceCount);
        Assert.Equal(0, profile.Overview.TTR);
        Assert.Null(profile.Overview.STTR);
        Assert.Equal(1, profile.Overview.DocumentCount);
        Assert.Equal(0, Analysis.AnalyzeCorpus([]).Overview.DocumentCount);
    }

    [Fact]
    public void StopwordsFilterResultsWithoutChangingPopulationOrSourcePositions()
    {
        var document = Doc("a", "THE cat the dog. Cat ran running.");
        var stops = new HashSet<string> { "The", "RAN" };
        var options = new TokenizationOptions(LemmatizeEnglish: true, Stopwords: stops);
        var baseline = Analysis.AnalyzeCorpus([document], options with { Stopwords = null }, sttrSegmentSize: 2);
        var profile = Analysis.AnalyzeCorpus([document], options, sttrSegmentSize: 2);
        Assert.Equal(baseline.Overview.Tokens, profile.Overview.Tokens);
        Assert.Equal(baseline.Overview.Types, profile.Overview.Types);
        Assert.Equal(baseline.Overview.TTR, profile.Overview.TTR);
        Assert.Equal(baseline.Overview.STTR, profile.Overview.STTR);
        Assert.Equal(3, profile.Overview.IncludedTokens);
        Assert.Equal(2, profile.Overview.IncludedTypes);
        Assert.Equal(new[] { "cat", "dog" }, profile.Rows.Select(r => r.Word));
        Assert.Equal(2, profile.Rows[0].Frequency);
        Assert.Equal(2.0 / 7 * 10_000, profile.Rows[0].NormalizedFrequency, 10);
        var frequencies = Analysis.WordFrequencies([document], options);
        Assert.Equal(7, frequencies.TotalTokens);
        Assert.Equal(3, frequencies.Rows.Sum(r => r.Frequency));
        Assert.Equal(7, Analysis.Tokenize(document, options).Count);
        Assert.Equal(2, Analysis.Search(document, new("the"), options).Count);
        Assert.All(Analysis.Tokenize(document, options), token =>
            Assert.Equal(token.Surface, document.Text.Substring(token.Start, token.Length)));
    }

    [Fact]
    public void StopwordsNeverManufactureAdjacentNgramsOrClusters()
    {
        var docs = new[] { Doc("one", "red the fox red fox") };
        var options = new TokenizationOptions(Stopwords: new HashSet<string> { "THE" });
        var ngrams = Analysis.NGrams(docs, 2, options);
        Assert.Equal(1, Assert.Single(ngrams, r => r.Phrase == "red fox").Frequency);
        Assert.DoesNotContain(ngrams, r => r.Phrase.Contains("the", StringComparison.Ordinal));
        var clusters = Analysis.Clusters(docs, new("red"), 2, options);
        Assert.Equal(1, Assert.Single(clusters, r => r.Phrase == "red fox").Frequency);
        Assert.DoesNotContain(clusters, r => r.Phrase.Contains("the", StringComparison.Ordinal));
        Assert.Empty(Analysis.NGrams([Doc("one", "red the fox")], 2, options));
    }

    [Fact]
    public void StopwordCollocatesKeepOriginalContextAndCorpusMargins()
    {
        var docs = new[] { Doc("one", "cat the dog") };
        var options = new TokenizationOptions(Stopwords: new HashSet<string> { "the" });
        var result = Analysis.Collocates(docs, new("cat"), 0, 2, options);
        Assert.Equal(3, result.TotalTokens);
        Assert.Equal(2, result.UniqueExposureTokens);
        Assert.Equal("dog", Assert.Single(result.Candidates).Word);
        Assert.Equal(1, result.Candidates[0].UniqueWindowFrequency);
    }

    [Fact]
    public void SuggestionsReuseFrequencyRowsAndOrderByFrequencyThenOrdinal()
    {
        WordFrequencyRow[] frequencies = [new("cater", 2, 1), new("cat", 5, 1), new("catch", 2, 1), new("dog", 9, 1)];
        Assert.Equal(new[] { "cat", "catch" }, Analysis.SuggestWords(frequencies, "CA", limit: 2));
        Assert.Empty(Analysis.SuggestWords(frequencies, "CA", new(CaseSensitive: true)));
        Assert.Empty(Analysis.SuggestWords(frequencies, " "));
        Assert.Equal(new[] { "catch", "cater" }, Analysis.SuggestWords(frequencies, "ca", new(Stopwords: new HashSet<string> { "CAT" })));
        Assert.Equal(new[] { "cat", "cats" }, Analysis.SuggestWords([Doc("one", "cat cats cat")], "ca"));
        Assert.Equal(new[] { "café" }, Analysis.SuggestWords(new WordFrequencyRow[] { new("café", 1, 1) }, "CAFE\u0301"));
    }

    [Fact]
    public void OptionsRejectInvalidDenominatorsAndHonorCancellation()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Analysis.AnalyzeCorpus([], normalizationBase: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Analysis.AnalyzeCorpus([], normalizationBase: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => Analysis.AnalyzeCorpus([], sttrSegmentSize: 0));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => Analysis.AnalyzeCorpus([], cancellationToken: canceled.Token));
        Assert.Throws<OperationCanceledException>(() => Analysis.SuggestWords(Array.Empty<WordFrequencyRow>(), "c", cancellationToken: canceled.Token));
    }
}
