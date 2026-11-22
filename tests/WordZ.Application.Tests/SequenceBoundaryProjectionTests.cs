using System.Text.Json;
using WordZ.Core.Analysis;
using WordZ.Workflows;

namespace WordZ.Workflows.Tests;

public sealed class SequenceBoundaryProjectionTests
{
    private static readonly TokenizationOptions Rules = new() { TokenPattern = "a b|b c|[a-z]" };
    private static readonly TextDocument[] Documents = [new("a", "Space", "a b c"), new("b", "Tab", "a\tb c")];

    [Theory]
    [InlineData("ngram")]
    [InlineData("cluster")]
    [InlineData("keyword")]
    public void SequenceResultsAndComparisonsLinkBackToTheirOwnTokenSpans(string route)
    {
        var engine = new TextAnalysisService();
        var calculator = new AnalysisCalculator(engine);
        var research = ResearchParameters.Default with { Source = ResearchItemSource.NGram, MinRange = 0 };
        var request = new AnalysisRequest(route, route == "keyword" ? [Documents[0]] : Documents,
            route == "keyword" ? [Documents[1]] : [], new("c", WholeWord: false), Rules, 2, 1, 1, research: research);
        var result = calculator.Calculate(request);
        Assert.Equal(2, result.Rows.Count);
        foreach (var row in result.Rows)
        {
            Assert.Equal(2, row.Lookup!.SequenceTokens!.Count);
            Assert.Empty(row.Lookup.OpenSlotPositions!);
            var restored = JsonSerializer.Deserialize<ResearchConcordanceQuery>(JsonSerializer.Serialize(row.Lookup))!;
            Assert.Single(engine.ResearchKwic(row.Sources!, restored, options: Rules));
            if (row.Detail is { } detail)
                Assert.Single(engine.ResearchKwic(row.Sources!, Assert.Single(detail.Rows).Lookup!, options: Rules));
        }
    }

    [Fact]
    public void VariantProjectionRetainsExplicitSlotsAndLiteralAsterisks()
    {
        var engine = new TextAnalysisService();
        var calculator = new AnalysisCalculator(engine);
        TextDocument[] documents = [new("a", "Source", "* x a x")];
        var rules = new TokenizationOptions { ExcludePunctuation = false, TokenPattern = @"\*|[a-z]+" };
        var literal = calculator.Calculate(new("ngram", documents, [], new(""), rules, 2, 1, 1));
        var literalRow = Assert.Single(literal.Rows, row => row.Lookup!.SequenceTokens!.SequenceEqual(new[] { "*", "x" }));
        Assert.Empty(literalRow.Lookup!.OpenSlotPositions!);
        Assert.Single(engine.ResearchKwic(documents, literalRow.Lookup, options: rules));
        var slots = calculator.Calculate(new("ngram", documents, [], new(""), rules, 2, 1, 1,
            research: ResearchParameters.Default with { OpenSlots = "1" }));
        var pattern = Assert.Single(slots.Rows, row => row.Lookup!.SequenceTokens!.SequenceEqual(new[] { "*", "x" }));
        Assert.Equal(new[] { 0 }, pattern.Lookup!.OpenSlotPositions);
        Assert.Equal(2, engine.ResearchKwic(documents, pattern.Lookup, options: rules).Count);
        foreach (var variant in pattern.Detail!.Rows)
        {
            Assert.Empty(variant.Lookup!.OpenSlotPositions!);
            Assert.Single(engine.ResearchKwic(documents, variant.Lookup, options: rules));
        }
    }

    [Fact]
    public void RequestSnapshotsNestedReferenceTokensAndSlotPositions()
    {
        var tokens = new List<string> { "a b", "c" }; var slots = new List<int>();
        var reference = new ResearchFrequencyList([new("display", 1, 1) { Tokens = tokens, OpenSlotPositions = slots }],
            1, 1, ResearchItemSource.NGram, "Windows");
        var request = new AnalysisRequest("keyword", [Documents[0]], [], new(""), Rules, 2, 1, 1,
            research: ResearchParameters.Default with { Source = ResearchItemSource.NGram }, referenceList: reference);
        tokens[0] = "changed"; slots.Add(0);
        Assert.Equal(new[] { "a b", "c" }, request.ReferenceList!.Rows[0].Tokens);
        Assert.Empty(request.ReferenceList.Rows[0].OpenSlotPositions!);
        var row = Assert.Single(new AnalysisCalculator(new()).Calculate(request).Rows);
        Assert.Equal(new[] { "a b", "c" }, row.Lookup!.SequenceTokens);
        Assert.Empty(row.Lookup.OpenSlotPositions!);
    }
}
