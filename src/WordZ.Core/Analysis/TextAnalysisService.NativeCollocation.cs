using System.Runtime.InteropServices;

namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    // This layout is shared with native/src/collocation.rs. Each document uses
    // local word IDs, allowing independent encoding and counting on each worker.
    [StructLayout(LayoutKind.Sequential)]
    private struct CollocationWordCounts
    {
        internal long Corpus, Unique, Windows, Sentences, Left, Right, Documents;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CollocationHit(int start, int length)
    {
        internal readonly int Start = start;
        internal readonly int Length = length;
    }

    private sealed record NativeCollocationDocument(string[] Words, CollocationWordCounts[] Counts, int Tokens, int Hits, long NodeTokens);

    private static class CollocationExports
    {
        internal static readonly nint Count = NativeAnalysisEngine.Export("fca_count_collocation");
        internal static readonly nint Merge = NativeAnalysisEngine.Export("fca_merge_collocation");
    }

    private ResearchCollocationResult NativeCollocates(IReadOnlyList<TextDocument> docs, SearchOptions search,
        int leftWindow, int rightWindow, TokenizationOptions options, Func<string, bool> include, bool research,
        CancellationToken cancellationToken)
    {
        NativeCollocationDocument Count(TextDocument doc) =>
            NativeDocumentCollocates(doc, search, leftWindow, rightWindow, options, research, cancellationToken);

        if (docs.Count == 1)
        {
            // One document already has the final vocabulary and aggregate.
            // Keep the worker scope and energy policy from the ordinary scheduler.
            var doc = MapDocumentsOrdered(docs, Count, cancellationToken).Single();
            return FormatNativeCollocates(doc.Words, doc.Counts, doc.Tokens, doc.Hits, doc.NodeTokens, 1, include, cancellationToken);
        }

        long tokenCount = 0, hitCount = 0, nodeTokens = 0;
        var vocabulary = new Dictionary<string, uint>(StringComparer.Ordinal);
        var words = new List<string>();
        var counts = new List<CollocationWordCounts>();
        foreach (var doc in MapDocumentsOrdered(docs, Count, cancellationToken))
        {
            tokenCount += doc.Tokens;
            hitCount += doc.Hits;
            nodeTokens += doc.NodeTokens;
            var globalIds = GC.AllocateUninitializedArray<uint>(doc.Words.Length);
            for (int i = 0; i < globalIds.Length; i++)
            {
                if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                var word = doc.Words[i];
                ref var id = ref CollectionsMarshal.GetValueRefOrAddDefault(vocabulary, word, out bool exists);
                if (!exists)
                {
                    id = (uint)words.Count;
                    words.Add(word);
                    counts.Add(default);
                }
                globalIds[i] = id;
            }
            MergeNativeCollocation(doc.Counts, globalIds, CollectionsMarshal.AsSpan(counts), cancellationToken);
        }
        return FormatNativeCollocates(words, CollectionsMarshal.AsSpan(counts), tokenCount, hitCount, nodeTokens,
            docs.Count, include, cancellationToken);
    }

    private static ResearchCollocationResult FormatNativeCollocates(IReadOnlyList<string> words, ReadOnlySpan<CollocationWordCounts> counts,
        long tokenCount, long hits, long nodeTokens, int docCount, Func<string, bool> include, CancellationToken cancellationToken)
    {
        long raw = 0, unique = 0;
        var candidates = new List<ResearchCollocateCandidate>();
        for (var i = 0; i < counts.Length; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            ref readonly var row = ref counts[i];
            if (row.Unique == 0) continue;
            var frequency = row.Left + row.Right;
            raw += frequency;
            unique += row.Unique;
            if (!include(words[i])) continue;
            candidates.Add(new(words[i], frequency, row.Left, row.Right, checked((int)row.Documents), row.Corpus,
                row.Windows, row.Windows / (double)hits, row.Unique, row.Sentences));
        }
        return new(candidates.OrderByDescending(row => row.Frequency).ThenBy(row => row.Word, StringComparer.Ordinal).ToArray(),
            hits, tokenCount, nodeTokens, unique, raw, docCount);
    }

    private unsafe NativeCollocationDocument NativeDocumentCollocates(TextDocument document, SearchOptions search,
        int left, int right, TokenizationOptions options, bool research, CancellationToken ct)
    {
        var tokens = Tokenize(document, options, ct);
        var matches = SearchCore(document, tokens, search, options, ct);
        var buffer = NativeTokenBuffer.Encode(tokens, ct);
        var hits = GC.AllocateUninitializedArray<CollocationHit>(matches.Count);
        for (var i = 0; i < hits.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            hits[i] = new(matches[i].TokenIndex, matches[i].TokenLength);
        }
        var counts = new CollocationWordCounts[buffer.Words.Length];
        var count = (delegate* unmanaged[Cdecl]<uint*, int*, uint, CollocationHit*, uint, CollocationWordCounts*, uint,
            uint, uint, byte, byte, long*, delegate* unmanaged[Cdecl]<nint, int>, nint, int>)CollocationExports.Count;
        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        long nodeTokens = 0;
        try
        {
            fixed (uint* ids = buffer.Ids)
            fixed (int* sentences = buffer.Sentences)
            fixed (CollocationHit* spans = hits)
            fixed (CollocationWordCounts* rows = counts)
            {
                var status = count(ids, sentences, (uint)tokens.Count, spans, (uint)hits.Length, rows, (uint)counts.Length,
                    (uint)left, (uint)right, options.RespectSentenceBoundaries ? (byte)1 : (byte)0, research ? (byte)1 : (byte)0,
                    &nodeTokens, handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle));
                CheckNativeCollocation(status, ct);
            }
        }
        finally { if (handle.IsAllocated) handle.Free(); }
        return new(buffer.Words, counts, tokens.Count, matches.Count, nodeTokens);
    }

    private static unsafe void MergeNativeCollocation(CollocationWordCounts[] local, uint[] ids,
        Span<CollocationWordCounts> totals, CancellationToken ct)
    {
        var merge = (delegate* unmanaged[Cdecl]<CollocationWordCounts*, uint*, uint, CollocationWordCounts*, uint,
            delegate* unmanaged[Cdecl]<nint, int>, nint, int>)CollocationExports.Merge;
        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        try
        {
            fixed (CollocationWordCounts* src = local)
            fixed (uint* map = ids)
            fixed (CollocationWordCounts* dst = totals)
                CheckNativeCollocation(merge(src, map, (uint)local.Length, dst, (uint)totals.Length,
                    handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle)), ct);
        }
        finally { if (handle.IsAllocated) handle.Free(); }
    }

    private static void CheckNativeCollocation(int status, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (status == 1) throw new OperationCanceledException(ct);
        if (status != 0) throw new InvalidOperationException($"The Rust collocation counter failed (status {status}).");
    }
}
