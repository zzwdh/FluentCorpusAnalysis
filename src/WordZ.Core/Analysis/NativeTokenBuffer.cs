using System.Collections.ObjectModel;
using System.Runtime.InteropServices;

namespace WordZ.Core.Analysis;

/// <summary>Per-document IDs preserve ordinal normalized identities. All arrays are read-only after construction.</summary>
internal sealed record NativeTokenBuffer(uint[] Ids, int[] Sentences, string[] Words)
{
    // Frequencies and word identities are intrinsic to this immutable token snapshot.
    // An empty order means IDs already follow descending count, then ordinal word.
    private int[]? _frequencyOrder;

    internal int[] GetFrequencyOrder(Comparison<int> compare, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _frequencyOrder) is { } cached) return cached;
        int[] order = [];
        for (var i = 1; i < Words.Length; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (compare(i - 1, i) <= 0) continue;
            order = new int[Words.Length];
            for (var j = 0; j < order.Length; j++) order[j] = j;
            Array.Sort(order, compare);
            break;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Interlocked.CompareExchange(ref _frequencyOrder, order, null) ?? order;
    }

    internal static NativeTokenBuffer Encode(IReadOnlyList<AnalysisToken> tokens, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return tokens is OwnedTokenSnapshot snapshot
            ? snapshot.Encode(cancellationToken)
            : Build(tokens, cancellationToken);
    }

    internal static NativeTokenBuffer Build(IReadOnlyList<AnalysisToken> tokens, CancellationToken cancellationToken)
    {
        var vocabulary = new Dictionary<string, uint>(StringComparer.Ordinal);
        var ids = GC.AllocateUninitializedArray<uint>(tokens.Count);
        var sentences = GC.AllocateUninitializedArray<int>(tokens.Count);
        for (var i = 0; i < ids.Length; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var token = tokens[i];
            ref var id = ref CollectionsMarshal.GetValueRefOrAddDefault(vocabulary, token.Normalized, out var exists);
            if (!exists) id = (uint)(vocabulary.Count - 1);
            ids[i] = id;
            sentences[i] = token.SentenceIndex;
        }
        var words = new string[vocabulary.Count];
        foreach (var (word, id) in vocabulary)
        {
            if ((id & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            words[id] = word;
        }
        return new(ids, sentences, words);
    }
}

// The index owns the backing list. Arbitrary read-only wrappers may wrap mutable
// caller collections, so only this snapshot can retain a reusable encoding.
internal sealed class OwnedTokenSnapshot(IList<AnalysisToken> ownedTokens) : ReadOnlyCollection<AnalysisToken>(ownedTokens)
{
    private NativeTokenBuffer? _encoding;

    internal NativeTokenBuffer Encode(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _encoding) is { } cached) return cached;
        var encoding = NativeTokenBuffer.Build(this, cancellationToken);
        return Interlocked.CompareExchange(ref _encoding, encoding, null) ?? encoding;
    }
}
