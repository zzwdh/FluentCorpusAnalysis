using WordZ.Core.Statistics;

namespace WordZ.Core.Tests;

public sealed class StatisticsTests
{
    [Theory]
    [InlineData(false, 0.7936507936507936, 0.37299848361348714)]
    [InlineData(true, 0.44642857142857145, 0.5040358664525048)]
    public void PearsonAndYatesMatchFixedTable(bool yates, double chiSquare, double pValue)
    {
        var result = ContingencyTable.Analyze(10, 20, 30, 40, yates);

        Near(chiSquare, result.ChiSquare);
        Near(pValue, result.PValue);
        Assert.Equal(new ExpectedFrequencies(12, 18, 28, 42), result.Expected);
        Assert.False(result.IsDegenerate);
        Assert.False(result.HasSmallExpectedCounts);
        Assert.Equal(yates, result.YatesApplied);
        Assert.Equal(1, result.DegreesOfFreedom);
        Near(0.8043486460964835, result.LogLikelihood);
        Near(0.36979636792989634, result.LogLikelihoodPValue);
    }

    [Fact]
    public void YatesDoesNotMoveAnObservationPastItsExpectation()
    {
        var result = ContingencyTable.Analyze(1, 1, 1, 1, yates: true);
        Assert.Equal(0, result.ChiSquare);
        Assert.Equal(1, result.PValue);
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(0, 0, 2, 3)]
    [InlineData(0, 2, 0, 3)]
    [InlineData(3, 0, 0, 0)]
    public void ZeroMarginsProduceFlaggedResults(double a, double b, double c, double d)
    {
        var result = ContingencyTable.Analyze(a, b, c, d, yates: true);
        Assert.True(result.IsDegenerate);
        Assert.Equal(0, result.DegreesOfFreedom);
        Assert.Equal(0, result.ChiSquare);
        Assert.Equal(0, result.LogLikelihood);
        Assert.Equal(1, result.PValue);
        Assert.Equal(1, result.LogLikelihoodPValue);
        Assert.False(result.YatesApplied);
    }

    [Fact]
    public void SmallExpectedCountsAreReported()
    {
        var result = ContingencyTable.Analyze(0, 1, 1, 1);
        Assert.True(result.HasSmallExpectedCounts);
        Assert.False(result.IsDegenerate);
        Assert.True(result.MinimumExpected < 5);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void InvalidTableCellsAreRejected(double value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ContingencyTable.Analyze(value, 1, 1, 1));
    }

    [Fact]
    public void OverflowingTableTotalsAreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ContingencyTable.Analyze(double.MaxValue, double.MaxValue, 1, 1));
    }

    [Theory]
    [InlineData(1e-12, 0.9999992021154392)]
    [InlineData(0.1, 0.7518296340458492)]
    [InlineData(1, 0.31731050786291404)]
    [InlineData(2.999, 0.0833159272422498)]
    [InlineData(3, 0.08326451666355043)]
    [InlineData(3.841458820694124, 0.05000000000000007)]
    [InlineData(6.6348966010212145, 0.010000000000000002)]
    [InlineData(10, 0.0015654022580025488)]
    [InlineData(100, 1.5239706048320992e-23)]
    [InlineData(1000, 1.7958327848006388e-219)]
    public void ChiSquareSurvivalMatchesIndependentErfcValues(double statistic, double expectedP)
    {
        // This constructed table has expected cells = statistic and Pearson X² = statistic.
        // Expected p-values were calculated independently using Python math.erfc(sqrt(X²/2)).
        var result = ContingencyTable.Analyze(
            1.5 * statistic, 0.5 * statistic, 0.5 * statistic, 1.5 * statistic);

        Near(statistic, result.ChiSquare);
        Near(expectedP, result.PValue, relativeTolerance: 3e-12, absoluteTolerance: 1e-230);
    }

    [Fact]
    public void TableTransposeAndRowSwapPreserveStatistics()
    {
        var random = new Random(45192);
        for (var i = 0; i < 128; i++)
        {
            double a = random.Next(100000), b = random.Next(100000);
            double c = random.Next(100000), d = random.Next(100000);
            var original = ContingencyTable.Analyze(a, b, c, d);
            var transpose = ContingencyTable.Analyze(a, c, b, d);
            var swapped = ContingencyTable.Analyze(c, d, a, b);

            Near(original.ChiSquare, transpose.ChiSquare, absoluteTolerance: 1e-9);
            Near(original.LogLikelihood, swapped.LogLikelihood, absoluteTolerance: 1e-9);
            Assert.InRange(original.PValue, 0, 1);
            Assert.InRange(original.LogLikelihoodPValue, 0, 1);
            Assert.True(original.LogLikelihood >= 0);
        }
    }

    [Fact]
    public void KeywordMatchesFixedUnequalCorpusSample()
    {
        var row = Assert.Single(FrequencyComparison.Compare(
            Counts("word", 30), 1000, Counts("word", 10), 2000));

        Assert.Equal("word", row.Word);
        Near(30000, row.TargetPerMillion);
        Near(5000, row.ReferencePerMillion);
        Near(29.46272930097768, row.LogLikelihood);
        Near(5.700241182520336e-8, row.PValue, absoluteTolerance: 1e-19);
        Near(2.584962500721156, row.LogRatio);
        Assert.Equal(CorpusDirection.Target, row.DominantCorpus);
        Assert.False(row.LogRatioUsesZeroCorrection);
    }

    [Fact]
    public void DominanceUsesRelativeFrequency()
    {
        var row = Assert.Single(FrequencyComparison.Compare(
            Counts("word", 100), 10000, Counts("word", 300), 100000));

        Assert.True(row.ReferenceFrequency > row.TargetFrequency);
        Assert.Equal(CorpusDirection.Target, row.DominantCorpus);
        Assert.True(row.LogRatio > 0);
    }

    [Fact]
    public void ZeroFrequencyLogRatioCorrectionIsSymmetricAndDoesNotChangeLikelihood()
    {
        var original = Assert.Single(FrequencyComparison.Compare(
            Counts("word", 5), 1000, Counts(), 2000));
        var swapped = Assert.Single(FrequencyComparison.Compare(
            Counts(), 2000, Counts("word", 5), 1000));

        Near(4.321928094887363, original.LogRatio);
        Near(-original.LogRatio, swapped.LogRatio);
        Near(11.002826691003126, original.LogLikelihood);
        Near(original.LogLikelihood, swapped.LogLikelihood);
        Near(original.PValue, swapped.PValue);
        Assert.Equal(0, original.ReferenceFrequency);
        Assert.Equal(0, original.ReferencePerMillion);
        Assert.True(original.LogRatioUsesZeroCorrection);
        Assert.Equal(CorpusDirection.Reference, swapped.DominantCorpus);
    }

    [Fact]
    public void EqualRatesHaveNoDirectionOrEffect()
    {
        var row = Assert.Single(FrequencyComparison.Compare(
            Counts("word", 10), 1000, Counts("word", 20), 2000));
        Assert.Equal(CorpusDirection.Equal, row.DominantCorpus);
        Near(0, row.LogRatio);
        Near(0, row.LogLikelihood);
        Near(1, row.PValue);
    }

    [Fact]
    public void DirectionRemainsExactAtLongIntegerLimits()
    {
        var row = Assert.Single(FrequencyComparison.Compare(
            Counts("word", long.MaxValue - 1), long.MaxValue,
            Counts("word", long.MaxValue - 2), long.MaxValue));
        Assert.Equal(CorpusDirection.Target, row.DominantCorpus);
    }

    [Fact]
    public void VocabularyIsOrdinalUnionAndDoubleZeroRowsAreOmitted()
    {
        var target = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["A"] = 1, ["zero"] = 0 };
        var reference = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["a"] = 1 };
        var rows = FrequencyComparison.Compare(target, 2, reference, 2);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, row => row.Word == "A" && row.ReferenceFrequency == 0);
        Assert.Contains(rows, row => row.Word == "a" && row.TargetFrequency == 0);
        Assert.DoesNotContain(rows, row => row.Word == "zero");
    }

    [Fact]
    public void ComparisonRejectsEmptyCorporaAndInconsistentCounts()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyComparison.Compare(Counts(), 0, Counts(), 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyComparison.Compare(Counts(), 1, Counts(), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyComparison.Compare(Counts("word", -1), 1, Counts(), 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyComparison.Compare(Counts("word", 2), 1, Counts(), 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyComparison.Compare(
            new Dictionary<string, long> { ["a"] = 1, ["b"] = 1 }, 1, Counts(), 1));
        Assert.Throws<ArgumentNullException>(() => FrequencyComparison.Compare(null!, 1, Counts(), 1));
        Assert.Throws<ArgumentException>(() => FrequencyComparison.Compare(Counts("", 1), 1, Counts(), 1));
    }

    [Fact]
    public void CollocationMatchesFixedValidContingencyTable()
    {
        // Observations: [[20,80],[180,9720]], expected joint: 2.
        var result = CollocationMeasures.Calculate(20, 100, 200, 10000);
        Near(2, result.ExpectedJoint);
        Near(3.321928094887362, result.Mi);
        Near(4.024922359499621, result.TScore);
        Near(11.09310940439148, result.LogDice);
        Near(61.354578493570344, result.LogLikelihood);
        Near(4.766814897231113e-15, result.PValue, relativeTolerance: 5e-12, absoluteTolerance: 1e-27);
        Assert.True(result.HasJointObservation);
        Assert.False(result.IsDegenerate);
    }

    [Fact]
    public void FullWindowUnionIsValidAndKeepsDenseSelfCollocation()
    {
        // For "cat cat cat", raw ±1-window frequency is 4. The position union contains 3 tokens.
        var result = CollocationMeasures.Calculate(3, 3, 3, 3);
        Assert.True(result.HasJointObservation);
        Assert.True(result.IsDegenerate);
        Near(0, result.Mi);
        Near(0, result.TScore);
        Near(14, result.LogDice);
        Near(0, result.LogLikelihood);
        Near(1, result.PValue);
    }

    [Fact]
    public void ZeroJointAndEmptyPopulationAreExplicit()
    {
        var zero = CollocationMeasures.Calculate(0, 10, 10, 100);
        Assert.True(double.IsNegativeInfinity(zero.Mi));
        Assert.True(double.IsNegativeInfinity(zero.LogDice));
        Assert.True(double.IsNaN(zero.TScore));
        Assert.False(zero.HasJointObservation);
        Assert.False(zero.IsDegenerate);

        var empty = CollocationMeasures.Calculate(0, 0, 0, 0);
        Assert.True(empty.IsDegenerate);
        Assert.True(double.IsNaN(empty.Mi));
        Assert.True(double.IsNaN(empty.LogDice));
        Assert.True(double.IsNaN(empty.TScore));
        Assert.Equal(0, empty.LogLikelihood);
        Assert.Equal(1, empty.PValue);
    }

    [Theory]
    [InlineData(-1, 8, 8, 10)]
    [InlineData(0, -1, 0, 10)]
    [InlineData(0, 0, -1, 10)]
    [InlineData(0, 0, 0, -1)]
    [InlineData(2, 1, 4, 10)]
    [InlineData(2, 4, 1, 10)]
    [InlineData(0, 11, 0, 10)]
    [InlineData(0, 0, 11, 10)]
    [InlineData(0, 8, 8, 10)]
    public void InvalidCollocationMarginsAreRejected(long joint, long context, long candidate, long total)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CollocationMeasures.Calculate(joint, context, candidate, total));
    }

    private static Dictionary<string, long> Counts(string? word = null, long frequency = 0)
        => word is null ? new(StringComparer.Ordinal) : new(StringComparer.Ordinal) { [word] = frequency };

    private static void Near(double expected, double actual, double relativeTolerance = 2e-12, double absoluteTolerance = 2e-14)
    {
        Assert.True(double.IsFinite(actual), $"Expected a finite result, got {actual:R}.");
        var tolerance = Math.Max(absoluteTolerance, Math.Abs(expected) * relativeTolerance);
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"Expected {expected:R}, actual {actual:R}, tolerance {tolerance:R}.");
    }
}
