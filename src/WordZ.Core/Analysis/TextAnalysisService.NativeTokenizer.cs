using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct TokenSpan { public int Start, Length, Sentence, Han; }

    private static unsafe class TokenApi
    {
        internal static readonly delegate* unmanaged[Cdecl]<char*, int, int*, int*, byte, delegate* unmanaged[Cdecl]<uint, byte>,
            delegate* unmanaged[Cdecl]<nint, int>, nint, TokenSpan*, int, int> Page =
            (delegate* unmanaged[Cdecl]<char*, int, int*, int*, byte, delegate* unmanaged[Cdecl]<uint, byte>,
            delegate* unmanaged[Cdecl]<nint, int>, nint, TokenSpan*, int, int>)NativeAnalysisEngine.Export("fca_token_page");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ClassifyScalar(uint scalar)
    {
        var rune = new Rune(scalar);
        if (Rune.IsLetter(rune)) return 1;
        if (Rune.IsDigit(rune)) return 2;
        if (Rune.IsWhiteSpace(rune)) return 8;
        return Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark ? (byte)4 : (byte)0;
    }

    private unsafe IReadOnlyList<AnalysisToken> TokenizeNative(TextDocument document, TokenizationOptions options, CancellationToken ct)
    {
        var text = document.Text;
        var result = new List<AnalysisToken>();
        var trie = Prepared(options).Chinese.Value;
        bool simple = !options.ReadPosTags && options.HeadwordMap is null && options.Grouping == LexicalGrouping.Surface;
        var lexicon = new Dictionary<string, (string Surface, string Normalized)>(StringComparer.Ordinal);
        void Add(int start, int length, int sentence)
        {
            var source = text.AsSpan(start, length);
            // Bound interning on high-diversity documents; a user-supplied lemmatizer can be stateful.
            var lookup = lexicon.GetAlternateLookup<ReadOnlySpan<char>>();
            if (!lookup.TryGetValue(source, out var pair))
            {
                var surface = source.ToString();
                pair = (surface, simple ? Normalize(surface, options) : surface);
                if (lexicon.Count < 4096 && !(_customEnglish && options.LemmatizeEnglish)) lexicon.Add(surface, pair);
            }
            result.Add(new AnalysisToken(pair.Surface, pair.Normalized, start, length, sentence)
                { Headword = simple ? pair.Normalized : null });
        }

        int offset = 0, sentence = 0;
        const int capacity = 512;
        TokenSpan* page = stackalloc TokenSpan[capacity];
        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        try
        {
            while (offset < text.Length)
            {
                ct.ThrowIfCancellationRequested();
                int written;
                fixed (char* ptr = text)
                    written = TokenApi.Page(ptr, text.Length, &offset, &sentence, options.ExcludePunctuation ? (byte)0 : (byte)1,
                        &ClassifyScalar, handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle), page, capacity);
                if (written == -1) throw new OperationCanceledException(ct);
                if ((uint)written > capacity) throw new InvalidDataException("Invalid native token page.");
                for (int i = 0; i < written; i++)
                {
                    var token = page[i];
                    if (token.Han == 0) { Add(token.Start, token.Length, token.Sentence); continue; }
                    var run = text.Substring(token.Start, token.Length);
                    int consumed = 0;
                    foreach (var piece in SegmentChineseWithCustomWords(run, trie, ct))
                    {
                        var relative = run.IndexOf(piece, consumed, StringComparison.Ordinal);
                        if (relative < consumed) throw new InvalidOperationException(global::WordZ.Core.CoreText.Text(
                            "中文分词器返回了无法映射到原文的词。", "The Chinese segmenter returned a token that cannot be mapped to the source text."));
                        if (piece.EnumerateRunes().Any(Rune.IsLetterOrDigit)) Add(token.Start + relative, piece.Length, token.Sentence);
                        consumed = relative + piece.Length;
                    }
                }
            }
        }
        finally { if (handle.IsAllocated) handle.Free(); }
        return simple ? result : ApplyLexicalLayer(document, result, options, ct);
    }
}
