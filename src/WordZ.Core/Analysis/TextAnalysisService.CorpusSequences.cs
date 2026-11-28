using System.Runtime.InteropServices;

namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    private static unsafe class CorpusSequenceApi
    {
        internal static readonly delegate* unmanaged[Cdecl]<int, int*, int, nint> New =
            (delegate* unmanaged[Cdecl]<int, int*, int, nint>)NativeAnalysisEngine.Export("fca_sequence_corpus_new");
        internal static readonly delegate* unmanaged[Cdecl]<nint, void> Free =
            (delegate* unmanaged[Cdecl]<nint, void>)NativeAnalysisEngine.Export("fca_sequence_corpus_free");
        internal static readonly delegate* unmanaged[Cdecl]<nint, uint*, int, uint*, int, NativeSequenceGroup*, int, NativeSequenceGroup*, int, delegate* unmanaged[Cdecl]<nint, int>, nint, int> Add =
            (delegate* unmanaged[Cdecl]<nint, uint*, int, uint*, int, NativeSequenceGroup*, int, NativeSequenceGroup*, int, delegate* unmanaged[Cdecl]<nint, int>, nint, int>)NativeAnalysisEngine.Export("fca_sequence_corpus_add");
        internal static readonly delegate* unmanaged[Cdecl]<nint, long**, nuint*, delegate* unmanaged[Cdecl]<nint, int>, nint, int> Page =
            (delegate* unmanaged[Cdecl]<nint, long**, nuint*, delegate* unmanaged[Cdecl]<nint, int>, nint, int>)NativeAnalysisEngine.Export("fca_sequence_corpus_page");
    }

    private sealed record CountedDocument(NativeTokenBuffer Buffer, NativeSequenceGroup[] Patterns, NativeSequenceGroup[] Variants, long Population);

    private unsafe CountedDocument CountSequenceGroups(TextDocument doc, int width, SearchOptions? search,
        ClusterNodePosition position, byte[] mask, TokenizationOptions options, Func<string, bool> include, CancellationToken ct)
    {
        var tokens = Tokenize(doc, options, ct);
        var buffer = NativeTokenBuffer.Encode(tokens, ct);
        var matches = search is null ? null : SearchCore(doc, tokens, search, options, ct);
        if (tokens.Count < width || matches is { Count: 0 }) return new(buffer, [], [], 0);
        var starts = matches is null ? null : NodeStartMask(tokens, width, matches, position, ct);
        var allowed = CandidateFlags(buffer, include, ct);
        NativeSequenceResult result = default;
        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        try
        {
            fixed (uint* ids = buffer.Ids)
            fixed (int* sentences = buffer.Sentences)
            fixed (byte* flags = allowed, slots = mask, start = starts)
                CheckLookup(SequenceApi.Count(ids, sentences, flags, (nuint)tokens.Count, (nuint)width, slots, start,
                    options.RespectSentenceBoundaries ? (byte)1 : (byte)0, handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null,
                    GCHandle.ToIntPtr(handle), &result), ct);
            return new(buffer, new ReadOnlySpan<NativeSequenceGroup>(result.Patterns, checked((int)result.PatternCount)).ToArray(),
                new ReadOnlySpan<NativeSequenceGroup>(result.Phrases, checked((int)result.PhraseCount)).ToArray(), result.Population);
        }
        finally { SequenceApi.Free(&result); if (handle.IsAllocated) handle.Free(); }
    }

    private unsafe ResearchSequenceResult AggregateResearchSequences(IReadOnlyList<TextDocument> docs, int width, SearchOptions? search,
        ClusterNodePosition position, int[] slots, TokenizationOptions options, Func<string, bool> include, CancellationToken ct)
    {
        nint state;
        fixed (int* positions = slots) state = CorpusSequenceApi.New(width, positions, slots.Length);
        if (state == 0) throw new InvalidDataException("Cannot initialize native sequence aggregate.");
        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        var words = new List<string>();
        var vocabulary = new Dictionary<string, uint>(StringComparer.Ordinal);
        var mask = new byte[width];
        foreach (int slot in slots) mask[slot] = 1;
        long population = 0;
        try
        {
            foreach (var doc in MapDocumentsOrdered(docs, d => CountSequenceGroups(d, width, search, position, mask, options, include, ct), ct))
            {
                population += doc.Population;
                if (doc.Patterns.Length == 0) continue;
                var local = doc.Buffer.Words;
                var map = new uint[local.Length];
                for (int i = 0; i < local.Length; i++)
                {
                    if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
                    ref var id = ref CollectionsMarshal.GetValueRefOrAddDefault(vocabulary, local[i], out bool exists);
                    if (!exists) { id = (uint)words.Count; words.Add(local[i]); }
                    map[i] = id;
                }
                fixed (uint* ids = doc.Buffer.Ids, mapped = map)
                fixed (NativeSequenceGroup* patterns = doc.Patterns, variants = doc.Variants)
                    CheckLookup(CorpusSequenceApi.Add(state, ids, doc.Buffer.Ids.Length, mapped, map.Length, patterns, doc.Patterns.Length,
                        variants, doc.Variants.Length, handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle)), ct);
            }
            var rows = new List<ResearchSequenceRow>();
            while (true)
            {
                long* data = null; nuint length = 0;
                CheckLookup(CorpusSequenceApi.Page(state, &data, &length, handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle)), ct);
                if (length == 0) break;
                var reader = new SequencePage(new ReadOnlySpan<long>(data, checked((int)length)), words, width);
                while (!reader.Done) { ct.ThrowIfCancellationRequested(); rows.Add(reader.ReadRow(slots, ct)); }
            }
            return new(rows.OrderByDescending(r => r.Frequency).ThenBy(r => r.Pattern, StringComparer.Ordinal).ToArray(), population, docs.Count);
        }
        finally { CorpusSequenceApi.Free(state); if (handle.IsAllocated) handle.Free(); }
    }

    private ref struct SequencePage
    {
        private readonly ReadOnlySpan<long> values;
        private readonly List<string> words;
        private readonly int width;
        private int _cursor;
        internal SequencePage(ReadOnlySpan<long> values, List<string> words, int width)
        {
            this.values = values; this.words = words; this.width = width; _cursor = 0;
        }
        internal bool Done => _cursor == values.Length;
        private long Next() => values[_cursor++];
        private IReadOnlyList<string> Terms()
        {
            var terms = new string[width];
            for (int i = 0; i < width; i++) { long id = Next(); terms[i] = id == uint.MaxValue ? "*" : words[checked((int)id)]; }
            return Array.AsReadOnly(terms);
        }
        internal ResearchSequenceRow ReadRow(int[] positions, CancellationToken ct)
        {
            var terms = Terms();
            string pattern = TokenSequence.Display(terms);
            long total = Next(); int documents = checked((int)Next()); long sentences = Next();
            int count = checked((int)Next());
            ResearchSequenceVariant[] variants;
            if (count == 0) variants = [new ResearchSequenceVariant(pattern, total, documents) { Tokens = terms }];
            else
            {
                var items = new ResearchSequenceVariant[count];
                for (int i = 0; i < count; i++)
                {
                    if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
                    var phrase = Terms();
                    items[i] = new(TokenSequence.Display(phrase), Next(), checked((int)Next())) { Tokens = phrase };
                }
                variants = items.OrderByDescending(v => v.Frequency).ThenBy(v => v.Phrase, StringComparer.Ordinal).ToArray();
            }
            var slots = new OpenSlotStatistic[positions.Length];
            for (int i = 0; i < slots.Length; i++)
            {
                var counts = new SlotVariantCount[checked((int)Next())];
                double entropy = 0;
                for (int j = 0; j < counts.Length; j++)
                {
                    if ((j & 1023) == 0) ct.ThrowIfCancellationRequested();
                    string word = words[checked((int)Next())]; long n = Next();
                    counts[j] = new(word, n);
                    double p = n / (double)total; entropy -= p * Math.Log2(p);
                }
                slots[i] = new(positions[i], total, counts.Length, counts.Length / (double)total, entropy,
                    counts.OrderByDescending(v => v.Frequency).ThenBy(v => v.Word, StringComparer.Ordinal).ToArray());
            }
            return new(pattern, total, documents, terms, variants, slots, sentences);
        }
    }
}
