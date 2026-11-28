using System.Runtime.InteropServices;
using WordZ.Core.Analysis;

namespace WordZ.Core.Statistics;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct StatisticSample(long A, long Target, long C, long Reference);

internal static unsafe class NativeStatistics
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Table
    {
        public double A, B, C, D, Chi, ChiP, Likelihood, LikelihoodP;
        public int Degenerate, Small;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Metric
    {
        public double Score, P, Effect;
        public int Small, Corrected;
        internal ResearchStatisticResult ToResult() => new(
            double.IsNaN(Score) ? null : Score, double.IsNaN(P) ? null : P,
            double.IsNaN(Effect) ? null : Effect, double.IsNaN(Score), Small != 0, Corrected != 0);
    }

    private static class Api
    {
        internal static readonly delegate* unmanaged[Cdecl]<double,double,double,double,byte,Table*,int> TableFn =
            (delegate* unmanaged[Cdecl]<double,double,double,double,byte,Table*,int>)NativeAnalysisEngine.Export("fca_statistics_table");
        internal static readonly delegate* unmanaged[Cdecl]<StatisticSample*,Metric*,nuint,uint,uint,int> BatchFn =
            (delegate* unmanaged[Cdecl]<StatisticSample*,Metric*,nuint,uint,uint,int>)NativeAnalysisEngine.Export("fca_statistics_batch");
    }

    internal static ContingencyTableResult AnalyzeTable(double a, double b, double c, double d, bool yates)
    {
        Table result;
        var status = Api.TableFn(a, b, c, d, yates ? (byte)1 : (byte)0, &result);
        if (status == 2) throw new ArgumentOutOfRangeException(nameof(a), "Grand total or expected frequencies are outside the representable range.");
        if (status != 0) throw new ArithmeticException("The chi-square survival calculation failed to converge.");
        return new(result.Chi, result.ChiP, new(result.A, result.B, result.C, result.D), result.Likelihood,
            result.LikelihoodP, result.Degenerate != 0, result.Small != 0, result.Degenerate == 0 && yates);
    }

    internal static ResearchStatisticResult AnalyzeOne(StatisticSample sample, LikelihoodMeasure likelihood, EffectMeasure effect)
    {
        Metric result;
        var status = Api.BatchFn(&sample, &result, 1, (uint)likelihood, (uint)effect);
        if (status != 0) throw new ArithmeticException("The research statistic could not be calculated.");
        return result.ToResult();
    }

    // Bound native work between cancellation checks and reuse the same scratch for every chunk.
    internal static ResearchStatisticResult[] AnalyzeBatch(StatisticSample[] samples, LikelihoodMeasure likelihood,
        EffectMeasure effect, AnalysisBackend backend, CancellationToken ct)
    {
        var results = new ResearchStatisticResult[samples.Length];
        if (!NativeAnalysisEngine.ShouldUse(backend))
        {
            for (var i = 0; i < samples.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var s = samples[i];
                results[i] = ResearchStatistics.Analyze(s.A, s.Target, s.C, s.Reference, likelihood, effect, AnalysisBackend.Managed);
            }
            return results;
        }
        const int capacity = 128;
        Metric* output = stackalloc Metric[capacity];
        fixed (StatisticSample* input = samples)
        for (var offset = 0; offset < samples.Length;)
        {
            ct.ThrowIfCancellationRequested();
            var count = Math.Min(capacity, samples.Length - offset);
            var status = Api.BatchFn(input + offset, output, (nuint)count, (uint)likelihood, (uint)effect);
            if (status != 0) throw new ArithmeticException("The research statistic could not be calculated.");
            for (var i = 0; i < count; i++) results[offset+i] = output[i].ToResult();
            offset += count;
        }
        return results;
    }
}
