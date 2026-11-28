using WordZ.Core.Analysis;

namespace WordZ.Core.Tests;

public sealed class ResearchAnalysisTests
{
    private static readonly TextAnalysisService Analysis = new();
    private static TextDocument Doc(string text, string id = "one") => new(id, id + ".txt", text);

    [Fact]
    public void SequenceLookupMapsPunctuationAndEveryOccurrenceToOriginalTokenIndexes()
    {
        var document = Doc("🙂a, b a b a, b.");
        var query = new ResearchConcordanceQuery(new(""), ["a", "b"]);
        var matches = Analysis.ResearchMatches(document, query);
        Assert.Equal(new[] { 0, 2, 4 }, matches.Select(m => m.TokenIndex));
        Assert.All(matches, m => Assert.Equal(2, m.TokenLength));
        Assert.Equal(new[] { "a, b", "a b", "a, b" }, matches.Select(m => document.Text[m.Start..m.End]));
        var kwic = Analysis.ResearchKwic([document], query);
        Assert.Equal(matches.Select(m => m.Start), kwic.Select(k => k.Hit.Start));
        Assert.Equal(new[] { "a, b", "a b", "a, b" }, kwic.Select(k => k.Hit.Match));
        Assert.Equal(2, kwic[0].Hit.Start);
    }

    [Fact]
    public void ChineseAndEnglishSequenceLookupRespectsSentenceAndDocumentBoundaries()
    {
        var one = Doc("🙂北京，English；北京 English。北京。English");
        var two = Doc("北京", "two");
        var three = Doc("English", "three");
        var row = Assert.Single(Analysis.ResearchSequences([one, two, three], 2).Rows);
        Assert.Equal("北京 english", row.Pattern);
        Assert.Equal(2, row.Frequency);
        Assert.Equal(2, row.SentenceRange);
        var query = new ResearchConcordanceQuery(new(""), row.PatternTokens);
        Assert.Equal(new[] { "北京，English", "北京 English" },
            Analysis.ResearchKwic([one, two, three], query).Select(k => k.Hit.Match));
        Assert.Equal(new[] { 0, 2 }, Analysis.ResearchMatches(one, query).Select(m => m.TokenIndex));
        Assert.Equal(3, Analysis.ResearchMatches(one, query, new(RespectSentenceBoundaries: false)).Count);
    }

    [Fact]
    public void LemmatizedSequenceLookupPreservesActualSurfaceAndIndexes()
    {
        var document = Doc("She ran, quickly. She is running, quickly.");
        var hits = Analysis.ResearchKwic([document], new ResearchConcordanceQuery(new(""), ["run", "quickly"]),
            options: new(LemmatizeEnglish: true));
        Assert.Equal(new[] { "ran, quickly", "running, quickly" }, hits.Select(k => k.Hit.Match));
        Assert.Equal(new[] { 1, 5 }, hits.Select(k => k.Hit.TokenIndex));
        Assert.All(hits, k => Assert.Equal(k.Hit.Match, document.Text.Substring(k.Hit.Start, k.Hit.Length)));
    }

    [Fact]
    public void WordAndCharacterContextsRetainNearestFirstSortWordsAndUnicodeEdges()
    {
        var document = Doc("🙂Alpha, beta NODE γ! tail");
        var words = Assert.Single(Analysis.ResearchKwic([document], new SearchOptions("node"), contextSize: 1));
        Assert.Equal("beta ", words.Hit.Left);
        Assert.Equal(" γ", words.Hit.Right);
        Assert.Equal(new[] { "beta", "alpha" }, words.LeftWords);
        Assert.Equal(new[] { "γ", "tail" }, words.RightWords);
        var edgeContext = Assert.Single(Analysis.ResearchKwic([document], new SearchOptions("node")));
        Assert.Equal("Alpha, beta ", edgeContext.Hit.Left);
        Assert.Equal(" γ! tail", edgeContext.Hit.Right);
        var emptyContext = Assert.Single(Analysis.ResearchKwic([document], new SearchOptions("node"), 0, ContextUnit.Words));
        Assert.Empty(emptyContext.Hit.Left);
        Assert.Empty(emptyContext.Hit.Right);
        var noNeighborWords = Assert.Single(Analysis.ResearchKwic([Doc("🙂node🚀")], new SearchOptions("node")));
        Assert.Empty(noNeighborWords.Hit.Left);
        Assert.Empty(noNeighborWords.Hit.Right);
        var emoji = Assert.Single(Analysis.ResearchKwic([Doc("🙂node🚀")], new SearchOptions("node"), 1, ContextUnit.Characters));
        Assert.Equal("🙂", emoji.Hit.Left);
        Assert.Equal("🚀", emoji.Hit.Right);
    }

    [Fact]
    public void SubstringHitDoesNotOfferItsOwnPartialWordAsSortContext()
    {
        var hit = Assert.Single(Analysis.ResearchKwic([Doc("before scatter after")], new SearchOptions("cat", WholeWord: false)));
        Assert.Equal("cat", hit.Hit.Match);
        Assert.Equal(new[] { "before" }, hit.LeftWords);
        Assert.Equal(new[] { "after" }, hit.RightWords);
    }

    [Fact]
    public void ClusterDirectionsRequireFullNodeAndCountAnEligibleWindowOnce()
    {
        var documents = new[] { Doc("a cat b cat c. cat dog.") };
        var anywhere = Analysis.ResearchSequences(documents, 3, new("cat"));
        Assert.Equal(3, anywhere.Population);
        Assert.Equal(3, anywhere.Rows.Count);
        foreach (var position in new[] { ClusterNodePosition.Left, ClusterNodePosition.Right, ClusterNodePosition.EitherEdge })
        {
            var result = Analysis.ResearchSequences(documents, 3, new("cat"), position);
            var row = Assert.Single(result.Rows);
            Assert.Equal("cat b cat", row.Pattern);
            Assert.Equal(1, result.Population);
            Assert.Equal(1, row.Frequency);
            var lookup = new ResearchConcordanceQuery(new("cat"), row.PatternTokens, NodePosition: position);
            Assert.Single(Analysis.ResearchKwic(documents, lookup));
        }
        Assert.Empty(Analysis.ResearchSequences(documents, 1, new("cat b")).Rows);
        Assert.Equal(0, Analysis.ResearchSequences(documents, 1, new("cat b")).Population);
        var pair = Analysis.ResearchSequences([Doc("cat cat cat")], 2, new("cat"));
        Assert.Equal(2, Assert.Single(pair.Rows).Frequency);
        Assert.Equal(2, pair.Population);
    }

    [Fact]
    public void StopwordFilteringNeverJoinsTokensAndKeepsActualSequenceOpportunities()
    {
        var documents = new[] { Doc("red the fox red fox") };
        var options = new TokenizationOptions(Stopwords: new HashSet<string> { "THE" });
        var ngrams = Analysis.ResearchSequences(documents, 2, options: options);
        Assert.Equal(4, ngrams.Population);
        Assert.Equal(2, ngrams.Rows.Sum(r => r.Frequency));
        Assert.Equal(1, Assert.Single(ngrams.Rows, r => r.Pattern == "red fox").Frequency);
        var cluster = Analysis.ResearchSequences(documents, 2, new("red"), options: options);
        Assert.Equal(3, cluster.Population);
        Assert.Equal(2, cluster.Rows.Sum(r => r.Frequency));
        var lookup = new ResearchConcordanceQuery(new(""), ["red", "fox"]);
        Assert.Single(Analysis.ResearchMatches(documents[0], lookup, options));
        Assert.Empty(Analysis.ResearchMatches(Doc("red the fox"), lookup, options));
        var slots = Analysis.ResearchSequences([Doc("red the fox. red quick fox")], 3, openSlotPositions: [1], options: options);
        Assert.Equal(2, slots.Population);
        Assert.Equal(1, Assert.Single(slots.Rows).Frequency);
        Assert.Single(Analysis.ResearchMatches(Doc("red the fox. red quick fox"),
            new(new(""), ["red", "*", "fox"]), options));
    }

    [Fact]
    public void OpenSlotVariantsAndSlotStatisticsReconcileWithAllLookups()
    {
        var one = Doc("red quick fox. red slow fox. red quick fox.");
        var two = Doc("red slow fox.", "two");
        var documents = new[] { one, two, one };
        var result = Analysis.ResearchSequences(documents, 3, openSlotPositions: [1]);
        var row = Assert.Single(result.Rows);
        Assert.Equal(4, result.Population);
        Assert.Equal(2, result.DocumentCount);
        Assert.Equal("red * fox", row.Pattern);
        Assert.Equal(new[] { "red", "*", "fox" }, row.PatternTokens);
        Assert.Equal(4, row.Frequency);
        Assert.Equal(2, row.DocumentRange);
        Assert.Equal(4, row.SentenceRange);
        Assert.Equal(row.Frequency, row.Variants.Sum(v => v.Frequency));
        Assert.Equal(2, Assert.Single(row.Variants, v => v.Phrase == "red slow fox").DocumentRange);
        var slot = Assert.Single(row.Slots);
        Assert.Equal(1, slot.Position);
        Assert.Equal(4, slot.Tokens);
        Assert.Equal(2, slot.Types);
        Assert.Equal(.5, slot.Ttr);
        Assert.Equal(1, slot.Entropy, 12);
        Assert.Equal(row.Frequency, slot.Variants.Sum(v => v.Frequency));
        var hits = Analysis.ResearchKwic(documents, new ResearchConcordanceQuery(new(""), row.PatternTokens));
        Assert.Equal(row.Frequency, hits.Count);
        foreach (var variant in row.Variants)
        {
            var exact = new ResearchConcordanceQuery(new(""), variant.Phrase.Split(' '));
            Assert.Equal(variant.Frequency, Analysis.ResearchKwic(documents, exact).Count);
        }
    }

    [Fact]
    public void TwoSpecifiedSlotsCountJointVariantsWithoutEnumeratingOtherPatterns()
    {
        var result = Analysis.ResearchSequences([Doc("a x b y. a z b w")], 4, openSlotPositions: [3, 1]);
        var row = Assert.Single(result.Rows);
        Assert.Equal("a * b *", row.Pattern);
        Assert.Equal(new[] { 1, 3 }, row.Slots.Select(s => s.Position));
        Assert.Equal(2, row.Variants.Count);
        Assert.All(row.Slots, slot =>
        {
            Assert.Equal(2, slot.Tokens);
            Assert.Equal(2, slot.Types);
            Assert.Equal(1, slot.Ttr);
            Assert.Equal(1, slot.Entropy);
        });
        Assert.Equal(2, Analysis.ResearchKwic([Doc("a x b y. a z b w")], new ResearchConcordanceQuery(new(""), row.PatternTokens)).Count);
    }

    [Fact]
    public void CollocateDirectionsRangesAndRawAndUniquePopulationsStayDistinct()
    {
        var documents = new[] { Doc("cat x x cat x"), Doc("cat x", "two") };
        var result = Analysis.ResearchCollocates(documents, new("cat"), 1, 2);
        var x = Assert.Single(result.Candidates);
        Assert.Equal("x", x.Word);
        Assert.Equal(5, x.Frequency);
        Assert.Equal(1, x.LeftFrequency);
        Assert.Equal(4, x.RightFrequency);
        Assert.Equal(x.Frequency, x.LeftFrequency + x.RightFrequency);
        Assert.Equal(4, x.CorpusFrequency);
        Assert.Equal(4, x.UniqueWindowFrequency);
        Assert.Equal(2, x.DocumentRange);
        Assert.Equal(2, x.SentenceRange);
        Assert.Equal(3, x.HitWindowCount);
        Assert.Equal(1, x.CoOccurrenceRate);
        Assert.Equal(7, result.TotalTokens);
        Assert.Equal(5, result.RawExposureTokens);
        Assert.Equal(4, result.UniqueExposureTokens);
        var frequencies = Analysis.ResearchFrequencies(documents, ResearchItemSource.Collocate, new("cat"), leftWindow: 1, rightWindow: 2);
        Assert.Equal(result.RawExposureTokens, frequencies.Population);
        Assert.Equal(x.Frequency, Assert.Single(frequencies.Rows).Frequency);
        var query = new ResearchConcordanceQuery(new("cat"), Collocate: "x", LeftWindow: 1, RightWindow: 2);
        Assert.Equal(3, Analysis.ResearchKwic(documents, query).Count);
        var outsideWindow = new ResearchConcordanceQuery(new("cat"), Collocate: "missing", LeftWindow: 1, RightWindow: 2);
        Assert.Empty(Analysis.ResearchKwic(documents, outsideWindow));
        var a = x.UniqueWindowFrequency;
        Assert.True(result.UniqueExposureTokens - a >= 0);
        Assert.True(x.CorpusFrequency - a >= 0);
        Assert.True(result.TotalTokens - result.UniqueExposureTokens - x.CorpusFrequency + a >= 0);
    }

    [Fact]
    public void CollocateLookupHonorsDirectionAndSentenceBoundaries()
    {
        var document = Doc("left node. right node tail");
        var result = Analysis.ResearchCollocates([document], new("node"), 1, 1);
        Assert.Equal(3, result.RawExposureTokens);
        Assert.Equal(new[] { "left", "right", "tail" }, result.Candidates.Select(c => c.Word));
        var left = new ResearchConcordanceQuery(new("node"), Collocate: "right", LeftWindow: 1, RightWindow: 0);
        Assert.Equal(3, Assert.Single(Analysis.ResearchMatches(document, left)).TokenIndex);
        var right = left with { LeftWindow = 0, RightWindow = 1 };
        Assert.Empty(Analysis.ResearchMatches(document, right));
        Assert.Equal(1, Assert.Single(Analysis.ResearchMatches(document, right, new(RespectSentenceBoundaries: false))).TokenIndex);
    }

    [Fact]
    public void CrossSentenceOverlappingCollocatesCountSourceSentenceRangesOnce()
    {
        var result = Analysis.ResearchCollocates([Doc("x node. x node. x node. x")], new("node"), 3, 3,
            new(RespectSentenceBoundaries: false));
        var x = Assert.Single(result.Candidates, c => c.Word == "x");
        Assert.Equal(10, x.Frequency);
        Assert.Equal(4, x.UniqueWindowFrequency);
        Assert.Equal(4, x.SentenceRange);
        Assert.Equal(1, x.DocumentRange);
    }

    [Fact]
    public void CollocateStopwordsRetainOriginalWindowAndAllExposures()
    {
        var options = new TokenizationOptions(Stopwords: new HashSet<string> { "the" });
        var documents = new[] { Doc("node the dog") };
        var narrow = Analysis.ResearchCollocates(documents, new("node"), 0, 1, options);
        Assert.Empty(narrow.Candidates);
        Assert.Equal(1, narrow.RawExposureTokens);
        Assert.Equal(1, narrow.UniqueExposureTokens);
        var wide = Analysis.ResearchCollocates(documents, new("node"), 0, 2, options);
        Assert.Equal("dog", Assert.Single(wide.Candidates).Word);
        Assert.Equal(2, wide.RawExposureTokens);
        Assert.Equal(3, wide.TotalTokens);
    }

    [Fact]
    public void KeywordSourcesUseActualOpportunityDenominatorsAndIndependentFileAndSentenceRange()
    {
        var one = Doc("a a b. a b");
        var two = Doc("a b", "two");
        var documents = new[] { one, two, one };
        var words = Analysis.ResearchFrequencies(documents, ResearchItemSource.Word);
        Assert.Equal(7, words.Population);
        var a = Assert.Single(words.Rows, r => r.Item == "a");
        Assert.Equal(4, a.Frequency);
        Assert.Equal(2, a.DocumentRange);
        Assert.Equal(3, a.SentenceRange);
        var ngrams = Analysis.ResearchFrequencies(documents, ResearchItemSource.NGram, n: 2);
        Assert.Equal(4, ngrams.Population);
        Assert.Equal(3, Assert.Single(ngrams.Rows, r => r.Item == "a b").Frequency);
        var clusters = Analysis.ResearchFrequencies(documents, ResearchItemSource.Cluster, new("b"), n: 2,
            nodePosition: ClusterNodePosition.Right);
        Assert.Equal(3, clusters.Population);
        Assert.Equal(3, Assert.Single(clusters.Rows).Frequency);
        Assert.Equal(0, Analysis.ResearchFrequencies([Doc("a")], ResearchItemSource.NGram, n: 2).Population);
        Assert.Empty(Analysis.ResearchFrequencies([], ResearchItemSource.Word).Rows);
    }

    [Fact]
    public void SequenceLookupEnforcesLimitsAndRejectsUnboundedOrInvalidSlots()
    {
        Assert.Throws<ArgumentException>(() => Analysis.ResearchSequences([], 2, openSlotPositions: [0, 1]));
        Assert.Throws<ArgumentException>(() => Analysis.ResearchSequences([], 4, openSlotPositions: [0, 1, 2]));
        Assert.Throws<ArgumentException>(() => Analysis.ResearchSequences([], 3, openSlotPositions: [1, 1]));
        Assert.Throws<ArgumentException>(() => Analysis.ResearchSequences([], 3, openSlotPositions: [3]));
        Assert.Throws<ArgumentException>(() => Analysis.ResearchMatches(Doc("a b"), new(new(""), ["*", "*"])));
        Assert.Throws<ArgumentException>(() => Analysis.ResearchSequences([], 3, nodePosition: ClusterNodePosition.Left));
        Assert.Throws<InvalidOperationException>(() => Analysis.ResearchMatches(Doc("a b a b a b"),
            new(new("", MaxMatches: 2), ["a", "b"])));
        Assert.Throws<ArgumentOutOfRangeException>(() => Analysis.ResearchKwic([], new SearchOptions("a"), -1));
    }

    [Fact]
    public void KwicMatchLimitAppliesToTheWholeCorpusAndNeverSilentlyTruncates()
    {
        var documents = new[] { Doc("a a"), Doc("a", "two") };
        Assert.Equal(3, Analysis.ResearchKwic(documents, new SearchOptions("a", MaxMatches: 3)).Count);
        Assert.Throws<InvalidOperationException>(() => Analysis.ResearchKwic(documents, new SearchOptions("a", MaxMatches: 2)));
        var pattern = new ResearchConcordanceQuery(new("", MaxMatches: 2), ["a"]);
        Assert.Throws<InvalidOperationException>(() => Analysis.ResearchKwic(documents, pattern));
        // Repeated references to a document do not consume the corpus limit twice.
        Assert.Equal(2, Analysis.ResearchKwic(new[] { documents[0], documents[0] }, new SearchOptions("a", MaxMatches: 2)).Count);
    }

    [Fact]
    public void EveryResearchEntryPointHonorsCancellationIncludingEmptyAndLazyCorpora()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => Analysis.ResearchKwic([], new SearchOptions("a"), cancellationToken: canceled.Token));
        Assert.Throws<OperationCanceledException>(() => Analysis.ResearchMatches(Doc("a"), new(new("a")), cancellationToken: canceled.Token));
        Assert.Throws<OperationCanceledException>(() => Analysis.ResearchSequences([], 2, cancellationToken: canceled.Token));
        Assert.Throws<OperationCanceledException>(() => Analysis.ResearchCollocates([], new("a"), cancellationToken: canceled.Token));
        Assert.Throws<OperationCanceledException>(() => Analysis.ResearchFrequencies([], ResearchItemSource.Word, cancellationToken: canceled.Token));
        using var midEnumeration = new CancellationTokenSource();
        IEnumerable<TextDocument> Corpus()
        {
            yield return Doc("a b");
            midEnumeration.Cancel();
            yield return Doc("b c", "two");
        }
        Assert.Throws<OperationCanceledException>(() => Analysis.ResearchSequences(Corpus(), 2, cancellationToken: midEnumeration.Token));
    }
}
