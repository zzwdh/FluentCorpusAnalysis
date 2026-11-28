using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using WordZ.Core.Storage;

namespace WordZ.Core.Analysis;

[StructLayout(LayoutKind.Sequential)]
internal struct ConcordanceSpan
{
    public int Start, Length, LeftWordEnd, RightWordStart, ContextStart, ContextEnd, Neighbours;
}

// A single read-ahead page is shared by all documents in this result. Sequential
// paging/export reuses it, even for dense hits, without retaining every source.
internal sealed class ConcordanceTextReader(FileCorpusSnapshot files)
{
    private sealed record Page(int Document, int Start, string Text);
    private Page? _page;
    internal FileCorpusSnapshot Files => files;
    internal ReadOnlySpan<char> Read(int index, int start, int length)
    {
        if (length == 0) return [];
        var page = Volatile.Read(ref _page);
        if (page is not null && page.Document == index && start >= page.Start && length <= page.Text.Length - (start - page.Start))
            return page.Text.AsSpan(start - page.Start, length);
        const int capacity = 16384;
        if (length > capacity) return files.ReadTextRange(index, start, length).AsSpan();
        // Only read ahead within a known document when the last range was nearby.
        int read = page?.Document == index && Math.Abs((long)page.Start - start) <= 2 * capacity
            ? Math.Min(capacity, files.GetTextLength(index) - start) : length;
        page = new(index, start, files.ReadTextRange(index, start, read));
        Volatile.Write(ref _page, page);
        return page.Text.AsSpan(0, length);
    }
}

internal sealed class ConcordanceBlock(TextDocument? source, ConcordanceTextReader? reader, int index, string[] words, ConcordanceSpan[] hits)
{
    internal TextDocument? Source { get; } = source;
    internal ConcordanceTextReader? Reader { get; } = reader;
    internal int Index { get; } = index;
    internal int WordCount { get; } = words.Length;
    internal int Count { get; } = hits.Length;
    private ConcordanceSpill.Block? _spill;
    internal ConcordanceSpan Hit(int i) => _spill is null ? hits[i] : _spill.Hit(i);
    internal string Word(int i) => _spill is null ? words[i] : _spill.Word(i);
    internal void Spill(ConcordanceSpill store, CancellationToken ct)
    {
        _spill = store.Store(hits, words, ct);
        words = [];
        hits = [];
    }
    internal long RetainedBytes(CancellationToken ct)
    {
        long bytes = (long)Count * Unsafe.SizeOf<ConcordanceSpan>() + (long)WordCount * IntPtr.Size;
        for (int i = 0; i < words.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            bytes += 24L + (long)words[i].Length * sizeof(char);
        }
        return bytes;
    }

    internal string Id => Source?.Id ?? Reader!.Files.GetId(Index);
    internal string Name => Source?.Name ?? Reader!.Files.GetName(Index);
    internal ReadOnlySpan<char> Text(int start, int length) => Source is not null ? Source.Text.AsSpan(start, length)
        : Reader!.Read(Index, start, length);
}

[StructLayout(LayoutKind.Sequential)]
public struct ConcordanceRank
{
    public int Row, First, Second, Third, Document, Start;
}

/// <summary>Source and immutable positional data for the lifetime of one KWIC result.</summary>
public sealed class ConcordanceSnapshot
{
    private readonly ConcordanceBlock[] _blocks;
    private readonly int[] _ends;
    private readonly bool _native;
    internal ConcordanceSnapshot(ConcordanceBlock[] blocks, bool native)
    {
        _native = native;
        _blocks = blocks;
        _ends = new int[blocks.Length];
        for (int i = 0; i < blocks.Length; i++) _ends[i] = checked((i == 0 ? 0 : _ends[i - 1]) + blocks[i].Count);
    }

    public int Count => _ends.Length == 0 ? 0 : _ends[^1];

    public TextDocument Source(string id)
    {
        var block = Array.Find(_blocks, b => b.Id == id) ?? throw new KeyNotFoundException(id);
        return block.Source ?? block.Reader!.Files[block.Index];
    }

    public unsafe void Sort(ConcordanceRank[] rows, bool descending)
    {
        if (rows.Length < 2) return;
        if (_native)
        {
            var sort = (delegate* unmanaged[Cdecl]<ConcordanceRank*, int, byte, int>)NativeAnalysisEngine.Export("fca_kwic_sort");
            fixed (ConcordanceRank* data = rows)
                if (sort(data, rows.Length, descending ? (byte)1 : (byte)0) != 0) throw new InvalidDataException("Invalid KWIC sort input.");
            return;
        }
        Array.Sort(rows, (a, b) =>
        {
            var result = (a.First, a.Second, a.Third).CompareTo((b.First, b.Second, b.Third));
            return result == 0 ? (a.Document, a.Start, a.Row).CompareTo((b.Document, b.Start, b.Row)) : descending ? -result : result;
        });
    }

    public ConcordanceOccurrence this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Count);
            var block = _blocks.Length == 1 ? 0 : Array.BinarySearch(_ends, index + 1);
            if (block < 0) block = ~block;
            return new(_blocks[block], _blocks[block].Hit(index - (block == 0 ? 0 : _ends[block - 1])));
        }
    }
}

public readonly struct ConcordanceOccurrence
{
    private readonly ConcordanceBlock _block;
    private readonly ConcordanceSpan _hit;
    internal ConcordanceOccurrence(ConcordanceBlock block, ConcordanceSpan hit) => (_block, _hit) = (block, hit);
    public string DocumentId => _block.Id;
    public string DocumentName => _block.Name;
    public int Start => _hit.Start;
    public int Length => _hit.Length;
    public int LeftWords => _hit.Neighbours >> 8;
    public int RightWords => _hit.Neighbours & 255;
    public string Word(int position)
    {
        if (position < 0 && position >= -LeftWords) return _block.Word(_hit.LeftWordEnd + position);
        if (position > 0 && position <= RightWords) return _block.Word(_hit.RightWordStart + position - 1);
        return "";
    }

    public ReadOnlySpan<char> Text(int column) => column switch
    {
        0 => DocumentName.AsSpan(),
        1 => _block.Text(_hit.ContextStart, Start - _hit.ContextStart),
        2 => _block.Text(Start, Length),
        3 => _block.Text(Start + Length, _hit.ContextEnd - Start - Length),
        _ => throw new ArgumentOutOfRangeException(nameof(column))
    };
}

public sealed partial class TextAnalysisService
{
    private static unsafe class KwicApi
    {
        internal static readonly delegate* unmanaged[Cdecl]<char*, int, NativeTokenBounds*, int, ConcordanceSpan*, int, int, byte, int> Project =
            (delegate* unmanaged[Cdecl]<char*, int, NativeTokenBounds*, int, ConcordanceSpan*, int, int, byte, int>)NativeAnalysisEngine.Export("fca_kwic_contexts");
    }

    public ConcordanceSnapshot OpenConcordance(IEnumerable<TextDocument> documents, ResearchConcordanceQuery query,
        int contextSize = DefaultKwicContextSize, ContextUnit unit = ContextUnit.Words, TokenizationOptions? options = null,
        CancellationToken ct = default)
    {
        if (contextSize is < 0 or > 100_000) throw new ArgumentOutOfRangeException(nameof(contextSize));
        if (!Enum.IsDefined(unit)) throw new ArgumentOutOfRangeException(nameof(unit));
        ct.ThrowIfCancellationRequested();
        var prepared = PrepareTokenization(options);
        ValidateResearchQuery(query);
        var disk = documents as FileCorpusSnapshot;
        var reader = disk is null ? null : new ConcordanceTextReader(disk);
        bool native = NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend);
        // An ASCII word cannot appear through normalization in ASCII surface-only text.
        // In all other profiles the actual matcher decides, including headwords and Unicode.
        bool canPrune = disk is not null && query.SequenceTokens is null && query.Collocate is null &&
            query.Search is { Mode: SearchMode.Literal, WholeWord: true, Advanced: null } &&
            query.Search.Query.All(char.IsAsciiLetterOrDigit) &&
            !prepared.LemmatizeEnglish && prepared.Grouping == LexicalGrouping.Surface &&
            !prepared.ReadPosTags && prepared.HeadwordMap is not { Count: > 0 } &&
            string.IsNullOrWhiteSpace(prepared.TokenPattern);
        var parts = disk is null ? MapDocumentsOrdered(ResearchDocuments(documents, ct), d => Gather(d, -1), ct) : FromDisk(disk);
        var blocks = new List<ConcordanceBlock>();
        int total = 0;
        long retained = 0;
        ConcordanceSpill? spill = null;
        try
        {
            foreach (var block in parts)
            {
                if (block.Count > query.Search.MaxMatches - total)
                    throw new InvalidOperationException(global::WordZ.Core.CoreText.Text("全部语料命中超过 {0:N0} 条，请缩小检索范围。", "The complete corpus has more than {0:N0} matches. Narrow the search scope.", query.Search.MaxMatches));
                if (block.Count == 0) continue;
                total += block.Count;
                if (spill is null)
                {
                    retained += block.RetainedBytes(ct);
                    if (total >= 65536 || retained > 8L * 1024 * 1024)
                    {
                        spill = new();
                        foreach (var previous in blocks) previous.Spill(spill, ct);
                    }
                }
                if (spill is not null) block.Spill(spill, ct);
                blocks.Add(block);
            }
            ct.ThrowIfCancellationRequested();
            spill?.Seal();
            return new(blocks.ToArray(), native);
        }
        catch { spill?.Dispose(); throw; }

        IEnumerable<ConcordanceBlock> FromDisk(FileCorpusSnapshot frozen)
        {
            using var scope = ExecutionOptions.EnterWorkerScope?.Invoke();
            for (int i = 0; i < frozen.Count; i++) yield return Gather(frozen.Read(i, ct), i);
        }

        unsafe ConcordanceBlock Gather(TextDocument doc, int index)
        {
            if (canPrune && !doc.Text.Contains(query.Search.Query, StringComparison.OrdinalIgnoreCase)
                && System.Text.Ascii.IsValid(doc.Text))
            {
                _ = Prepared(prepared).TokenRegex.Value;
                return new(null, null, -1, [], []);
            }
            var tokens = Tokenize(doc, prepared, ct);
            var matches = ResearchMatchesCore(doc, tokens, query, prepared, ct);
            if (matches.Count == 0) return new(null, null, -1, [], []);
            var bounds = native ? new NativeTokenBounds[tokens.Count] : null;
            if (bounds is not null)
                for (int i = 0; i < bounds.Length; i++)
                {
                    if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
                    bounds[i] = new() { Start = tokens[i].Start, End = tokens[i].End };
                }
            var spans = new ConcordanceSpan[matches.Count];
            for (int offset = 0; offset < spans.Length;)
            {
                ct.ThrowIfCancellationRequested();
                int size = Math.Min(4096, spans.Length - offset);
                for (int i = offset; i < offset + size; i++)
                {
                    var match = matches[i];
                    ref var h = ref spans[i];
                    h.Start = match.Start;
                    h.Length = match.Length;
                    if (native) continue;
                    h.LeftWordEnd = FirstTokenEndingAfter(tokens, h.Start);
                    h.RightWordStart = FirstTokenStartingAtOrAfter(tokens, match.End);
                    h.Neighbours = (Math.Min(32, h.LeftWordEnd) << 8) | Math.Min(32, tokens.Count - h.RightWordStart);
                    if (unit == ContextUnit.Characters)
                    {
                        h.ContextStart = Math.Max(0, h.Start - contextSize);
                        h.ContextEnd = (int)Math.Min(doc.Text.Length, (long)match.End + contextSize);
                        if (h.ContextStart > 0 && char.IsLowSurrogate(doc.Text[h.ContextStart])) h.ContextStart--;
                        if (h.ContextEnd < doc.Text.Length && char.IsLowSurrogate(doc.Text[h.ContextEnd])) h.ContextEnd++;
                    }
                    else
                    {
                        h.ContextStart = h.LeftWordEnd > 0 && contextSize > 0 ? tokens[Math.Max(0, h.LeftWordEnd - contextSize)].Start : h.Start;
                        h.ContextEnd = h.RightWordStart < tokens.Count && contextSize > 0 ? tokens[h.RightWordStart + Math.Min(contextSize, tokens.Count - h.RightWordStart) - 1].End : match.End;
                    }
                }
                if (native)
                {
                    fixed (char* text = doc.Text)
                    fixed (NativeTokenBounds* t = bounds)
                    fixed (ConcordanceSpan* h = &spans[offset])
                        if (KwicApi.Project(text, doc.Text.Length, t, tokens.Count, h, size, contextSize, unit == ContextUnit.Characters ? (byte)1 : (byte)0) != 0)
                            throw new InvalidDataException("Invalid concordance coordinates.");
                }
                offset += size;
            }
            string[] words;
            if (64L * spans.Length < tokens.Count)
            {
                // Sparse matches in a large document only need their nearest context sort keys.
                var neighbours = new List<string>(spans.Length * 64);
                for (int i = 0; i < spans.Length; i++)
                {
                    if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
                    ref var h = ref spans[i];
                    for (int j = h.LeftWordEnd - (h.Neighbours >> 8); j < h.LeftWordEnd; j++) neighbours.Add(tokens[j].Normalized);
                    h.LeftWordEnd = neighbours.Count;
                    int right = h.RightWordStart;
                    h.RightWordStart = neighbours.Count;
                    for (int j = 0; j < (h.Neighbours & 255); j++) neighbours.Add(tokens[right + j].Normalized);
                }
                words = neighbours.ToArray();
            }
            else
            {
                words = new string[tokens.Count];
                for (int i = 0; i < words.Length; i++)
                {
                    if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
                    words[i] = tokens[i].Normalized;
                }
            }
            return new(disk is null ? doc : null, reader, index, words, spans);
        }
    }
}
