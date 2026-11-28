using System.Runtime.InteropServices;
using System.Text;

namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeProfileWord
    {
        public int Frequency, SentenceRange, LastSentence;
        public uint LastSegment;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeProfileSummary
    {
        public int Sentences, Segments, SegmentTypeSum;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SourceWord { public int Start, Length; public NativeProfileWord Counts; }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct SourceProfile
    {
        public SourceWord* Words;
        public nuint Types;
        public int Tokens;
        public NativeProfileSummary Summary;
    }

    private static unsafe class NativeProfileApi
    {
        internal static readonly delegate* unmanaged[Cdecl]<uint*, int*, nuint, NativeProfileWord*, nuint, uint, NativeProfileSummary*,
            delegate* unmanaged[Cdecl]<nint, int>, nint, int> Count =
            (delegate* unmanaged[Cdecl]<uint*, int*, nuint, NativeProfileWord*, nuint, uint, NativeProfileSummary*,
                delegate* unmanaged[Cdecl]<nint, int>, nint, int>)NativeAnalysisEngine.Export("fca_profile_document");
        internal static readonly delegate* unmanaged[Cdecl]<char*, int, byte, uint, byte, delegate* unmanaged[Cdecl]<nint, int>, nint, SourceProfile*, int> Source =
            (delegate* unmanaged[Cdecl]<char*, int, byte, uint, byte, delegate* unmanaged[Cdecl]<nint, int>, nint, SourceProfile*, int>)
            NativeAnalysisEngine.Export("fca_profile_ascii_source");
        internal static readonly delegate* unmanaged[Cdecl]<SourceProfile*, void> FreeSource =
            (delegate* unmanaged[Cdecl]<SourceProfile*, void>)NativeAnalysisEngine.Export("fca_free_source_profile");
    }

    private sealed record NativeDocumentProfile(string[] Words, NativeProfileWord[] Counts, int Tokens,
        NativeProfileSummary Summary, int[]? Order)
    {
        public ProfileCounts AsCounts() => new(OrderedRows, Words.Length, Tokens, Summary.Sentences,
            Summary.Segments, Summary.SegmentTypeSum);

        private IEnumerable<ProfileEntry> OrderedRows(Func<string, bool> include)
        {
            if (Order is null)
            {
                var ranked = Enumerable.Range(0, Words.Length).Where(id => include(Words[id]))
                    .OrderByDescending(id => Counts[id].Frequency).ThenBy(id => Words[id], StringComparer.Ordinal);
                foreach (int id in ranked) yield return Entry(id);
            }
            else
            {
                for (int i = 0; i < Words.Length; i++)
                {
                    int id = Order.Length == 0 ? i : Order[i];
                    if (include(Words[id])) yield return Entry(id);
                }
            }
        }

        private ProfileEntry Entry(int id) => new(Words[id], Counts[id].Frequency, Counts[id].SentenceRange, 1);
    }

    private NativeDocumentProfile CountNativeDocument(TextDocument document, TokenizationOptions options,
        int segmentSize, bool sorted, CancellationToken cancellationToken)
    {
        // A narrow allowlist can discard almost the entire vocabulary before sorting.
        bool rankAll = sorted && options.AllowwordLists is not { Count: > 0 }
            && options.Stopwords is not { Count: > 0 } && options.StopwordLists is not { Count: > 0 };
        // The persistent token cache must see reads and writes, including on its cold path.
        if ((_tokenCache is null || !options.UsePersistentIndex) && document.Text.Length >= 1024
            && options.Grouping == LexicalGrouping.Surface && !options.LemmatizeEnglish && !options.ReadPosTags
            && options.HeadwordMap is null && string.IsNullOrWhiteSpace(options.TokenPattern) && Ascii.IsValid(document.Text))
            return CountAsciiSource(document.Text, options, segmentSize, rankAll, cancellationToken);

        var tokens = NativeTokenBuffer.Encode(Tokenize(document, options, cancellationToken), cancellationToken);
        var (counts, summary) = CountProfileIds(tokens.Ids, tokens.Sentences, tokens.Words.Length, segmentSize, cancellationToken);
        int Compare(int a, int b)
        {
            int byFrequency = counts[b].Frequency.CompareTo(counts[a].Frequency);
            return byFrequency != 0 ? byFrequency : string.CompareOrdinal(tokens.Words[a], tokens.Words[b]);
        }
        var order = rankAll ? tokens.GetFrequencyOrder(Compare, cancellationToken) : null;
        return new(tokens.Words, counts, tokens.Ids.Length, summary, order);
    }

    private static unsafe NativeDocumentProfile CountAsciiSource(string source, TokenizationOptions options, int segmentSize,
        bool sorted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var text = options.CaseSensitive || source.AsSpan().IndexOfAnyInRange('A', 'Z') < 0 ? source : source.ToLowerInvariant();
        SourceProfile profile = default;
        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        try
        {
            int status;
            fixed (char* chars = text)
                status = NativeProfileApi.Source(chars, text.Length, options.ExcludePunctuation ? (byte)0 : (byte)1,
                    (uint)segmentSize, sorted ? (byte)1 : (byte)0, handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null,
                    GCHandle.ToIntPtr(handle), &profile);
            if (status == 1) throw new OperationCanceledException(ct);
            if (status != 0) throw new InvalidOperationException($"The Rust source profile failed (status {status}).");
            var words = new string[checked((int)profile.Types)];
            var counts = new NativeProfileWord[words.Length];
            for (var i = 0; i < words.Length; i++)
            {
                if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
                var word = profile.Words[i];
                words[i] = text.Substring(word.Start, word.Length);
                counts[i] = word.Counts;
            }
            return new(words, counts, profile.Tokens, profile.Summary, sorted ? [] : null);
        }
        finally
        {
            NativeProfileApi.FreeSource(&profile);
            if (handle.IsAllocated) handle.Free();
        }
    }

    private static unsafe (NativeProfileWord[], NativeProfileSummary) CountProfileIds(uint[] tokenIds, int[]? sentenceIds,
        int types, int segmentSize, CancellationToken cancellationToken)
    {
        var counts = new NativeProfileWord[types];
        NativeProfileSummary summary = default;
        var handle = cancellationToken.CanBeCanceled ? GCHandle.Alloc(cancellationToken) : default;
        try
        {
            fixed (uint* ids = tokenIds)
            fixed (int* sentences = sentenceIds)
            fixed (NativeProfileWord* rows = counts)
            {
                var status = NativeProfileApi.Count(ids, sentences, (nuint)tokenIds.Length, rows, (nuint)counts.Length,
                    (uint)segmentSize, &summary, handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle));
                if (status == 1) throw new OperationCanceledException(cancellationToken);
                if (status != 0) throw new InvalidOperationException($"The Rust word profile failed (status {status}).");
            }
        }
        finally
        {
            if (handle.IsAllocated) handle.Free();
        }
        return (counts, summary);
    }

    private IReadOnlyList<LexicalMember> CountNativeLexicalMembers(TextDocument document, TokenizationOptions options,
        Func<string, bool> include, CancellationToken cancellationToken)
    {
        var tokens = Tokenize(document, options, cancellationToken);
        var lexemes = new Dictionary<(string Group, string Surface, string Headword, string? Pos), uint>();
        var ids = GC.AllocateUninitializedArray<uint>(tokens.Count);
        for (var i = 0; i < ids.Length; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var token = tokens[i];
            var key = (token.Normalized, token.Surface, token.Headword ?? token.Normalized, token.Pos);
            ref var id = ref CollectionsMarshal.GetValueRefOrAddDefault(lexemes, key, out var exists);
            if (!exists) id = (uint)(lexemes.Count - 1);
            ids[i] = id;
        }
        var (counts, _) = CountProfileIds(ids, null, lexemes.Count, 0, cancellationToken);
        var rows = new List<LexicalMember>(lexemes.Count);
        foreach (var (key, id) in lexemes)
        {
            if ((id & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (include(key.Group))
                rows.Add(new(key.Group, key.Surface, key.Headword, key.Pos, counts[id].Frequency, 1));
        }
        return rows.OrderBy(row => row.Group, StringComparer.Ordinal).ThenByDescending(row => row.Frequency)
            .ThenBy(row => row.Surface, StringComparer.Ordinal).ToArray();
    }

    private ProfileCounts AnalyzeNativeCorpus(IReadOnlyList<TextDocument> documents, TokenizationOptions options,
        int segmentSize, CancellationToken cancellationToken)
    {
        var partials = MapDocumentsOrdered(documents,
            document => CountNativeDocument(document, options, segmentSize, documents.Count == 1, cancellationToken), cancellationToken);
        if (documents.Count == 1) return partials.Single().AsCounts();
        var words = new Dictionary<string, ProfileAccumulator>(StringComparer.Ordinal);
        long total = 0, sentenceCount = 0, segmentCount = 0, segmentTypeSum = 0;
        foreach (var partial in partials)
        {
            total += partial.Tokens;
            sentenceCount += partial.Summary.Sentences;
            segmentCount += partial.Summary.Segments;
            segmentTypeSum += partial.Summary.SegmentTypeSum;
            for (int id = 0; id < partial.Words.Length; id++)
            {
                if ((id & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                ref var word = ref CollectionsMarshal.GetValueRefOrAddDefault(words, partial.Words[id], out _);
                word ??= new();
                word.DocumentCount++;
                word.Frequency += partial.Counts[id].Frequency;
                word.SentenceRange += partial.Counts[id].SentenceRange;
            }
        }
        return new DocumentProfile(words, total, sentenceCount, segmentCount, segmentTypeSum).AsCounts();
    }
}
