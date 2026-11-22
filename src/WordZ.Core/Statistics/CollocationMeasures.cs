using System;

namespace WordZ.Core.Statistics;

/// <summary>
/// Association measures for a valid context/candidate contingency table. MI and LogDice are
/// negative infinity when joint=0 with positive margins; TScore is NaN when joint=0.
/// MI/LogDice are NaN when their denominator is zero. Callers should display undefined values
/// explicitly rather than serialize nonfinite doubles as ordinary JSON numbers.
/// </summary>
public sealed record CollocationStatistics(double Mi, double TScore, double LogDice, double LogLikelihood)
{
    public double ExpectedJoint { get; init; }
    public double PValue { get; init; }
    public bool HasJointObservation { get; init; }
    public bool IsDegenerate { get; init; }
    public bool HasSmallExpectedCounts { get; init; }
}

/// <summary>MI, conventional t-score, LogDice and four-term G² with explicit sampling semantics.</summary>
/// <remarks>
/// AntConc 4.4.2 help (July 20, 2026), Statistics, pp. 40–42:
/// https://www.laurenceanthony.net/software/antconc/releases/AntConc442/docs/help.pdf .
/// Anthony (2023), pp. 1–2, treats the unique context-token set as the target and the rest of the
/// corpus as the reference: https://www.laurenceanthony.net/resources/statistics/common_statistics_used_in_corpus_linguistics.pdf .
/// We use E=R1×C1/N; MI=log₂(O/E); LogDice=14+log₂(2O/(R1+C1)); G² uses all four cells.
/// TScore=(O−E)/sqrt(O), as explicitly given by Stefan Evert (2016), Unit 4, p. 4:
/// https://sigil.r-forge.r-project.org/materials/04_collocation_analysis.pdf .
/// The AntConc 4.4.2 printed t-score denominator is sqrt(O12); that conflicts with Evert's formula.
/// We adopt Evert's conventional measure and do not claim binary-for-binary AntConc equivalence.
/// </remarks>
public static class CollocationMeasures
{
    /// <summary>
    /// Builds [[joint,contextTokenCount−joint],[collocateFrequency−joint,
    /// corpusSize−contextTokenCount−collocateFrequency+joint]]. All counts refer to one population
    /// of unique token positions: overlapping hit windows must be unioned before counting.
    /// <paramref name="joint"/> is the number of unique candidate positions in that context set,
    /// <paramref name="contextTokenCount"/> is the size of that set, and
    /// <paramref name="collocateFrequency"/> is the candidate's frequency in the whole corpus.
    /// Raw per-hit co-occurrence frequency, hit-window incidence and node frequency are separate
    /// presentation measures and must not be substituted for these margins.
    /// An all-zero corpus is accepted and flagged degenerate; inconsistent counts are rejected.
    /// </summary>
    public static CollocationStatistics Calculate(
        long joint, long contextTokenCount, long collocateFrequency, long corpusSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(joint);
        ArgumentOutOfRangeException.ThrowIfNegative(contextTokenCount);
        ArgumentOutOfRangeException.ThrowIfNegative(collocateFrequency);
        ArgumentOutOfRangeException.ThrowIfNegative(corpusSize);
        if (contextTokenCount > corpusSize)
            throw new ArgumentOutOfRangeException(nameof(contextTokenCount), "Context exposure cannot exceed the corpus population.");
        if (collocateFrequency > corpusSize)
            throw new ArgumentOutOfRangeException(nameof(collocateFrequency), "Candidate frequency cannot exceed the corpus population.");
        if (joint > contextTokenCount || joint > collocateFrequency)
            throw new ArgumentOutOfRangeException(nameof(joint), "The intersection cannot exceed either marginal count.");

        var outsideCandidate = collocateFrequency - joint;
        var outsidePopulation = corpusSize - contextTokenCount;
        if (outsideCandidate > outsidePopulation)
            throw new ArgumentOutOfRangeException(nameof(joint), "The supplied intersection produces a negative outside-context cell.");

        var statistics = ContingencyTable.Analyze(
            joint, contextTokenCount - joint,
            outsideCandidate, outsidePopulation - outsideCandidate);
        var expected = statistics.ExpectedA;
        var mi = expected == 0
            ? double.NaN
            : joint == 0 ? double.NegativeInfinity : Math.Log2(joint) - Math.Log2(expected);
        var tScore = joint == 0 ? double.NaN : (joint - expected) / Math.Sqrt(joint);
        var margins = (double)contextTokenCount + collocateFrequency;
        var logDice = margins == 0
            ? double.NaN
            : joint == 0 ? double.NegativeInfinity : 14 + Math.Log2(2.0 * joint / margins);

        return new CollocationStatistics(mi, tScore, logDice, statistics.LogLikelihood)
        {
            ExpectedJoint = expected,
            PValue = statistics.LogLikelihoodPValue,
            HasJointObservation = joint > 0,
            IsDegenerate = statistics.IsDegenerate,
            HasSmallExpectedCounts = statistics.HasSmallExpectedCounts
        };
    }
}
