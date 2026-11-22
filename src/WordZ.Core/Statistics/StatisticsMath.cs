using System;

namespace WordZ.Core.Statistics;

internal static class StatisticsMath
{
    private const double LogSqrtPi = 0.57236494292470008707171367567653;
    private const double Epsilon = 2e-15;
    private const double Tiny = 1e-300;

    /// <summary>
    /// Survival probability Q(1/2, statistic/2), evaluated directly in the upper tail to avoid
    /// cancellation from 1−CDF. Uses the convergent lower-gamma series or upper-gamma continued
    /// fraction, depending on the argument. The probability identity is documented by NIST:
    /// https://www.itl.nist.gov/div898/handbook/eda/section3/eda3666.htm and https://dlmf.nist.gov/8.2 .
    /// </summary>
    internal static double ChiSquareOneDegreeSurvival(double statistic)
    {
        if (statistic == 0)
            return 1;
        if (double.IsPositiveInfinity(statistic))
            return 0;
        if (double.IsNaN(statistic) || statistic < 0)
            throw new ArgumentOutOfRangeException(nameof(statistic));

        var x = statistic / 2;
        if (x == 0)
            return 1;
        var scale = Math.Exp(0.5 * Math.Log(x) - x - LogSqrtPi);
        if (scale == 0)
            return 0;

        if (x < 1.5)
        {
            var term = 2.0;
            var sum = term;
            var denominator = 0.5;
            for (var iteration = 1; iteration <= 10000; iteration++)
            {
                denominator += 1;
                term *= x / denominator;
                sum += term;
                if (Math.Abs(term) <= Math.Abs(sum) * Epsilon)
                    return Math.Clamp(1 - scale * sum, 0, 1);
            }
        }
        else
        {
            var b = x + 0.5;
            var c = 1 / Tiny;
            var d = 1 / b;
            var fraction = d;
            for (var iteration = 1; iteration <= 10000; iteration++)
            {
                var coefficient = -iteration * (iteration - 0.5);
                b += 2;
                d = coefficient * d + b;
                if (Math.Abs(d) < Tiny)
                    d = Math.CopySign(Tiny, d);
                c = b + coefficient / c;
                if (Math.Abs(c) < Tiny)
                    c = Math.CopySign(Tiny, c);
                d = 1 / d;
                var change = d * c;
                fraction *= change;
                if (Math.Abs(change - 1) <= Epsilon)
                    return Math.Clamp(scale * fraction, 0, 1);
            }
        }

        throw new ArithmeticException("The chi-square survival calculation failed to converge.");
    }

    /// <summary>O×ln(O/E)−(O−E), including its O=0 limit, without near-equality cancellation.</summary>
    internal static double DevianceTerm(double observed, double expected)
    {
        if (observed == 0)
            return expected;

        var relativeDifference = (observed - expected) / expected;
        if (Math.Abs(relativeDifference) <= 0.5)
        {
            // (1+x)ln(1+x)−x = x²/2−x³/6+x⁴/12−x⁵/20+…
            var power = relativeDifference * relativeDifference;
            var sum = power / 2;
            for (var degree = 3; degree <= 100; degree++)
            {
                power *= -relativeDifference;
                var term = power / (degree * (degree - 1));
                sum += term;
                if (Math.Abs(term) <= Math.Abs(sum) * Epsilon)
                    break;
            }
            return expected * sum;
        }

        var ratio = observed / expected;
        var logRatio = ratio > 0 && double.IsFinite(ratio)
            ? Math.Log(ratio)
            : Math.Log(observed) - Math.Log(expected);
        return Math.Max(0, observed * logRatio - (observed - expected));
    }
}
