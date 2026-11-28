using System.Runtime.InteropServices;
using WordZ.Core.Analysis;

namespace WordZ.Core.Statistics;

public static partial class KeywordComparison
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct RankRow(int Start, int Length, double Likelihood, double Effect, double P, int Direction);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Selection(double P, double Effect, double Absolute, int Direction, int Bonferroni, int EffectTop, int Top);
    private static unsafe class RankApi
    {
        internal static readonly delegate* unmanaged[Cdecl]<RankRow*, int, char*, int, Selection*, int*, int*, delegate* unmanaged[Cdecl]<nint, int>, nint, int> Select =
            (delegate* unmanaged[Cdecl]<RankRow*, int, char*, int, Selection*, int*, int*, delegate* unmanaged[Cdecl]<nint, int>, nint, int>)NativeAnalysisEngine.Export("fca_keyword_selection");
    }

    private static unsafe KeywordComparisonResult? SelectNative(List<KeywordComparisonRow> candidates,
        KeywordComparisonOptions options, CancellationToken ct)
    {
        long characters = candidates.Sum(row => (long)row.Item.Length);
        if (characters > Array.MaxLength) return null;
        var rows = new RankRow[candidates.Count];
        var names = new char[(int)characters];
        int offset = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            var row = candidates[i];
            row.Item.CopyTo(0, names, offset, row.Item.Length);
            int direction = row.Direction switch { CorpusDirection.Target => 1, CorpusDirection.Reference => 2, _ => 0 };
            rows[i] = new(offset, row.Item.Length, row.Likelihood ?? double.NaN, row.Effect ?? double.NaN, row.RawPValue ?? double.NaN, direction);
            offset += row.Item.Length;
        }
        var selection = new Selection(options.MaximumPValue ?? double.NaN, options.MinimumEffect ?? double.NaN, options.MinimumAbsoluteEffect ?? double.NaN,
            (int)options.Direction, options.Bonferroni ? 1 : 0, options.EffectTopCount ?? -1, options.TopCount ?? -1);
        var order = new int[rows.Length];
        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        int tested = 0, count;
        try
        {
            fixed (RankRow* r = rows)
            fixed (char* n = names)
            fixed (int* o = order)
                count = RankApi.Select(r, rows.Length, n, names.Length, &selection, o, &tested,
                    handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle));
            if (count == -1) throw new OperationCanceledException(ct);
            if ((uint)count > (uint)rows.Length) throw new InvalidDataException("Invalid native keyword ranking.");
        }
        finally { if (handle.IsAllocated) handle.Free(); }
        var selected = new KeywordComparisonRow[count];
        for (int i = 0; i < count; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            var row = candidates[order[i]];
            selected[i] = row with { AdjustedPValue = row.RawPValue is { } p ? options.Bonferroni ? Math.Min(1, p * tested) : p : null };
        }
        return new(selected, tested, options) { CandidateItemCount = rows.Length };
    }
}
