using WordZ.Core.Analysis;
using WordZ.Core.Statistics;

namespace WordZ.Core.Tests;

public sealed class ResearchPlotTests
{
    [Fact]
    public void UniformHitsHaveUnitRangeAndDAndZeroDeviation()
    {
        var (document, tokens) = Document(8);
        var result = ResearchPlot.Analyze(document, tokens, Hits(document, tokens, 0, 2, 4, 6), 4);
        Assert.Equal(new long[] { 1, 1, 1, 1 }, result.Bins.Select(b => b.Frequency));
        Assert.Equal(4, result.Frequency);
        Assert.Equal(4, result.OccupiedBins);
        Near(1, result.Range);
        Near(0, result.StandardDeviation);
        Near(0, result.NormalizedStandardDeviation!.Value);
        Near(1, result.JuillandsD!.Value);
        Near(5000, result.NormalizedFrequency!.Value);
        Assert.Equal(PlotCoordinateBasis.Tokens, result.CoordinateBasis);
    }

    [Fact]
    public void ClusteredHitsMatchIndependentPopulationDeviationAndJuillandFormula()
    {
        var (document, tokens) = Document(16);
        var result = ResearchPlot.Analyze(document, tokens, Hits(document, tokens, 0, 1, 2, 3), 4);
        // Counts [4,0,0,0], mean=1, population variance=(9+1+1+1)/4=3.
        Near(Math.Sqrt(3), result.StandardDeviation);
        Near(Math.Sqrt(3), result.NormalizedStandardDeviation!.Value);
        Near(0, result.JuillandsD!.Value);
        Near(0.25, result.Range);

        var split = ResearchPlot.Analyze(document, tokens, Hits(document, tokens, 0, 1, 12, 13), 4);
        // [2,0,0,2], mean=1, variance=1, CV=1, D=1−1/sqrt(3).
        Near(1, split.StandardDeviation);
        Near(1, split.NormalizedStandardDeviation!.Value);
        Near(1 - 1 / Math.Sqrt(3), split.JuillandsD!.Value);
        Near(0.5, split.Range);
    }

    [Fact]
    public void BinsHaveExactHalfOpenTokenAndSourceBoundaries()
    {
        var (document, tokens) = Document(5);
        var result = ResearchPlot.Analyze(document, tokens, Hits(document, tokens, 0, 1, 2, 3, 4), 3, 100);
        Assert.Equal(new[] { 2, 2, 1 }, result.Bins.Select(b => b.TokenCount));
        Assert.Equal(new[] { 0, 2, 4 }, result.Bins.Select(b => b.StartToken));
        Assert.Equal(new long[] { 2, 2, 1 }, result.Bins.Select(b => b.Frequency));
        Assert.Equal(new[] { 0, tokens[2].Start, tokens[4].Start }, result.Bins.Select(b => b.StartCharacter));
        Assert.Equal(new[] { tokens[2].Start, tokens[4].Start, document.Text.Length }, result.Bins.Select(b => b.EndCharacter));
        Assert.All(result.Bins, b => Near(100, b.NormalizedFrequency!.Value));
        Near(100, result.NormalizedFrequency!.Value);
    }

    [Fact]
    public void ZeroHitsKeepZeroFrequencyAndMissingCvOrD()
    {
        var (document, tokens) = Document(8);
        var result = ResearchPlot.Analyze(document, tokens, [], 4);
        Near(0, result.NormalizedFrequency!.Value);
        Near(0, result.Range);
        Near(0, result.StandardDeviation);
        Assert.Null(result.NormalizedStandardDeviation);
        Assert.Null(result.JuillandsD);
    }

    [Fact]
    public void SingleCoordinateCapsBinsAndDoesNotInventJuillandD()
    {
        var (document, tokens) = Document(1);
        var result = ResearchPlot.Analyze(document, tokens, Hits(document, tokens, 0), 20);
        Assert.Equal(1, result.BinCount);
        Assert.Equal(20, result.RequestedBinCount);
        Assert.Null(result.JuillandsD);
        Near(0, result.NormalizedStandardDeviation!.Value);
        Near(1, result.Range);
    }

    [Fact]
    public void IdenticalSpansAreDeduplicatedButDistinctOverlappingSpansCount()
    {
        var (document, tokens) = Document(8);
        var hit = new TextMatch(document.Id, document.Name, 0, 1, 0, 1);
        var longer = hit with { Length = 3, TokenLength = 2 };
        var result = ResearchPlot.Analyze(document, tokens, [hit, hit, longer], 4);
        Assert.Equal(2, result.Frequency);
        Assert.Equal(2, result.Bins[0].Frequency);
    }

    [Fact]
    public void SourceOffsetsDetermineBinsRatherThanUntrustedTokenIndices()
    {
        var (document, tokens) = Document(4);
        var match = new TextMatch(document.Id, document.Name, tokens[2].Start, 1, 0, 0);
        var result = ResearchPlot.Analyze(document, tokens, [match], 4);
        Assert.Equal(new long[] { 0, 0, 1, 0 }, result.Bins.Select(b => b.Frequency));
        var whitespace = match with { Start = tokens[1].End };
        Assert.Equal(1, ResearchPlot.Analyze(document, tokens, [whitespace], 4).Bins[2].Frequency);
    }

    [Fact]
    public void CachedStartsAndEndsPreservePartialWordAndWhitespaceMapping()
    {
        var document = new TextDocument("id", "sample", "alpha   beta");
        AnalysisToken[] tokens = [new("alpha", "alpha", 0, 5, 0), new("beta", "beta", 8, 4, 0)];
        TextMatch[] matches = [new("id", "sample", 2, 1, 0, 0), new("id", "sample", 6, 1, 0, 0), new("id", "sample", 9, 1, 0, 0)];
        var full = ResearchPlot.Analyze(document, tokens, matches, 2);
        var cached = ResearchPlot.AnalyzeTokenStarts(document, [0, 8], matches, 2, tokenEnds: [5, 12]);
        Assert.Equal(new long[] { 1, 2 }, cached.Bins.Select(b => b.Frequency));
        Assert.Equal(full.Bins.ToArray(), cached.Bins.ToArray());
        Assert.Equal(full.JuillandsD, cached.JuillandsD);
        Assert.Equal(full.NormalizedFrequency, cached.NormalizedFrequency);
        // Explicit no-end fallback: each token start owns the interval up to the following start.
        var startsOnly = ResearchPlot.AnalyzeTokenStarts(document, [0, 8], matches, 2);
        Assert.Equal(new long[] { 2, 1 }, startsOnly.Bins.Select(b => b.Frequency));
    }

    [Fact]
    public void PunctuationOnlyTextUsesExplicitCharacterCoordinatesWithoutTokenNorm()
    {
        var document = new TextDocument("id", "punctuation", "!?!?");
        var match = new TextMatch("id", "punctuation", 2, 1, 0, 0);
        var result = ResearchPlot.Analyze(document, [], [match], 2);
        Assert.Equal(PlotCoordinateBasis.Characters, result.CoordinateBasis);
        Assert.Null(result.NormalizedFrequency);
        Assert.All(result.Bins, b => Assert.Null(b.NormalizedFrequency));
        Assert.Equal(new long[] { 0, 1 }, result.Bins.Select(b => b.Frequency));
        var empty = ResearchPlot.Analyze(new("empty", "empty", ""), [], [], 10);
        Assert.Equal(1, empty.BinCount);
        Assert.Null(empty.NormalizedFrequency);
        Assert.Null(empty.JuillandsD);
    }

    [Fact]
    public void ImpossibleSpansAndInvalidOptionsAreRejected()
    {
        var (document, tokens) = Document(4);
        Assert.Throws<ArgumentOutOfRangeException>(() => ResearchPlot.Analyze(document, tokens, [], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ResearchPlot.Analyze(document, tokens, [], normalizationBase: double.NaN));
        Assert.Throws<ArgumentException>(() => ResearchPlot.Analyze(document, tokens, [new("other", "other", 0, 1, 0, 1)]));
        Assert.Throws<ArgumentException>(() => ResearchPlot.Analyze(document, tokens, [new(document.Id, document.Name, 0, 0, 0, 0)]));
        Assert.Throws<ArgumentException>(() => ResearchPlot.Analyze(document, tokens, [new(document.Id, document.Name, document.Text.Length, 1, 0, 1)]));
        Assert.Throws<ArgumentException>(() => ResearchPlot.Analyze(document, tokens.Reverse().ToArray(), []));
        Assert.Throws<ArgumentException>(() => ResearchPlot.AnalyzeTokenStarts(document, [2, 0], []));
        Assert.Throws<ArgumentException>(() => ResearchPlot.AnalyzeTokenStarts(document, [0, 2], [], tokenEnds: [1]));
        Assert.Throws<ArgumentException>(() => ResearchPlot.AnalyzeTokenStarts(document, [0, 2], [], tokenEnds: [3, 4]));
    }

    [Fact]
    public void PlotHonorsCancellation()
    {
        var (document, tokens) = Document(4);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => ResearchPlot.Analyze(document, tokens, [], cancellationToken: cancel.Token));
    }

    private static (TextDocument Document, AnalysisToken[] Tokens) Document(int count)
    {
        var text = string.Join(' ', Enumerable.Repeat("a", count));
        return (new("id", "sample", text), Enumerable.Range(0, count)
            .Select(i => new AnalysisToken("a", "a", i * 2, 1, 0)).ToArray());
    }

    private static TextMatch[] Hits(TextDocument document, AnalysisToken[] tokens, params int[] indexes) =>
        indexes.Select(i => new TextMatch(document.Id, document.Name, tokens[i].Start, tokens[i].Length, i, 1)).ToArray();

    private static void Near(double expected, double actual) =>
        Assert.True(Math.Abs(expected - actual) <= 2e-12, $"Expected {expected:R}, actual {actual:R}.");
}
