using System.Runtime.InteropServices;

namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    private readonly record struct CustomRange(int Start, int Length);

    private sealed partial class ChineseDictionaryTrie
    {
        [StructLayout(LayoutKind.Sequential)]
        private readonly record struct PackedNode(uint First, uint Count, uint Terminal);
        [StructLayout(LayoutKind.Sequential)]
        private readonly record struct PackedEdge(uint Unit, uint Child);
        private sealed record NativeTrie(PackedNode[] Nodes, PackedEdge[] Edges);
        private readonly Lazy<NativeTrie> _native;

        private NativeTrie BuildNative()
        {
            var queue = new Queue<Node>();
            var nodes = new List<PackedNode>();
            var edges = new List<PackedEdge>();
            queue.Enqueue(_root);
            uint nextChild = 1;
            while (queue.TryDequeue(out var node))
            {
                nodes.Add(new((uint)edges.Count, (uint)node.Children.Count, node.Word is null ? 0u : 1u));
                foreach (var (unit, child) in node.Children.OrderBy(pair => pair.Key))
                {
                    edges.Add(new(unit, nextChild++));
                    queue.Enqueue(child);
                }
            }
            return new(nodes.ToArray(), edges.ToArray());
        }

        private static unsafe class CustomApi
        {
            internal static readonly delegate* unmanaged[Cdecl]<char*, int, PackedNode*, int, PackedEdge*, int, CustomRange*, int*,
                delegate* unmanaged[Cdecl]<nint, int>, nint, int> Find =
                (delegate* unmanaged[Cdecl]<char*, int, PackedNode*, int, PackedEdge*, int, CustomRange*, int*, delegate* unmanaged[Cdecl]<nint, int>, nint, int>)
                    NativeAnalysisEngine.Export("fca_custom_chinese");
        }

        internal unsafe ReadOnlySpan<CustomRange> FindCustom(string text, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var trie = _native.Value;
            var matches = GC.AllocateUninitializedArray<CustomRange>(text.Length);
            int count;
            var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
            try
            {
                fixed (char* body = text)
                fixed (PackedNode* nodes = trie.Nodes)
                fixed (PackedEdge* edges = trie.Edges)
                fixed (CustomRange* found = matches)
                {
                    int code = CustomApi.Find(body, text.Length, nodes, trie.Nodes.Length, edges, trie.Edges.Length, found, &count,
                        handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle));
                    if (code == 1) throw new OperationCanceledException(ct);
                    if (code != 0 || (uint)count > (uint)text.Length) throw new InvalidDataException($"Rust Chinese dictionary matching failed ({code}).");
                }
            }
            finally { if (handle.IsAllocated) handle.Free(); }
            return matches.AsSpan(0,count);
        }
    }

    private IEnumerable<string> NativeCustomChineseSegments(string text, ChineseDictionaryTrie dictionary, CancellationToken ct)
    {
        var matches = dictionary.FindCustom(text, ct);
        if (matches.Length == 0) return SegmentChineseSafely(text, ct);
        var words = new List<string>();
        int cursor = 0;
        foreach (var match in matches)
        {
            ct.ThrowIfCancellationRequested();
            if (match.Start > cursor) words.AddRange(SegmentChineseSafely(text[cursor..match.Start], ct));
            words.Add(text.Substring(match.Start, match.Length));
            cursor = match.Start + match.Length;
        }
        if (cursor < text.Length) words.AddRange(SegmentChineseSafely(text[cursor..], ct));
        return words;
    }
}
