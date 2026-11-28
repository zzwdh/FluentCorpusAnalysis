using System.Runtime.InteropServices;

namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSequenceGroup { public int Start, Pattern, Frequency, Sentences; }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct NativeSequenceResult
    {
        public NativeSequenceGroup* Patterns;
        public nuint PatternCount;
        public NativeSequenceGroup* Phrases;
        public nuint PhraseCount;
        public long Population;
    }

    private static unsafe class SequenceApi
    {
        internal static readonly delegate* unmanaged[Cdecl]<uint*, int*, byte*, nuint, nuint, byte*, byte*, byte,
            delegate* unmanaged[Cdecl]<nint, int>, nint, NativeSequenceResult*, int> Count =
            (delegate* unmanaged[Cdecl]<uint*, int*, byte*, nuint, nuint, byte*, byte*, byte,
            delegate* unmanaged[Cdecl]<nint, int>, nint, NativeSequenceResult*, int>)NativeAnalysisEngine.Export("fca_sequences");
        internal static readonly delegate* unmanaged[Cdecl]<NativeSequenceResult*, void> Free =
            (delegate* unmanaged[Cdecl]<NativeSequenceResult*, void>)NativeAnalysisEngine.Export("fca_free_sequences");
    }

    private static byte[] CandidateFlags(NativeTokenBuffer buffer, Func<string, bool> include, CancellationToken ct)
    {
        var wordFlags = new byte[buffer.Words.Length];
        for (int i = 0; i < wordFlags.Length; i++) { if ((i & 4095) == 0) ct.ThrowIfCancellationRequested(); wordFlags[i] = include(buffer.Words[i]) ? (byte)1 : (byte)0; }
        var allowed = GC.AllocateUninitializedArray<byte>(buffer.Ids.Length);
        for (int i = 0; i < allowed.Length; i++) { if ((i & 4095) == 0) ct.ThrowIfCancellationRequested(); allowed[i] = wordFlags[buffer.Ids[i]]; }
        return allowed;
    }

    private static unsafe SequencePartial NativeSequences(IReadOnlyList<AnalysisToken> tokens, IReadOnlyList<TextMatch>? matches,
        int width, ClusterNodePosition position, int[] slots, TokenizationOptions options, Func<string, bool> include, CancellationToken ct)
    {
        var results = new Dictionary<string, ResearchSequenceCounter>(StringComparer.Ordinal);
        if (tokens.Count < width || matches is { Count: 0 }) return new(results, 0);
        var buffer = NativeTokenBuffer.Encode(tokens, ct);
        var flags = CandidateFlags(buffer, include, ct);
        var mask = new byte[width];
        foreach (var slot in slots) mask[slot] = 1;
        var opportunities = tokens.Count - width + 1;
        var starts = matches is null ? null : NodeStartMask(tokens, width, matches, position, ct);
        string[] Terms(int start)
        {
            var terms = new string[width];
            for (int i = 0; i < terms.Length; i++) terms[i] = tokens[start + i].Normalized;
            return terms;
        }

        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        NativeSequenceResult result = default;
        try
        {
            fixed (uint* ids = buffer.Ids)
            fixed (int* sentences = buffer.Sentences)
            fixed (byte* allowed = flags, slotMask = mask, startMask = starts)
            {
                int status = SequenceApi.Count(ids, sentences, allowed, (nuint)tokens.Count, (nuint)width, slotMask, startMask,
                    options.RespectSentenceBoundaries ? (byte)1 : (byte)0,
                    handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle), &result);
                if (status == 1) throw new OperationCanceledException(ct);
                if (status != 0) throw new InvalidOperationException($"Rust sequence counter returned {status}.");
            }
            if (result.PatternCount > (nuint)opportunities || result.PhraseCount > (nuint)opportunities)
                throw new InvalidDataException("Invalid native sequence result count.");
            var counters = new ResearchSequenceCounter[(int)result.PatternCount];
            for (int i = 0; i < counters.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var row = result.Patterns[i];
                var terms = Terms(row.Start);
                foreach (int slot in slots) terms[slot] = "*";
                var counter = new ResearchSequenceCounter(terms, slots);
                counter.SetDocumentTotals(row.Frequency, row.Sentences);
                results.Add(TokenSequence.Key(terms), counters[i] = counter);
            }
            for (int i = 0; i < (int)result.PhraseCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                var row = result.Phrases[i];
                counters[row.Pattern].AddDocumentVariant(Terms(row.Start), row.Frequency);
            }
            return new(results, result.Population);
        }
        finally
        {
            SequenceApi.Free(&result);
            if (handle.IsAllocated) handle.Free();
        }
    }
}
