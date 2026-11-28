using System;
using WordZ.Core.Analysis;

namespace WordZ.Core.Statistics;

/// <summary>Expected frequencies in the same row-major order as the observed 2×2 table.</summary>
public sealed record ExpectedFrequencies(double A, double B, double C, double D);

/// <summary>
/// Pearson's chi-square and four-term likelihood-ratio tests of independence, with one degree of freedom.
/// P-values are asymptotic, unadjusted for multiple comparisons. A degenerate table carries no inference:
/// its statistic is zero and p-value is one by convention; callers must inspect <see cref="IsDegenerate"/>.
/// </summary>
public sealed record ContingencyTableResult(
    double ChiSquare,
    double PValue,
    ExpectedFrequencies Expected,
    double LogLikelihood,
    double LogLikelihoodPValue,
    bool IsDegenerate,
    bool HasSmallExpectedCounts,
    bool YatesApplied)
{
    public double ExpectedA => Expected.A;
    public double ExpectedB => Expected.B;
    public double ExpectedC => Expected.C;
    public double ExpectedD => Expected.D;
    public int DegreesOfFreedom => IsDegenerate ? 0 : 1;
    public double MinimumExpected => Math.Min(Math.Min(Expected.A, Expected.B), Math.Min(Expected.C, Expected.D));
}

/// <summary>Validated statistics for the row-major table [[a,b],[c,d]].</summary>
/// <remarks>
/// Formula reference: AntConc 4.4.2 help, Statistics, pp. 41–42 (July 20, 2026):
/// https://www.laurenceanthony.net/software/antconc/releases/AntConc442/docs/help.pdf .
/// Expected cell = row total × column total / grand total. Pearson statistic = sum((O−E)²/E).
/// Four-term log likelihood = 2 × sum(O × ln(O/E)), using the limiting value zero when O=0.
/// The small-count flag means at least one expected cell is below 5; it does not turn an asymptotic
/// p-value into an exact test. Yates correction is capped at |O−E|, so it cannot cross the expectation
/// or increase the statistic. This cap follows SciPy's documented implementation rather than applying
/// the uncapped printed expression when |O−E| is below 0.5:
/// https://github.com/scipy/scipy/blob/main/scipy/stats/contingency.py .
/// </remarks>
public static class ContingencyTable
{
    /// <summary>
    /// Computes Pearson chi-square, its upper-tail p-value, expected frequencies, and four-term G².
    /// <paramref name="yates"/> changes Pearson chi-square only, never the likelihood-ratio statistic.
    /// Zero totals or zero margins return a flagged degenerate result instead of dividing by zero.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A cell is negative/nonfinite or the total overflows.</exception>
    public static ContingencyTableResult Analyze(double a, double b, double c, double d, bool yates = false)
        => Analyze(a, b, c, d, yates, AnalysisBackend.Auto);

    public static ContingencyTableResult Analyze(double a, double b, double c, double d, bool yates, AnalysisBackend backend)
    {
        ValidateCell(a, nameof(a));
        ValidateCell(b, nameof(b));
        ValidateCell(c, nameof(c));
        ValidateCell(d, nameof(d));
        if (NativeAnalysisEngine.ShouldUse(backend)) return NativeStatistics.AnalyzeTable(a, b, c, d, yates);

        var row1 = a + b;
        var row2 = c + d;
        var column1 = a + c;
        var column2 = b + d;
        var total = row1 + row2;
        if (!double.IsFinite(total))
            throw new ArgumentOutOfRangeException(nameof(a), "The grand total must be finite.");

        // Divide before multiplying to avoid overflowing intermediate row × column products.
        var expected = total == 0
            ? new ExpectedFrequencies(0, 0, 0, 0)
            : new ExpectedFrequencies(
                row1 / total * column1,
                row1 / total * column2,
                row2 / total * column1,
                row2 / total * column2);

        var small = expected.A < 5 || expected.B < 5 || expected.C < 5 || expected.D < 5;
        var degenerate = row1 == 0 || row2 == 0 || column1 == 0 || column2 == 0;
        if (degenerate)
            return new ContingencyTableResult(0, 1, expected, 0, 1, true, small, false);

        // Extremely disparate fractional inputs can underflow an expected value. Do not silently
        // label such an unrepresentable table as valid. Ordinary integer corpus counts cannot do so.
        if (expected.A == 0 || expected.B == 0 || expected.C == 0 || expected.D == 0)
            throw new ArgumentOutOfRangeException(nameof(a), "An expected frequency is below floating-point range.");

        var chiSquare = PearsonTerm(a, expected.A, yates)
                      + PearsonTerm(b, expected.B, yates)
                      + PearsonTerm(c, expected.C, yates)
                      + PearsonTerm(d, expected.D, yates);

        // The deviance form subtracts O−E within each cell. These terms sum to zero over the
        // table, so the expression is algebraically identical to G², with less cancellation near H0.
        var likelihood = 2 * (StatisticsMath.DevianceTerm(a, expected.A)
                            + StatisticsMath.DevianceTerm(b, expected.B)
                            + StatisticsMath.DevianceTerm(c, expected.C)
                            + StatisticsMath.DevianceTerm(d, expected.D));
        likelihood = Math.Max(0, likelihood);

        return new ContingencyTableResult(
            chiSquare,
            StatisticsMath.ChiSquareOneDegreeSurvival(chiSquare),
            expected,
            likelihood,
            StatisticsMath.ChiSquareOneDegreeSurvival(likelihood),
            false,
            small,
            yates);
    }

    private static double PearsonTerm(double observed, double expected, bool yates)
    {
        var delta = Math.Abs(observed - expected);
        if (yates)
            delta = Math.Max(0, delta - 0.5);
        return delta / expected * delta;
    }

    private static void ValidateCell(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0)
            throw new ArgumentOutOfRangeException(name, value, "Frequencies must be finite and nonnegative.");
    }
}
