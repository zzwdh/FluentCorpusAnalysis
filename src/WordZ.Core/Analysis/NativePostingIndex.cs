using System.Runtime.InteropServices;

namespace WordZ.Core.Analysis;

/// <summary>Immutable offsets and source-ordered positions for one normalized token snapshot.</summary>
internal sealed class NativePostingIndex
{
    private readonly Dictionary<string, int> _wordIds;
    private readonly int[] _offsets, _positions;
    internal static long Budget(int tokens, int types) => 512L + 4L * tokens + 64L * types;

    private static unsafe class Api
    {
        internal static readonly delegate* unmanaged[Cdecl]<uint*, int, int, int*, int*,
            delegate* unmanaged[Cdecl]<nint, int>, nint, int> Build =
            (delegate* unmanaged[Cdecl]<uint*, int, int, int*, int*, delegate* unmanaged[Cdecl]<nint, int>, nint, int>)
                NativeAnalysisEngine.Export("fca_position_index");
    }

    internal unsafe NativePostingIndex(NativeTokenBuffer buffer, CancellationToken ct)
    {
        _wordIds = new(buffer.Words.Length, StringComparer.Ordinal);
        for (int i = 0; i < buffer.Words.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            _wordIds.Add(buffer.Words[i], i);
        }
        _offsets = new int[buffer.Words.Length + 1];
        _positions = GC.AllocateUninitializedArray<int>(buffer.Ids.Length);
        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        try
        {
            fixed (uint* ids = buffer.Ids)
            fixed (int* offsets = _offsets, positions = _positions)
            {
                int rc = Api.Build(ids, _positions.Length, buffer.Words.Length, offsets, positions,
                    handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle));
                if (rc == 1) throw new OperationCanceledException(ct);
                if (rc != 0) throw new InvalidDataException("Invalid token IDs in the in-memory posting index.");
            }
        }
        finally { if (handle.IsAllocated) handle.Free(); }
    }

    internal IReadOnlyList<TextMatch> Search(TextDocument document, IReadOnlyList<AnalysisToken> tokens,
        string query, int limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_wordIds.TryGetValue(query, out int id)) return [];
        int start = _offsets[id], count = _offsets[id + 1] - start;
        if (count > limit) throw new InvalidOperationException(CoreText.Text("命中超过 {0:N0} 条，请缩小检索范围。", "More than {0:N0} matches. Narrow the search scope.", limit));
        var result = new TextMatch[count];
        for (int i = 0; i < count; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            int index = _positions[start + i];
            var token = tokens[index];
            result[i] = new(document.Id, document.Name, token.Start, token.Length, index, 1);
        }
        return result;
    }
}
