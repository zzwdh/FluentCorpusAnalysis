using System.Runtime.InteropServices;

namespace WordZ.Core.Analysis;

/// <summary>Bindings for ABI v5 of the per-document Rust fixed N-gram counter.</summary>
internal static unsafe class RustFixedNGrams
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Row
    {
        public uint First, Second, Third, Fourth, Fifth;
        public int SentenceRange;
        public long Frequency;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Result
    {
        public Row* Rows;
        public nuint Count;
        public long Population;
    }

    private static class Api
    {
        internal static readonly delegate* unmanaged[Cdecl]<uint*, int*, byte*, nuint, byte, byte, delegate* unmanaged[Cdecl]<nint, int>, nint, Result*, int> Count =
            (delegate* unmanaged[Cdecl]<uint*, int*, byte*, nuint, byte, byte, delegate* unmanaged[Cdecl]<nint, int>, nint, Result*, int>)NativeAnalysisEngine.Export("fca_count_ngrams");
        internal static readonly delegate* unmanaged[Cdecl]<Result*, void> Free =
            (delegate* unmanaged[Cdecl]<Result*, void>)NativeAnalysisEngine.Export("fca_free_ngrams");
    }
    internal static bool ShouldUse(FixedNGramBackend backend, IReadOnlyList<TextDocument> documents)
    {
        if (backend == FixedNGramBackend.Managed) return false;
        if (backend == FixedNGramBackend.Auto)
        {
            // Tiny corpora finish faster in the managed loop. Stop counting as
            // soon as the native path can amortize its setup cost.
            int remainingCharacters = 1024;
            foreach (var document in documents)
            {
                remainingCharacters -= document.Text.Length;
                if (remainingCharacters <= 0) break;
            }
            if (remainingCharacters > 0) return false;
        }
        return NativeAnalysisEngine.ShouldUse(backend == FixedNGramBackend.Rust ? AnalysisBackend.Rust : AnalysisBackend.Auto);
    }

    internal static (Row[] Rows, long Population) Count(uint[] ids, int[] sentences, byte[] allowed,
        int width, bool respectSentences, CancellationToken cancellationToken)
    {

        var handle = cancellationToken.CanBeCanceled ? GCHandle.Alloc(cancellationToken) : default;
        Result result = default;
        try
        {
            int status;
            fixed (uint* tokenIds = ids)
            fixed (int* sentenceIds = sentences)
            fixed (byte* accepted = allowed)
            {
                status = Api.Count(tokenIds, sentenceIds, accepted, (nuint)ids.Length, (byte)width, respectSentences ? (byte)1 : (byte)0,
                    handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle), &result);
            }
            if (status == 1) throw new OperationCanceledException(cancellationToken);
            if (status != 0) throw new InvalidOperationException($"The Rust fixed N-gram counter failed (status {status}).");
            cancellationToken.ThrowIfCancellationRequested();
            if (result.Count > (nuint)Math.Max(0, ids.Length - width + 1) || (result.Count != 0 && result.Rows is null))
                throw new InvalidDataException("The native fixed N-gram result has an invalid size.");
            // Native ownership ends here, even if the managed copy fails.
            return (new ReadOnlySpan<Row>(result.Rows, (int)result.Count).ToArray(), result.Population);
        }
        finally
        {
            Api.Free(&result);
            if (handle.IsAllocated) handle.Free();
        }
    }
}
