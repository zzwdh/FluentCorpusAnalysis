using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    // These layouts are shared with native/src/search.rs. Coordinates are UTF-16 code units.
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeTokenBounds { public int Start, End; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSearchHit { public int Start, End, TokenIndex, TokenCount; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeProjectionState { public int Cursor, PreviousStart, PreviousEnd; }

    private static unsafe class NativeSearchApi
    {
        internal static readonly delegate* unmanaged[Cdecl]<char*, int, char*, int, byte, int*, NativeSearchHit*, int, int*,
            delegate* unmanaged[Cdecl]<nint, int>, nint, int> Literal =
            (delegate* unmanaged[Cdecl]<char*, int, char*, int, byte, int*, NativeSearchHit*, int, int*, delegate* unmanaged[Cdecl]<nint, int>, nint, int>)
                NativeAnalysisEngine.Export("fca_literal_candidates");

        internal static readonly delegate* unmanaged[Cdecl]<NativeTokenBounds*, int, SearchSpan*, int, byte, NativeProjectionState*, NativeSearchHit*, int, int*, int> Project =
            (delegate* unmanaged[Cdecl]<NativeTokenBounds*, int, SearchSpan*, int, byte, NativeProjectionState*, NativeSearchHit*, int, int*, int>)
                NativeAnalysisEngine.Export("fca_project_search");
    }

    private static unsafe IReadOnlyList<TextMatch> NativeSearch(TextDocument document, IReadOnlyList<AnalysisToken> tokens,
        SearchOptions search, string query, SearchView? view, Regex regex, CancellationToken cancellationToken, PlotSearchCache? cache)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = view?.Text ?? document.Text;
        var results = new List<TextMatch>();
        var buffer = new NativeSearchHit[Math.Min(256, search.MaxMatches + 1)];
        NativeTokenBounds[]? tokenBounds = cache?.Bounds;
        var state = new NativeProjectionState { PreviousStart = -1, PreviousEnd = -1 };

        void Project(int count)
        {
            if (count == 0) return;
            cancellationToken.ThrowIfCancellationRequested();
            if (tokenBounds is null)
            {
                tokenBounds = GC.AllocateUninitializedArray<NativeTokenBounds>(tokens.Count);
                for (var i = 0; i < tokens.Count; i++)
                {
                    if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                    var token = tokens[i];
                    tokenBounds[i] = new() { Start = token.Start, End = token.End };
                }
                if (cache is not null) cache.Bounds = tokenBounds;
            }
            var mapping = view is null ? Span<SearchSpan>.Empty : CollectionsMarshal.AsSpan(view.Spans);
            int written;
            var progress = state;
            fixed (NativeTokenBounds* bounds = tokenBounds)
            fixed (SearchSpan* spans = mapping)
            fixed (NativeSearchHit* hits = buffer)
            {
                int status = NativeSearchApi.Project(bounds, tokenBounds.Length, spans, mapping.Length, search.WholeWord ? (byte)1 : (byte)0,
                    &progress, hits, count, &written);
                if (status != 0 || (uint)written > (uint)count) throw new InvalidOperationException($"Rust search projection failed ({status}).");
            }
            state = progress;
            if (written > search.MaxMatches - results.Count)
                throw new InvalidOperationException(global::WordZ.Core.CoreText.Text("命中超过 {0:N0} 条，请缩小检索范围。", "More than {0:N0} matches. Narrow the search scope.", search.MaxMatches));
            for (int i = 0; i < written; i++)
            {
                var row = buffer[i];
                results.Add(new(document.Id, document.Name, row.Start, row.End - row.Start, row.TokenIndex, row.TokenCount));
            }
        }

        // Multiword literals allow variable .NET whitespace. Unicode IgnoreCase and custom timeouts
        // also retain the .NET matcher. Every branch uses the same native source-span projection.
        var needle = search.Mode == SearchMode.Literal ? query.Trim() : "";
        var direct = needle.Length > 0 && !needle.Any(char.IsWhiteSpace) && search.RegexTimeoutMilliseconds == 2000
            && (search.CaseSensitive || (Ascii.IsValid(needle) && Ascii.IsValid(source)));
        if (direct)
        {
            int resume = 0;
            var handle = cancellationToken.CanBeCanceled ? GCHandle.Alloc(cancellationToken) : default;
            try
            {
                while (resume < source.Length)
                {
                    int written;
                    cancellationToken.ThrowIfCancellationRequested();
                    fixed (char* body = source, pattern = needle)
                    fixed (NativeSearchHit* hits = buffer)
                    {
                        var status = NativeSearchApi.Literal(body, source.Length, pattern, needle.Length, search.CaseSensitive ? (byte)0 : (byte)1,
                            &resume, hits, buffer.Length, &written, handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null,
                            GCHandle.ToIntPtr(handle));
                        if (status == 1) throw new OperationCanceledException(cancellationToken);
                        if (status != 0 || (uint)written > (uint)buffer.Length) throw new InvalidOperationException($"Rust literal search failed ({status}).");
                    }
                    Project(written);
                }
            }
            finally { if (handle.IsAllocated) handle.Free(); }
        }
        else
        {
            int count = 0;
            foreach (var match in regex.EnumerateMatches(source))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (match.Length == 0) continue;
                buffer[count++] = new() { Start = match.Index, End = match.Index + match.Length };
                // Enforce the cap before asking the regex runner for any later match.
                if (count == buffer.Length || count > search.MaxMatches - results.Count)
                {
                    Project(count);
                    count = 0;
                }
            }
            Project(count);
        }
        return results;
    }
}
