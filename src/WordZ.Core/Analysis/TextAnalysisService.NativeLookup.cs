using System.Runtime.InteropServices;

namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    private static unsafe class LookupApi
    {
        internal static readonly delegate* unmanaged[Cdecl]<NativeTokenBounds*, int, int, NativeTokenBounds*, int, byte, byte*, delegate* unmanaged[Cdecl]<nint,int>, nint,int> NodeStarts =
            (delegate* unmanaged[Cdecl]<NativeTokenBounds*, int, int, NativeTokenBounds*, int, byte, byte*, delegate* unmanaged[Cdecl]<nint,int>, nint,int>)NativeAnalysisEngine.Export("fca_node_starts");
        internal static readonly delegate* unmanaged[Cdecl]<uint*, int*, byte*, int, long*, int, byte, byte*, delegate* unmanaged[Cdecl]<nint,int>, nint,int> Sequences =
            (delegate* unmanaged[Cdecl]<uint*, int*, byte*, int, long*, int, byte, byte*, delegate* unmanaged[Cdecl]<nint,int>, nint,int>)NativeAnalysisEngine.Export("fca_sequence_lookup");
        internal static readonly delegate* unmanaged[Cdecl]<int*, byte*, int, NativeTokenBounds*, int, int, int, byte, byte*, delegate* unmanaged[Cdecl]<nint,int>, nint,int> Context =
            (delegate* unmanaged[Cdecl]<int*, byte*, int, NativeTokenBounds*, int, int, int, byte, byte*, delegate* unmanaged[Cdecl]<nint,int>, nint,int>)NativeAnalysisEngine.Export("fca_context_filter");
    }

    private static void CheckLookup(int status, CancellationToken ct)
    {
        if (status == 1) throw new OperationCanceledException(ct);
        if (status != 0) throw new InvalidDataException($"Native research lookup failed ({status}).");
    }

    private static unsafe byte[] NodeStartMask(IReadOnlyList<AnalysisToken> tokens, int width, IReadOnlyList<TextMatch> nodes,
        ClusterNodePosition position, CancellationToken ct)
    {
        var mask = new byte[tokens.Count - width + 1];
        if (nodes.Count == 0) return mask;
        var source = new NativeTokenBounds[tokens.Count];
        for (int i = 0; i < source.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            source[i] = new() { Start = tokens[i].Start, End = tokens[i].End };
        }
        var spans = new NativeTokenBounds[nodes.Count];
        for (int i = 0; i < spans.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            spans[i] = new() { Start = nodes[i].Start, End = nodes[i].End };
        }
        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        try
        {
            fixed (NativeTokenBounds* s = source, h = spans)
            fixed (byte* output = mask)
                CheckLookup(LookupApi.NodeStarts(s, tokens.Count, width, h, nodes.Count, (byte)position, output,
                    handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle)), ct);
        }
        finally { if (handle.IsAllocated) handle.Free(); }
        return mask;
    }

    private static unsafe IReadOnlyList<TextMatch> LookupSequence(TextDocument document, IReadOnlyList<AnalysisToken> tokens,
        string[] pattern, HashSet<int> slots, IReadOnlyList<TextMatch>? nodes, ResearchConcordanceQuery query,
        bool respect, Func<string,bool> include, CancellationToken ct)
    {
        if (tokens.Count < pattern.Length || nodes is {Count:0}) return [];
        var buffer = NativeTokenBuffer.Encode(tokens, ct);
        var code = new long[pattern.Length];
        var wordCodes = new Dictionary<string,int>(StringComparer.Ordinal);
        for (int i = 0; i < buffer.Words.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            wordCodes.Add(buffer.Words[i], i);
        }
        for (int i = 0; i < pattern.Length; i++)
        {
            if (slots.Contains(i)) code[i] = -1;
            else if (wordCodes.TryGetValue(pattern[i],out int id)) code[i] = id;
            else return [];
        }
        var flags = CandidateFlags(buffer, include, ct);
        var starts = nodes is null ? new byte[tokens.Count-code.Length+1] : NodeStartMask(tokens,code.Length,nodes,query.NodePosition,ct);
        if (nodes is null) Array.Fill(starts,(byte)1);
        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        try
        {
            fixed (uint* words = buffer.Ids)
            fixed (int* sentences = buffer.Sentences)
            fixed (byte* allowed = flags, output = starts)
            fixed (long* p = code)
                CheckLookup(LookupApi.Sequences(words,sentences,allowed,tokens.Count,p,code.Length,(byte)(respect?1:0),output,
                    handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle)),ct);
        }
        finally { if (handle.IsAllocated) handle.Free(); }
        var results = new List<TextMatch>();
        for (int i = 0; i < starts.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            if (starts[i] == 0) continue;
            if (results.Count >= query.Search.MaxMatches) throw new InvalidOperationException(global::WordZ.Core.CoreText.Text(
                "命中超过 {0:N0} 条，请缩小检索范围。","More than {0:N0} matches. Narrow the search scope.",query.Search.MaxMatches));
            results.Add(new(document.Id,document.Name,tokens[i].Start,tokens[i+code.Length-1].End-tokens[i].Start,i,code.Length));
        }
        return results;
    }

    private static unsafe byte[] LookupContext(int[] sentences, IReadOnlyList<TextMatch> nodes, byte[] flags, int left, int right, bool respect, CancellationToken ct)
    {
        var result = new byte[nodes.Count];
        if (nodes.Count == 0 || sentences.Length == 0) return result;
        var spans = new NativeTokenBounds[nodes.Count];
        for (int i = 0; i < spans.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            spans[i] = new() { Start = nodes[i].TokenIndex, End = nodes[i].TokenIndex + nodes[i].TokenLength };
        }
        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        try
        {
            fixed (int* s = sentences)
            fixed (NativeTokenBounds* n = spans)
            fixed (byte* f = flags, dst = result)
                CheckLookup(LookupApi.Context(s,f,sentences.Length,n,nodes.Count,left,right,(byte)(respect?1:0),dst,
                    handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null,GCHandle.ToIntPtr(handle)),ct);
        }
        finally { if (handle.IsAllocated) handle.Free(); }
        return result;
    }
}
