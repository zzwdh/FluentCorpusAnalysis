using System.Collections.Immutable;
using WordZ.Core.Analysis;
using System.Runtime.InteropServices;

namespace WordZ.Core.Statistics;

public enum PlotCoordinateBasis { Tokens, Characters }

/// <summary>Half-open source and token intervals. NormalizedFrequency is per declared token scale.</summary>
public sealed record ResearchPlotBin(
    int Index, int StartToken, int TokenCount, int StartCharacter, int EndCharacter,
    long Frequency, double? NormalizedFrequency);

/// <summary>
/// Range is the occupied-bin fraction (0–1). SD is population standard deviation of bin counts.
/// NormSD is SD/mean (coefficient of variation), not SD divided by document length.
/// D = 1 − (SD/mean)/sqrt(binCount−1). No-hit CV/D and single-bin D are undefined (null).
/// </summary>
public sealed record ResearchPlotStatistics(
    string DocumentId,
    string DocumentName,
    int TokenCount,
    long Frequency,
    double? NormalizedFrequency,
    IReadOnlyList<ResearchPlotBin> Bins,
    int OccupiedBins,
    double Range,
    double StandardDeviation,
    double? NormalizedStandardDeviation,
    double? JuillandsD,
    int RequestedBinCount)
{
    public int BinCount => Bins.Count;
    public PlotCoordinateBasis CoordinateBasis { get; init; }
    public double NormalizationBase { get; init; }
}

/// <summary>
/// Per-document hit dispersion in equal token-position bins. A hit belongs to the bin of its start;
/// identical source spans count once, overlapping distinct spans remain distinct hits. Whitespace hits
/// map to the next token (or the last token at EOF). A document with no tokens uses character positions
/// and has no token-normalized frequency. Bins are capped to the number of coordinate units to avoid
/// treating artificial empty bins as observed dispersion. RequestedBinCount records the original choice.
/// AntConc 4.4.2 documents these measures but does not specify bin boundary/empty-bin conventions;
/// these explicit conventions are not a claim of executable parity.
/// </summary>
public static class ResearchPlot
{
    public static ResearchPlotStatistics Analyze(
        TextDocument document,
        IReadOnlyList<AnalysisToken> tokens,
        IReadOnlyList<TextMatch> matches,
        int binCount = 10,
        double normalizationBase = 10_000,
        CancellationToken cancellationToken = default)
        => Analyze(document, tokens, matches, binCount, normalizationBase, cancellationToken, AnalysisBackend.Auto);

    public static ResearchPlotStatistics Analyze(TextDocument document, IReadOnlyList<AnalysisToken> tokens, IReadOnlyList<TextMatch> matches,
        int binCount, double normalizationBase, CancellationToken cancellationToken, AnalysisBackend backend)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(document.Text);
        ArgumentNullException.ThrowIfNull(tokens);
        cancellationToken.ThrowIfCancellationRequested();
        var starts = new int[tokens.Count];
        var ends = new int[tokens.Count];
        var previousEnd = 0;
        for (var index = 0; index < tokens.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var token = tokens[index];
            if (token is null || token.Start < previousEnd || token.Length <= 0
                || token.Start > document.Text.Length - token.Length)
                throw new ArgumentException("Tokens must be ordered, nonoverlapping source spans.", nameof(tokens));
            previousEnd = token.End;
            starts[index] = token.Start;
            ends[index] = token.End;
        }
        return AnalyzeTokenStarts(document, starts, matches, binCount, normalizationBase, cancellationToken, ends, backend);
    }

    /// <summary>
    /// Reuses compact cached source coordinates without allocating token objects or resegmenting text.
    /// Supply tokenEnds to preserve whitespace-to-next-token mapping. Without ends, the intervals
    /// extend to the next start and a whitespace hit belongs to the preceding token.
    /// </summary>
    public static ResearchPlotStatistics AnalyzeTokenStarts(
        TextDocument document,
        IReadOnlyList<int> tokenStarts,
        IReadOnlyList<TextMatch> matches,
        int binCount = 10,
        double normalizationBase = 10_000,
        CancellationToken cancellationToken = default,
        IReadOnlyList<int>? tokenEnds = null)
        => AnalyzeTokenStarts(document, tokenStarts, matches, binCount, normalizationBase, cancellationToken, tokenEnds, AnalysisBackend.Auto);

    public static ResearchPlotStatistics AnalyzeTokenStarts(TextDocument document, IReadOnlyList<int> tokenStarts,
        IReadOnlyList<TextMatch> matches, int binCount, double normalizationBase, CancellationToken cancellationToken,
        IReadOnlyList<int>? tokenEnds, AnalysisBackend backend)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(document.Text);
        ArgumentNullException.ThrowIfNull(tokenStarts);
        ArgumentNullException.ThrowIfNull(matches);
        cancellationToken.ThrowIfCancellationRequested();
        if (binCount < 1 || binCount > 1_000_000)
            throw new ArgumentOutOfRangeException(nameof(binCount), "Bin count must be between 1 and 1,000,000.");
        if (!double.IsFinite(normalizationBase) || normalizationBase <= 0)
            throw new ArgumentOutOfRangeException(nameof(normalizationBase));
        if (tokenEnds is not null && tokenEnds.Count != tokenStarts.Count)
            throw new ArgumentException("Token start/end counts must match.", nameof(tokenEnds));
        for (var index = 0; index < tokenStarts.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = tokenStarts[index];
            if (start < 0 || start >= document.Text.Length || (index > 0 && tokenStarts[index - 1] >= start))
                throw new ArgumentException("Token starts must be strictly ordered source offsets.", nameof(tokenStarts));
            if (tokenEnds is not null && (tokenEnds[index] <= start || tokenEnds[index] > document.Text.Length
                || (index > 0 && tokenEnds[index - 1] > start)))
                throw new ArgumentException("Token ends must define positive, nonoverlapping source spans.", nameof(tokenEnds));
        }
        var tokenCoordinates = tokenStarts.Count > 0;
        var coordinateCount = tokenCoordinates ? tokenStarts.Count : document.Text.Length;
        var actualBinCount = Math.Min(binCount, Math.Max(1, coordinateCount));
        var frequencies = new long[actualBinCount];
        var native = NativeAnalysisEngine.ShouldUse(backend);
        var spans = native ? new SourceSpan[matches.Count] : null;
        var seen = native ? null : new HashSet<(int, int)>();
        bool sorted = true;
        for (var i = 0; i < matches.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var match = matches[i];
            if (match is null || match.DocumentId != document.Id || match.Start < 0 || match.Length <= 0
                || match.Start > document.Text.Length - match.Length)
                throw new ArgumentException("Matches must be positive source spans in the selected document.", nameof(matches));
            if (spans is not null)
            {
                spans[i] = new(match.Start, match.Length);
                if (i > 0 && (match.Start < spans[i-1].Start || (match.Start == spans[i-1].Start && match.Length < spans[i-1].Length))) sorted = false;
                continue;
            }
            if (!seen!.Add((match.Start, match.Length)))
                continue;
            var coordinate = tokenCoordinates ? FindTokenAtOrAfter(tokenStarts, tokenEnds, match.Start) : match.Start;
            var index = (int)((long)coordinate * actualBinCount / coordinateCount);
            frequencies[Math.Min(index, actualBinCount - 1)]++;
        }
        PlotSummary summary;
        if (spans is not null)
        {
            var positions = tokenEnds ?? tokenStarts;
            var buffer = positions is ImmutableArray<int> immutable ? ImmutableCollectionsMarshal.AsArray(immutable)! : positions as int[] ?? positions.ToArray();
            summary = PlotApi.Calculate(buffer, tokenEnds is not null, coordinateCount,
                spans, sorted, frequencies, cancellationToken);
        }
        else
        {
            var total = seen!.Count;
            var meanCount = (double)total / actualBinCount;
            var sd = Math.Sqrt(frequencies.Sum(value => Math.Pow(value - meanCount, 2)) / actualBinCount);
            summary = new(total, frequencies.Count(value => value > 0), sd);
        }
        var bins = new ResearchPlotBin[actualBinCount];
        for (var index = 0; index < actualBinCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = CeilingDivide((long)index * coordinateCount, actualBinCount);
            var end = CeilingDivide((long)(index + 1) * coordinateCount, actualBinCount);
            var tokenCount = tokenCoordinates ? end - start : 0;
            var startCharacter = tokenCoordinates ? index == 0 ? 0 : tokenStarts[start] : start;
            var endCharacter = tokenCoordinates ? index == actualBinCount - 1 ? document.Text.Length : tokenStarts[end] : end;
            bins[index] = new ResearchPlotBin(index, tokenCoordinates ? start : 0, tokenCount,
                startCharacter, endCharacter, frequencies[index],
                tokenCount > 0 ? (double)frequencies[index] / tokenCount * normalizationBase : null);
        }
        var (frequency, occupied, standardDeviation) = summary;
        var mean = (double)frequency / actualBinCount;
        double? coefficient = frequency > 0 ? standardDeviation / mean : null;
        double? d = coefficient.HasValue && actualBinCount > 1
            ? Math.Clamp(1 - coefficient.Value / Math.Sqrt(actualBinCount - 1), 0, 1) : null;
        return new ResearchPlotStatistics(document.Id, document.Name, tokenStarts.Count, frequency,
            tokenStarts.Count > 0 ? (double)frequency / tokenStarts.Count * normalizationBase : null,
            bins, occupied, (double)occupied / actualBinCount, standardDeviation, coefficient, d, binCount)
        {
            CoordinateBasis = tokenCoordinates ? PlotCoordinateBasis.Tokens : PlotCoordinateBasis.Characters,
            NormalizationBase = normalizationBase
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SourceSpan(int Start, int Length);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PlotSummary(int Frequency, int Occupied, double StandardDeviation);

    private static unsafe class PlotApi
    {
        private static readonly delegate* unmanaged[Cdecl]<int*, nuint, byte, int, SourceSpan*, nuint, byte, long*, nuint, PlotSummary*,
            delegate* unmanaged[Cdecl]<nint, int>, nint, int> Count =
            (delegate* unmanaged[Cdecl]<int*, nuint, byte, int, SourceSpan*, nuint, byte, long*, nuint, PlotSummary*,
            delegate* unmanaged[Cdecl]<nint, int>, nint, int>)NativeAnalysisEngine.Export("fca_plot_bins");

        internal static PlotSummary Calculate(int[] positions, bool useEnds, int coordinateCount, SourceSpan[] spans,
            bool sorted, long[] frequencies, CancellationToken cancellationToken)
        {
            var handle = cancellationToken.CanBeCanceled ? GCHandle.Alloc(cancellationToken) : default;
            try
            {
                fixed (int* tokens = positions)
                fixed (SourceSpan* hits = spans)
                fixed (long* bins = frequencies)
                {
                    PlotSummary result;
                    var status = Count(tokens, (nuint)positions.Length, useEnds ? (byte)1 : (byte)0, coordinateCount,
                        hits, (nuint)spans.Length, sorted ? (byte)1 : (byte)0, bins, (nuint)frequencies.Length, &result,
                        handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle));
                    if (status == 1) throw new OperationCanceledException(cancellationToken);
                    if (status != 0) throw new InvalidOperationException($"The Rust plot calculation failed (status {status}).");
                    return result;
                }
            }
            finally { if (handle.IsAllocated) handle.Free(); }
        }
    }

    private static int CeilingDivide(long numerator, int denominator) => (int)((numerator + denominator - 1) / denominator);

    private static int FindTokenAtOrAfter(IReadOnlyList<int> starts, IReadOnlyList<int>? ends, int start)
    {
        var low = 0;
        var high = starts.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            // With ends, find the first token whose end is after the hit start. Otherwise find
            // the first start strictly after the hit, then use the preceding token interval.
            if (ends is not null ? ends[middle] <= start : starts[middle] <= start)
                low = middle + 1;
            else
                high = middle;
        }
        return ends is not null ? Math.Min(low, starts.Count - 1) : Math.Clamp(low - 1, 0, starts.Count - 1);
    }
}
