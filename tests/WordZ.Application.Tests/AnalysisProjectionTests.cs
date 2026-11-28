using WordZ.Workflows;
using WordZ.Core.Analysis;
using WordZ.Core.Statistics;

namespace WordZ.Workflows.Tests;

public sealed class AnalysisProjectionTests
{
    private static readonly TextDocument[] Documents =
        [new("a", "Target", "red bright fox. red quick fox. node alpha node beta.")];
    private static readonly TextDocument[] References =
        [new("b", "Reference", "red fox alpha. blue blue fox beta.")];

    [Theory]
    [InlineData("frequency")]
    [InlineData("kwic")]
    [InlineData("plot")]
    [InlineData("ngram")]
    [InlineData("cluster")]
    [InlineData("collocate")]
    [InlineData("compare")]
    [InlineData("keyword")]
    public void EveryAnalysisProjectsUsableResultsWithoutAWindow(string route)
    {
        var calculator = new AnalysisCalculator(new TextAnalysisService());
        var result = calculator.Calculate(new(route, Documents, References, new("red"), new(), 2, 2, 2));
        if (route == "plot")
        {
            var plot = Assert.Single(result.Plots!);
            Assert.Equal(2, plot.Matches.Count);
            Assert.Equal(plot.TokenCount, plot.TokenStarts!.Count);
            Assert.Equal(plot.TokenStarts.Count, plot.TokenEnds!.Count);
        }
        else
        {
            Assert.NotEmpty(result.Rows);
            Assert.All(result.Rows, row => Assert.Equal(result.Columns.Count, row.Values.Count));
            Assert.NotEmpty(TabularExportSnapshot.Create(result.Columns, result.Rows).Rows);
        }
    }

    [Theory]
    [InlineData("frequency")]
    [InlineData("ngram")]
    [InlineData("cluster")]
    [InlineData("collocate")]
    public void DocumentRangeIsHiddenOnlyForASingleAnalyzedDocument(string route)
    {
        var calculator = new AnalysisCalculator(new TextAnalysisService());
        var single = calculator.Calculate(new(route, Documents, [], new("red"), new(), 2, 2, 2));
        var multiple = calculator.Calculate(new(route, [.. Documents, .. References], [], new("red"), new(), 2, 2, 2));

        Assert.Equal("Range (documents)", Assert.Single(single.Columns, column => column.HiddenByDefault).Name);
        Assert.DoesNotContain(multiple.Columns, column => column.HiddenByDefault);
        Assert.Equal(single.Columns.Select(column => column.Name), multiple.Columns.Select(column => column.Name));
    }

    [Fact]
    public void ComparisonUsesSeparateDocumentCountsForRangeVisibility()
    {
        var calculator = new AnalysisCalculator(new TextAnalysisService());
        var reference = new ResearchFrequencyList([new("red", 2, 1)], 2, 1, ResearchItemSource.Word, "Tokens");
        var result = calculator.Calculate(new("compare", [.. Documents, .. References], [], new(""), new(), 2, 2, 2,
            referenceList: reference));

        Assert.Equal("B Range (documents)", Assert.Single(result.Columns, column => column.HiddenByDefault).Name);
    }

    [Fact]
    public void FrequencyFilteringPreservesWholeCorpusDenominatorsAndSourceLinks()
    {
        TextDocument[] documents = [new("1", "Sample", "alpha alpha beta.")];
        var result = new AnalysisCalculator(new TextAnalysisService()).Calculate(new("frequency", documents, [], new(""),
            new(Stopwords: new HashSet<string> { "beta" }), 3, 5, 5, normalizationBase: 1000));
        var row = Assert.Single(result.Rows);
        Assert.Equal(3, result.Overview!.Tokens);
        Assert.Equal("alpha", row.Values[1]);
        Assert.Equal(2L, row.Values[2]);
        Assert.Equal(2000d / 3, Assert.IsType<double>(row.Values[3]), 10);
        Assert.Equal("alpha", Assert.Single(row.Lookup!.SequenceTokens!));
        Assert.Equal("1", Assert.Single(row.Sources!).Id);
    }

    [Fact]
    public void NGramLengthCountsWholeWords()
    {
        var calculator = new AnalysisCalculator(new TextAnalysisService());
        TextDocument[] documents = [new("sample", "Sample", "Red fox runs.")];

        var oneWord = calculator.Calculate(new("ngram", documents, [], new(""), new(), 1, 5, 5));
        var twoWords = calculator.Calculate(new("ngram", documents, [], new(""), new(), 2, 5, 5));

        Assert.Equal(new[] { "fox", "red", "runs" }, oneWord.Rows.Select(row => Assert.IsType<string>(row.Values[0])));
        Assert.Equal(new[] { "fox runs", "red fox" }, twoWords.Rows.Select(row => Assert.IsType<string>(row.Values[0])));
    }

    [Fact]
    public void OpenSlotsRetainVariantsAndOriginalLookupSequences()
    {
        var parameters = ResearchParameters.Default with { OpenSlots = "2" };
        var result = new AnalysisCalculator(new TextAnalysisService()).Calculate(new("ngram", Documents, [], new(""),
            new(), 3, 5, 5, research: parameters));
        var row = Assert.Single(result.Rows, row => (string)row.Values[0]! == "red * fox");
        Assert.Equal(2L, row.Values[1]);
        Assert.Equal(2, row.Detail!.Rows.Count);
        Assert.Equal("Range (documents)", Assert.Single(row.Detail.Columns, column => column.HiddenByDefault).Name);
        Assert.Equal(new[] { "red", "*", "fox" }, row.Lookup!.SequenceTokens);
        Assert.Contains(row.Detail.Rows, variant => variant.Lookup!.SequenceTokens!.SequenceEqual(new[] { "red", "bright", "fox" }));
    }

    [Fact]
    public void CollocateCorrectionUsesTheWholeEligibleFamilyBeforeFiltering()
    {
        var engine = new TextAnalysisService();
        var search = new SearchOptions("node");
        var options = new TokenizationOptions();
        var parameters = ResearchParameters.Default with { Bonferroni = true };
        var result = new AnalysisCalculator(engine).Calculate(new("collocate", Documents, [], search, options, 2, 1, 1,
            research: parameters));
        var core = engine.ResearchCollocates(Documents, search, 1, 1, options);
        var metrics = core.Candidates.Select(candidate => (candidate.Word, Metrics: ResearchAssociation.Analyze(
            candidate.UniqueWindowFrequency, core.UniqueExposureTokens, candidate.CorpusFrequency, core.TotalTokens,
            parameters.Likelihood, parameters.Effect))).ToArray();
        var familySize = metrics.Count(item => item.Metrics.PValue.HasValue);
        Assert.NotEmpty(result.Rows);
        foreach (var row in result.Rows)
        {
            var expected = Assert.Single(metrics, item => item.Word == (string)row.Values[0]!).Metrics;
            Assert.Equal(expected.PValue, row.Values[9]);
            Assert.Equal(expected.PValue is { } p ? Math.Min(1, p * familySize) : (double?)null, row.Values[10]);
        }
    }

    [Fact]
    public void ReferenceOnlyWordsKeepUnknownRangeAndDoNotInventSourceLinks()
    {
        var reference = new ResearchFrequencyList([new("absent", 4, 0)], 4, 0, ResearchItemSource.Word, "Tokens")
            { HasDocumentRanges = false, HasSentenceRanges = false };
        var result = new AnalysisCalculator(new TextAnalysisService()).Calculate(new("keyword", Documents, [], new(""),
            new(), 3, 5, 5, research: ResearchParameters.Default with { MinRange = 0 }, referenceList: reference));
        var row = Assert.Single(result.Rows, row => (string)row.Values[0]! == "absent");
        Assert.Null(row.Values[6]);
        Assert.Null(row.Values[10]);
        Assert.NotNull(row.LinkUnavailableReason);
    }

    [Fact]
    public void RequestKeepsSourcesAndQueryRulesStableAfterCallerEditsCollections()
    {
        var documents = Documents.ToList();
        var words = new HashSet<string> { "red" };
        var queryWords = new List<string> { "red", "bright", "fox" };
        var request = new AnalysisRequest("kwic", documents, [], new("red"), new(Stopwords: words), 3, 5, 5,
            concordanceQuery: new(new(""), queryWords));
        documents.Clear(); words.Clear(); queryWords.Clear();
        Assert.Single(request.Documents);
        Assert.Contains("red", request.Tokenization.Stopwords!);
        Assert.Equal(3, request.ConcordanceQuery!.SequenceTokens!.Count);
    }

    [Fact]
    public void ResultLinksOwnMutableCallerInputs()
    {
        var sources = Documents.ToList();
        var sequence = new List<string> { "red", "bright", "fox" };
        var row = new ResultRow(["red bright fox"], Lookup: new(new(""), sequence), Sources: sources);
        sources.Clear(); sequence.Clear();
        Assert.Single(row.Sources!);
        Assert.Equal(3, row.Lookup!.SequenceTokens!.Count);
    }

    [Fact]
    public void DenseKwicResultsShareOneFrozenAdvancedQueryInsteadOfCopyingItForEveryHit()
    {
        var alternatives = Enumerable.Range(0, AdvancedQueryPlan.MaximumQueries).Select(index => new SearchOptions("term-" + index)).ToList();
        var conditions = new List<ContextCondition> { new(new("alpha")) };
        var lookup = new ResearchConcordanceQuery(new SearchOptions("node") { Advanced = new(alternatives, conditions) });
        var hits = new TextAnalysisService().ResearchKwic(Documents, new ResearchConcordanceQuery(new SearchOptions("node")), 20, ContextUnit.Characters);
        var rows = AnalysisCalculator.BuildKwicResultRows(hits, lookup);
        Assert.True(rows.Count > 1);
        alternatives.Clear(); conditions.Clear();
        var plan = rows[0].Lookup!.Search.Advanced!;
        Assert.Equal(AdvancedQueryPlan.MaximumQueries, plan.Queries.Count);
        Assert.Single(plan.ContextConditions);
        Assert.All(rows, row => Assert.Same(plan, row.Lookup!.Search.Advanced));
        Assert.Throws<NotSupportedException>(() => ((IList<SearchOptions>)plan.Queries).Clear());
    }
}
