using WordZ.Core.Analysis;

namespace WordZ.Core.Tests;

public sealed class AdvancedQueryTests
{
    private readonly TextAnalysisService _analysis = new();
    private static TextDocument Doc(string text, string id = "one") => new(id, id, text);
    private static SearchOptions Search(string primary, SearchOptions[]? alternatives = null,
        ContextCondition[]? conditions = null, QueryCombination combination = QueryCombination.All)
        => new(primary) { Advanced = new(alternatives ?? [], conditions ?? [], combination) };

    [Fact]
    public void QueryListWithoutPrimaryUnionsAndDeduplicatesOriginalUnicodeSpans()
    {
        var document = Doc("🙂 red blue red green");
        var search = Search("", [new("red"), new("blue"), new("r.d", SearchMode.Regex)]);
        var hits = _analysis.Search(document, search);
        Assert.Equal(new[] { "red", "blue", "red" }, hits.Select(hit => document.Text[hit.Start..hit.End]));
        Assert.Equal(new[] { 3, 7, 12 }, hits.Select(hit => hit.Start));
        Assert.Equal(new[] { 0, 1, 2 }, hits.Select(hit => hit.TokenIndex));
    }

    [Fact]
    public void PrimaryAndAlternativesRetainIndependentModesAndCase()
    {
        var document = Doc("Red red blue blues RED");
        var search = Search("Red", [new("blue*", SearchMode.Wildcard), new("RED", CaseSensitive: true)]) with { CaseSensitive = true };
        Assert.Equal(new[] { "Red", "blue", "blues", "RED" }, _analysis.Search(document, search).Select(hit => document.Text[hit.Start..hit.End]));
    }

    [Fact]
    public void ContextAllAnyAndNotUseExactDirectionalWindows()
    {
        var document = Doc("red node blue. red node green. black node blue.");
        ContextCondition[] conditions = [new(new("red"), 1, 0), new(new("blue"), 0, 1)];
        var all = _analysis.Search(document, Search("node", conditions: conditions));
        var any = _analysis.Search(document, Search("node", conditions: conditions, combination: QueryCombination.Any));
        Assert.Single(all); Assert.Equal(3, any.Count);
        var not = _analysis.Search(document, Search("node", conditions: [new(new("blue"), 0, 1), new(new("black"), 1, 0, Exclude: true)]));
        Assert.Single(not); Assert.Equal(all[0].Start, not[0].Start);
        Assert.Empty(_analysis.Search(Doc("red near node far blue"), Search("node", conditions: conditions)));
    }

    [Fact]
    public void ContextSentencePolicyDoesNotLeakAcrossBoundaries()
    {
        var document = Doc("red. node blue");
        var search = Search("node", conditions: [new(new("red"), 1, 0)]);
        Assert.Empty(_analysis.Search(document, search));
        Assert.Single(_analysis.Search(document, search, new(RespectSentenceBoundaries: false)));
    }

    [Fact]
    public void ContextDoesNotTreatTheNodeAsItsOwnContext()
    {
        Assert.Empty(_analysis.Search(Doc("node"), Search("node", conditions: [new(new("node"), 1, 1)])));
        Assert.Equal(2, _analysis.Search(Doc("node node"), Search("node", conditions: [new(new("node"), 1, 1)])).Count);
    }

    [Fact]
    public void ContextSupportsWildcardRegexAndCase()
    {
        var document = Doc("Red node blues. red node green.");
        var search = Search("node", conditions: [new(new(@"R\p{L}*", SearchMode.Regex, CaseSensitive: true), 1, 0), new(new("blu*", SearchMode.Wildcard), 0, 1)]);
        Assert.Single(_analysis.Search(document, search));
    }

    [Fact]
    public void ContextRegexCannotUseCrossTokenSpanAsSingleContextItem()
    {
        var document = Doc("red blue node");
        Assert.Empty(_analysis.Search(document, Search("node", conditions: [new(new(@"red\s+blue", SearchMode.Regex), 2, 0)])));
        Assert.Throws<ArgumentException>(() => _analysis.Search(document, Search("node", conditions: [new(new("red blue"), 2, 0)])));
    }

    [Fact]
    public void QueryListAndContextFlowThroughKwicClusterAndCollocation()
    {
        var document = Doc("red node blue. red other green.");
        var search = Search("", [new("node"), new("other")], [new(new("blue"), 0, 1)]);
        Assert.Single(_analysis.ResearchKwic([document], search));
        var clusters = _analysis.ResearchSequences([document], 2, search, ClusterNodePosition.Left);
        Assert.Equal("node blue", Assert.Single(clusters.Rows).Pattern);
        var collocations = _analysis.ResearchCollocates([document], search, 1, 1);
        Assert.Equal(1, collocations.HitCount);
        Assert.Equal(new[] { "blue", "red" }, collocations.Candidates.Select(row => row.Word).Order());
    }

    [Fact]
    public void LemmatizedAlternativesMapBackToActualSurface()
    {
        var document = Doc("She ran quickly. They are running slowly.");
        var search = Search("", [new("run")], [new(new("quick*", SearchMode.Wildcard), 0, 1)]);
        var hit = Assert.Single(_analysis.Search(document, search, new(LemmatizeEnglish: true)));
        Assert.Equal("ran", document.Text[hit.Start..hit.End]);
    }

    [Fact]
    public void TotalUnionCapIsNotResetForEachAlternative()
    {
        var document = Doc("red blue green");
        var search = Search("red", [new("blue"), new("green")]) with { MaxMatches = 2 };
        Assert.Throws<InvalidOperationException>(() => _analysis.Search(document, search));
        Assert.Equal(2, _analysis.Search(document, Search("red", [new("red"), new("blue")]) with { MaxMatches = 2 }).Count);
    }

    [Fact]
    public void InvalidAndNestedPlansFailExplicitly()
    {
        var document = Doc("node red");
        Assert.Throws<ArgumentException>(() => _analysis.Search(document, Search("")));
        Assert.Throws<ArgumentException>(() => _analysis.Search(document, Search("node", [Search("red")])));
        Assert.Throws<ArgumentException>(() => _analysis.Search(document, Search("node", conditions: [new(new("red"), 0, 0)])));
        Assert.Throws<ArgumentException>(() => _analysis.Search(document, Search("node", conditions: [new(new("red"), 101, 0)])));
        Assert.Throws<ArgumentException>(() => _analysis.Search(document, Search("node", Enumerable.Repeat(new SearchOptions("red"), 257).ToArray())));
        Assert.Throws<ArgumentException>(() => _analysis.Search(document, Search("node", conditions: Enumerable.Repeat(new ContextCondition(new("red")), 65).ToArray())));
    }

    [Fact]
    public void CancellationAndEmptyContextResultsAreDeterministic()
    {
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => _analysis.Search(Doc("node"), Search("node"), cancellationToken: cancellation.Token));
        Assert.Empty(_analysis.Search(Doc("node"), Search("node", conditions: [new(new("red"))])));
        Assert.Single(_analysis.Search(Doc("node"), Search("node", conditions: [new(new("red"), Exclude: true)])));
    }
}
