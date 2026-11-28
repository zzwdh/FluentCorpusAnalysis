using System.Runtime.InteropServices;
using WordZ.Core.Analysis;
using WordZ.Core.Statistics;

namespace WordZ.Core.Tests;

public sealed class RustStatisticsTests
{
    [Fact]
    public void AllResearchMeasuresPreserveMissingValuesAndNumericalPrecision()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        (long A, long TotalA, long B, long TotalB)[] tables =
        [
            (0,0,0,0), (0,0,11,13), (9,9,13,13), (10,200,0,100),
            (0,400,11,200), (193,1000,1,2000), (125,1000,250,2000),
            (long.MaxValue - 1, long.MaxValue, long.MaxValue - 2, long.MaxValue)
        ];
        foreach (var (a, totalA, b, totalB) in tables)
        foreach (var likelihood in Enum.GetValues<LikelihoodMeasure>())
        foreach (var effect in Enum.GetValues<EffectMeasure>())
        {
            var reference = ResearchStatistics.Analyze(a, totalA, b, totalB, likelihood, effect, AnalysisBackend.Managed);
            var actual = ResearchStatistics.Analyze(a, totalA, b, totalB, likelihood, effect, AnalysisBackend.Rust);
            Assert.Equal(reference.IsDegenerate, actual.IsDegenerate);
            Assert.Equal(reference.HasSmallExpectedCounts, actual.HasSmallExpectedCounts);
            Assert.Equal(reference.EffectUsesZeroCorrection, actual.EffectUsesZeroCorrection);
            Near(reference.Likelihood, actual.Likelihood);
            Near(reference.PValue, actual.PValue);
            Near(reference.Effect, actual.Effect);
        }
    }

    [Fact]
    public void PlotPreservesWhitespaceMappingUnsortedAndOverlappingHits()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var document = new TextDocument("d", "d", "  abc def ghi  ");
        int[] starts = [2, 6, 10], ends = [5, 9, 13];
        TextMatch Hit(int start, int length) => new("d", "d", start, length, -1, 0);
        var hits = new[] { Hit(13,1), Hit(5,1), Hit(1,1), Hit(5,1), Hit(2,3), Hit(2,2) };
        foreach (var positions in new[] { starts, Array.Empty<int>() })
        foreach (var endPositions in new int[]?[] { null, positions.Length == 0 ? [] : ends })
        foreach (var ordered in new[] { hits, hits.OrderBy(x => x.Start).ThenBy(x => x.Length).ToArray() })
        {
            ResearchPlotStatistics Compute(AnalysisBackend backend) => ResearchPlot.AnalyzeTokenStarts(
                document, positions, ordered, 4, 1000, default, endPositions, backend);
            var reference = Compute(AnalysisBackend.Managed);
            var actual = Compute(AnalysisBackend.Rust);
            Assert.Equal(reference.Bins.ToArray(), actual.Bins.ToArray());
            Assert.Equal(reference.OccupiedBins, actual.OccupiedBins);
            Assert.Equal(reference.Frequency, actual.Frequency);
            Near(reference.NormalizedStandardDeviation, actual.NormalizedStandardDeviation);
            Near(reference.JuillandsD, actual.JuillandsD);
        }
    }

    private static void Near(double? reference, double? actual)
    {
        Assert.Equal(reference.HasValue, actual.HasValue);
        if (!reference.HasValue) return;
        if (!double.IsFinite(reference.Value) || reference.Value == 0)
        {
            Assert.Equal(reference, actual);
            return;
        }
        Assert.InRange(Math.Abs(reference.Value - actual!.Value), 0, 2e-12 * Math.Abs(reference.Value));
    }
}
