using WordZ.Core.Analysis;
using WordZ.Core.Statistics;

namespace WordZ.Core.Tests;

public sealed class ResearchStatisticsTests
{
    // Independent fixture: [[10,20],[30,40]], E=[[12,18],[28,42]].
    // LL2=2*(10 ln(10/12)+30 ln(30/28)); LL4 adds 20 ln(20/18)+40 ln(40/42).
    [Theory]
    [InlineData(LikelihoodMeasure.LogLikelihood4, 0.8043486460964835, 0.36979636792989634)]
    [InlineData(LikelihoodMeasure.LogLikelihood2, 0.49314115333799347, null)]
    [InlineData(LikelihoodMeasure.PearsonChiSquare, 0.7936507936507936, 0.37299848361348714)]
    public void IndependentFixedTableLikelihoods(LikelihoodMeasure measure, double expected, double? p)
    {
        var result = ResearchStatistics.Analyze(10, 30, 30, 70, measure);
        Near(expected, result.Likelihood!.Value);
        if (p.HasValue)
            Near(p.Value, result.PValue!.Value);
        Assert.InRange(result.PValue!.Value, 0, 1);
        Assert.False(result.IsDegenerate);
    }

    [Theory]
    [InlineData(EffectMeasure.MI, -0.2630344058337938)] // log2(10/12)
    [InlineData(EffectMeasure.MI2, 3.0588936890535687)] // log2(100/12)
    [InlineData(EffectMeasure.MI3, 6.380821783940931)] // log2(1000/12)
    [InlineData(EffectMeasure.Dice, 0.2857142857142857)] // 20/(30+40)
    [InlineData(EffectMeasure.LogDice, 12.192645077942396)] // 14+log2(2/7)
    [InlineData(EffectMeasure.LogRatio, -0.36257007938470825)] // log2((10/30)/(30/70))
    [InlineData(EffectMeasure.TScore, -0.6324555320336759)] // -2/sqrt(10), not printed sqrt(O12)
    [InlineData(EffectMeasure.ZScore, -0.5773502691896258)] // -2/sqrt(12)
    public void IndependentFixedTableEffects(EffectMeasure measure, double expected)
    {
        var result = ResearchStatistics.Analyze(10, 30, 30, 70, effect: measure);
        Near(expected, result.Effect!.Value);
        Assert.False(result.EffectUsesZeroCorrection);
    }

    [Theory]
    [InlineData(LikelihoodMeasure.TextDispersion4, 0.8043486460964835)]
    [InlineData(LikelihoodMeasure.TextDispersion2, 0.49314115333799347)]
    public void TextDispersionUsesFilesWhileEffectsAndKeywordDirectionUseFrequencies(LikelihoodMeasure measure, double expected)
    {
        var target = List(300, 30, new ResearchFrequencyRow("term", 100, 10, 15));
        var reference = List(700, 70, new ResearchFrequencyRow("term", 50, 30, 32));
        var result = KeywordComparison.Compare(target, reference, new() { Likelihood = measure });
        var row = Assert.Single(result.Rows);
        Near(expected, row.Likelihood!.Value);
        Near(Math.Log2(14.0 / 3), row.Effect!.Value);
        Assert.Equal(CorpusDirection.Target, row.Direction);
        Assert.Equal(CorpusDirection.Reference, row.RangeDirection);
        Assert.Equal(15, row.TargetSentenceRange);
        Near(1.0 / 3, row.TargetNormalizedRange!.Value);
        Near(3.0 / 7, row.ReferenceNormalizedRange!.Value);
        Near(10_000.0 / 3, row.TargetNormalizedFrequency!.Value);
    }

    [Theory]
    [InlineData(ResearchItemSource.Word)]
    [InlineData(ResearchItemSource.Cluster)]
    [InlineData(ResearchItemSource.NGram)]
    [InlineData(ResearchItemSource.Collocate)]
    public void EverySourceUsesItsDeclaredOpportunityPopulation(ResearchItemSource source)
    {
        var target = List(1000, 10, new ResearchFrequencyRow("entry", 30, 3)) with { Source = source };
        var reference = List(2000, 20, new ResearchFrequencyRow("entry", 10, 2)) with { Source = source };
        var row = Assert.Single(KeywordComparison.Compare(target, reference).Rows);
        Near(29.46272930097768, row.Likelihood!.Value);
        Near(5.700241182520336e-8, row.RawPValue!.Value);
        Near(2.584962500721156, row.Effect!.Value);
        Near(300, row.TargetNormalizedFrequency!.Value);
        Near(50, row.ReferenceNormalizedFrequency!.Value);
        Near(0.3, row.TargetNormalizedRange!.Value);
    }

    [Fact]
    public void BonferroniFamilySurvivesDirectionPAndEffectAndTopFilters()
    {
        var target = List(1000, 10, new ResearchFrequencyRow("positive", 30, 4), new ResearchFrequencyRow("negative", 10, 2), new ResearchFrequencyRow("equal", 5, 1));
        var reference = List(1000, 10, new ResearchFrequencyRow("positive", 10, 2), new ResearchFrequencyRow("negative", 30, 4), new ResearchFrequencyRow("equal", 5, 1));
        var result = KeywordComparison.Compare(target, reference, new()
        {
            Bonferroni = true, Direction = KeywordDirection.Positive, MaximumPValue = 0.05,
            MinimumAbsoluteEffect = 1, TopCount = 1, EffectTopCount = 1
        });
        var row = Assert.Single(result.Rows);
        Assert.Equal("positive", row.Item);
        Assert.Equal(3, result.TestedItemCount);
        Assert.Equal(3, result.CandidateItemCount);
        Near(row.RawPValue!.Value * 3, row.AdjustedPValue!.Value);
        var all = KeywordComparison.Compare(target, reference, new() { Bonferroni = true });
        Assert.Equal(1, all.Rows.Single(r => r.Item == "equal").AdjustedPValue);

        var prespecified = KeywordComparison.Compare(target, reference, new() { MinimumFrequency = 20, Bonferroni = true });
        Assert.Equal(2, prespecified.TestedItemCount);
        Assert.All(prespecified.Rows, r => Near(r.RawPValue!.Value * 2, r.AdjustedPValue!.Value));
    }

    [Fact]
    public void MaxSideThresholdRetainsReferenceOnlyNegativeItems()
    {
        var target = List(100, 10);
        var reference = List(100, 10, new ResearchFrequencyRow("absent", 20, 4));
        var result = KeywordComparison.Compare(target, reference, new()
        {
            MinimumFrequency = 20, MinimumRange = 4, Direction = KeywordDirection.Negative
        });
        var row = Assert.Single(result.Rows);
        Assert.Equal(0, row.TargetFrequency);
        Assert.Equal(CorpusDirection.Reference, row.Direction);
        Assert.True(row.EffectUsesZeroCorrection);
        Near(Math.Log2(0.5 / 20), row.Effect!.Value);
        Assert.Empty(KeywordComparison.Compare(target, reference, new() { MinimumRange = 5 }).Rows);
        Assert.Empty(KeywordComparison.Compare(target, reference, new() { Direction = KeywordDirection.Positive }).Rows);
    }

    [Fact]
    public void EffectTopNAndLikelihoodTopNAreSeparateAndPreserveTheTestedFamily()
    {
        var target = List(1000, 10, new ResearchFrequencyRow("strong", 50, 5), new ResearchFrequencyRow("rare", 2, 1));
        var reference = List(1000, 10, new ResearchFrequencyRow("strong", 25, 4));
        var effect = KeywordComparison.Compare(target, reference, new() { EffectTopCount = 1, Bonferroni = true });
        var likelihood = KeywordComparison.Compare(target, reference, new() { TopCount = 1 });
        Assert.Equal("rare", Assert.Single(effect.Rows).Item);
        Assert.Equal("strong", Assert.Single(likelihood.Rows).Item);
        Assert.Equal(2, effect.TestedItemCount);
        Assert.Equal("rare", Assert.Single(KeywordComparison.Compare(target, reference, new() { MinimumEffect = 1.5 }).Rows).Item);
    }

    [Fact]
    public void DirectionUsesIntegerCrossProductsBeyondDoublePrecision()
    {
        const long b = 9_007_199_254_740_992;
        var target = List(b + 2, 1, new ResearchFrequencyRow("term", b + 1, 1));
        var reference = List(b + 1, 1, new ResearchFrequencyRow("term", b, 1));
        // (b+1)^2 − b*(b+2) = 1, although the two double ratios round to the same value.
        Assert.Equal(CorpusDirection.Target, Assert.Single(KeywordComparison.Compare(target, reference).Rows).Direction);
    }

    [Fact]
    public void RawAndAdjustedPValuesRemainSeparateAndNormalizationScaleIsSelectable()
    {
        var target = List(100, 10, new ResearchFrequencyRow("a", 2, 1), new ResearchFrequencyRow("b", 1, 1));
        var reference = List(200, 20, new ResearchFrequencyRow("a", 1, 1), new ResearchFrequencyRow("b", 4, 2));
        var result = KeywordComparison.Compare(target, reference, new() { Bonferroni = true, NormalizationBase = 1_000_000 });
        var a = result.Rows.Single(r => r.Item == "a");
        Near(20_000, a.TargetNormalizedFrequency!.Value);
        Near(5000, a.ReferenceNormalizedFrequency!.Value);
        Near(0.1, a.TargetNormalizedRange!.Value);
        Near(Math.Min(1, a.RawPValue!.Value * 2), a.AdjustedPValue!.Value);
    }

    [Fact]
    public void ZeroTokenOrDocumentPopulationProducesMissingStatistics()
    {
        var empty = List(0, 0);
        var nonempty = List(100, 3, new ResearchFrequencyRow("term", 10, 2));
        var result = KeywordComparison.Compare(empty, nonempty);
        var row = Assert.Single(result.Rows);
        Assert.Null(row.TargetNormalizedFrequency);
        Assert.Null(row.TargetNormalizedRange);
        Assert.Null(row.Likelihood);
        Assert.Null(row.RawPValue);
        Assert.Null(row.AdjustedPValue);
        Assert.Null(row.Effect);
        Assert.Null(row.Direction);
        Assert.True(row.IsDegenerate);
        Assert.Equal(0, result.TestedItemCount);
        var td = Assert.Single(KeywordComparison.Compare(empty, nonempty, new() { Likelihood = LikelihoodMeasure.TextDispersion4 }).Rows);
        Assert.Null(td.RawPValue);
        Assert.Empty(KeywordComparison.Compare(empty, nonempty, new() { MaximumPValue = 1 }).Rows);
    }

    [Fact]
    public void ZeroMarginsDoNotInventAnInferentialTestButCanRetainDescriptiveEffects()
    {
        var result = ResearchStatistics.Analyze(10, 10, 20, 20);
        Assert.True(result.IsDegenerate);
        Assert.Null(result.Likelihood);
        Assert.Null(result.PValue);
        Near(0, result.Effect!.Value);
        Assert.Null(ResearchStatistics.Analyze(0, 10, 0, 20).Effect);
    }

    [Fact]
    public void ZeroObservedEffectLimitsAreDistinguishedFromUndefinedMeasures()
    {
        Assert.Equal(double.NegativeInfinity, ResearchStatistics.Analyze(0, 30, 10, 70, effect: EffectMeasure.MI).Effect);
        Assert.Equal(double.NegativeInfinity, ResearchStatistics.Analyze(0, 30, 10, 70, effect: EffectMeasure.LogDice).Effect);
        Assert.Equal(0, ResearchStatistics.Analyze(0, 30, 10, 70, effect: EffectMeasure.Dice).Effect);
        Assert.Null(ResearchStatistics.Analyze(0, 30, 10, 70, effect: EffectMeasure.TScore).Effect);
        Near(-3 / Math.Sqrt(3), ResearchStatistics.Analyze(0, 30, 10, 70, effect: EffectMeasure.ZScore).Effect!.Value);
    }

    [Fact]
    public void UniqueExposureAssociationMatchesTheIndependentTable()
    {
        // Corpus 100 tokens; window union has 30, candidate 40; intersection 10 -> [[10,20],[30,40]].
        var result = ResearchAssociation.Analyze(10, 30, 40, 100, effect: EffectMeasure.Dice);
        Near(0.8043486460964835, result.Likelihood!.Value);
        Near(2.0 / 7, result.Effect!.Value);
        Assert.Throws<ArgumentException>(() => ResearchAssociation.Analyze(10, 30, 40, 100, LikelihoodMeasure.TextDispersion4));
        Assert.Throws<ArgumentOutOfRangeException>(() => ResearchAssociation.Analyze(10, 130, 40, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => ResearchAssociation.Analyze(0, 90, 40, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => ResearchAssociation.Analyze(41, 50, 40, 100));
    }

    [Theory]
    [InlineData(-1, 10, 1, 10)]
    [InlineData(11, 10, 1, 10)]
    [InlineData(1, -1, 1, 10)]
    [InlineData(1, 10, 11, 10)]
    public void ImpossibleCountTablesAreRejected(long a, long n1, long c, long n2)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ResearchStatistics.Analyze(a, n1, c, n2));
    }

    [Fact]
    public void InconsistentOrIncomparableFrequencyListsAreRejected()
    {
        var valid = List(100, 3, new ResearchFrequencyRow("term", 10, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeywordComparison.Compare(valid with { Population = 9 }, valid));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeywordComparison.Compare(valid with { DocumentCount = 1 }, valid));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeywordComparison.Compare(List(100, 3, new ResearchFrequencyRow("term", 2, 3)), valid));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeywordComparison.Compare(List(100, 3, new ResearchFrequencyRow("term", 2, 0)), valid));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeywordComparison.Compare(valid with { DocumentCount = 0 }, valid));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeywordComparison.Compare(List(10, 3, new ResearchFrequencyRow("a", 6, 1), new ResearchFrequencyRow("b", 6, 1)), valid));
        Assert.Throws<ArgumentException>(() => KeywordComparison.Compare(List(100, 3, new ResearchFrequencyRow("term", 1, 1), new ResearchFrequencyRow("term", 2, 1)), valid));
        Assert.Throws<ArgumentException>(() => KeywordComparison.Compare(valid, valid with { Source = ResearchItemSource.NGram }));
        Assert.Throws<ArgumentException>(() => KeywordComparison.Compare(valid, valid, new() { Effect = EffectMeasure.LogDice, MinimumAbsoluteEffect = 3 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeywordComparison.Compare(valid, valid, new() { MaximumPValue = double.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeywordComparison.Compare(valid, valid, new() { NormalizationBase = 0 }));
    }

    [Fact]
    public void ComparisonHonorsCancellation()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => KeywordComparison.Compare(List(100, 3), List(100, 3), cancellationToken: cancel.Token));
    }

    private static ResearchFrequencyList List(long population, int documents, params ResearchFrequencyRow[] rows) =>
        new(rows, population, documents, ResearchItemSource.Word, "tokens");

    private static void Near(double expected, double actual)
    {
        var tolerance = Math.Max(2e-14, Math.Abs(expected) * 2e-12);
        Assert.True(double.IsFinite(actual) && Math.Abs(expected - actual) <= tolerance,
            $"Expected {expected:R}, actual {actual:R}, tolerance {tolerance:R}.");
    }
}
