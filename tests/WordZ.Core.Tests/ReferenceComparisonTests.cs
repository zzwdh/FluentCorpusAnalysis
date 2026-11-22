using WordZ.Core.Analysis;
using WordZ.Core.Statistics;

namespace WordZ.Core.Tests;

public sealed class ReferenceComparisonTests
{
    private static ResearchFrequencyList Target => new(new ResearchFrequencyRow[] { new("fox", 10, 2, 4) }, 100, 5, ResearchItemSource.Word, "tokens");
    private static ResearchFrequencyList Reference => new(new ResearchFrequencyRow[] { new("fox", 2, 0) }, 200, 0, ResearchItemSource.Word, "tokens")
        { HasDocumentRanges = false, HasSentenceRanges = false };

    [Fact]
    public void UnknownReferenceCoverageKeepsFrequencyInferenceWithoutInventingCoverage()
    {
        var row = Assert.Single(KeywordComparison.Compare(Target, Reference).Rows);
        Assert.Equal(2, row.ReferenceFrequency);
        Assert.NotNull(row.RawPValue);
        Assert.Equal(3.321928094887362, row.Effect!.Value, 10);
        Assert.False(row.ReferenceRangeKnown); Assert.False(row.ReferenceSentenceRangeKnown);
        Assert.Null(row.ReferenceNormalizedRange); Assert.Null(row.RangeDirection);
        Assert.True(row.TargetRangeKnown); Assert.Equal(.4, row.TargetNormalizedRange);
    }

    [Theory]
    [InlineData(LikelihoodMeasure.TextDispersion2)]
    [InlineData(LikelihoodMeasure.TextDispersion4)]
    public void UnknownCoverageCannotBeUsedForDocumentDispersion(LikelihoodMeasure method)
        => Assert.Throws<ArgumentException>(() => KeywordComparison.Compare(Target, Reference, new() { Likelihood = method }));

    [Fact]
    public void UnknownCoverageCannotPassAFileRangeFilter()
        => Assert.Throws<ArgumentException>(() => KeywordComparison.Compare(Target, Reference, new() { MinimumRange = 1 }));

    [Fact]
    public void KnownCoverageRetainsFileDispersion()
    {
        var reference = Reference with { DocumentCount = 10, HasDocumentRanges = true,
            Rows = new ResearchFrequencyRow[] { new("fox", 2, 1) } };
        var row = Assert.Single(KeywordComparison.Compare(Target, reference, new() { Likelihood = LikelihoodMeasure.TextDispersion4 }).Rows);
        Assert.True(row.ReferenceRangeKnown); Assert.Equal(.1, row.ReferenceNormalizedRange);
    }
}
