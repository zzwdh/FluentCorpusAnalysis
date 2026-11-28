using System.Runtime.InteropServices;
using System.Text;

namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct LiteralClause(int Offset, int Length, int Left, int Right, int Exclude, int Cap);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct LiteralToken(int Start, int End, int Sentence);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct LiteralHit(int First, int Last);

    private static unsafe class AdvancedApi
    {
        internal static readonly delegate* unmanaged[Cdecl]<char*, nuint, LiteralToken*, nuint, char*, nuint, LiteralClause*, nuint, nuint, int,
            delegate* unmanaged[Cdecl]<nint, int>, nint, LiteralHit**, nuint*, int> Scan =
            (delegate* unmanaged[Cdecl]<char*, nuint, LiteralToken*, nuint, char*, nuint, LiteralClause*, nuint, nuint, int,
            delegate* unmanaged[Cdecl]<nint, int>, nint, LiteralHit**, nuint*, int>)NativeAnalysisEngine.Export("fca_advanced_literals");
        internal static readonly delegate* unmanaged[Cdecl]<LiteralHit*, nuint, void> Free =
            (delegate* unmanaged[Cdecl]<LiteralHit*, nuint, void>)NativeAnalysisEngine.Export("fca_free_advanced_hits");
    }

    private unsafe IReadOnlyList<TextMatch>? TryLiteralUnion(TextDocument doc, IReadOnlyList<AnalysisToken> tokens,
        List<SearchOptions> queries, SearchOptions search, TokenizationOptions options, CancellationToken ct)
    {
        var plan = search.Advanced!;
        if (queries.Count + plan.ContextConditions.Count < 2 || options.ReadPosTags || options.LemmatizeEnglish ||
            options.Grouping != LexicalGrouping.Surface || !string.IsNullOrWhiteSpace(options.TokenPattern) ||
            !NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend) || !Ascii.IsValid(doc.Text)) return null;
        var clauses = new LiteralClause[queries.Count + plan.ContextConditions.Count];
        var patterns = new StringBuilder();
        bool sensitive = queries[0].CaseSensitive;
        for (int i = 0; i < clauses.Length; i++)
        {
            var context = i < queries.Count ? null : plan.ContextConditions[i - queries.Count];
            var q = context?.Search ?? queries[i];
            var pattern = q.Query.Trim();
            if (q.Mode != SearchMode.Literal || !q.WholeWord || sensitive != q.CaseSensitive || q.RegexTimeoutMilliseconds != 2000 ||
                !Ascii.IsValid(pattern) || pattern.Length == 0 || patterns.Length + (long)pattern.Length > 32768) return null;
            clauses[i] = new(patterns.Length, pattern.Length, context?.LeftWindow ?? 0, context?.RightWindow ?? 0,
                context?.Exclude is true ? 1 : 0, context is null ? search.MaxMatches : q.MaxMatches);
            patterns.Append(pattern);
        }
        if (tokens.Count == 0) return [];
        var bounds = new LiteralToken[tokens.Count];
        for (int i = 0; i < bounds.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            bounds[i] = new(tokens[i].Start, tokens[i].End, tokens[i].SentenceIndex);
        }
        var allPatterns = patterns.ToString();
        int flags = (sensitive ? 1 : 0) | (plan.Combination == QueryCombination.All ? 2 : 0) | (options.RespectSentenceBoundaries ? 4 : 0);
        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        LiteralHit* result = null;
        nuint count = 0;
        try
        {
            fixed (char* text = doc.Text, chars = allPatterns)
            fixed (LiteralClause* specs = clauses)
            fixed (LiteralToken* source = bounds)
            {
                int rc = AdvancedApi.Scan(text, (nuint)doc.Text.Length, source, (nuint)bounds.Length, chars, (nuint)allPatterns.Length,
                    specs, (nuint)clauses.Length, (nuint)queries.Count, flags, handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null,
                    GCHandle.ToIntPtr(handle), &result, &count);
                if (rc == 1) throw new OperationCanceledException(ct);
                if (rc == 4) throw new InvalidOperationException(global::WordZ.Core.CoreText.Text("命中超过 {0:N0} 条，请缩小检索范围。", "More than {0:N0} matches. Narrow the search scope.", search.MaxMatches));
                if (rc == 5) return null; // preserve the individual context's cap and diagnostic
                if (rc != 0) throw new InvalidOperationException($"Rust advanced search failed ({rc}).");
            }
            var output = new TextMatch[checked((int)count)];
            for (int i = 0; i < output.Length; i++)
            {
                if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
                var hit = result[i]; int start = bounds[hit.First].Start;
                output[i] = new(doc.Id, doc.Name, start, bounds[hit.Last].End - start, hit.First, hit.Last - hit.First + 1);
            }
            return output;
        }
        finally
        {
            AdvancedApi.Free(result, count);
            if (handle.IsAllocated) handle.Free();
        }
    }
}
