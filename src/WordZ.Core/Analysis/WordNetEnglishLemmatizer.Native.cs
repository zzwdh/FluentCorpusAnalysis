using System.Runtime.InteropServices;
using System.Text;

namespace WordZ.Core.Analysis;

public sealed partial class WordNetEnglishLemmatizer
{
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ByteBlock { public byte* Data; public nuint Length; }

    private static unsafe class NativeWordNet
    {
        internal static readonly delegate* unmanaged[Cdecl]<char*, int, ByteBlock*, int> Lookup =
            (delegate* unmanaged[Cdecl]<char*, int, ByteBlock*, int>)NativeAnalysisEngine.Export("fca_wordnet_lemma");
    }

    private const int CacheSize = 1024;
    private const int MaxCachedLength = 64;
    private CacheSlot[]? _nativeCache;

    private sealed record CachedLemma(string Word, string Lemma);
    private struct CacheSlot
    {
        internal CachedLemma? Entry;
        internal int PendingHash;
    }

    private string NativeLemma(string lower)
    {
        if (lower.Length > MaxCachedLength) return LookupNativeLemma(lower);
        var cache = LazyInitializer.EnsureInitialized(ref _nativeCache, static () => new CacheSlot[CacheSize]);
        int hash = lower.GetHashCode(StringComparison.Ordinal);
        ref var slot = ref cache[hash & (CacheSize - 1)];
        var cached = Volatile.Read(ref slot.Entry);
        if (cached is not null && string.Equals(cached.Word, lower, StringComparison.Ordinal)) return cached.Lemma;

        var lemma = LookupNativeLemma(lower);
        // A single new word does not evict an occupied slot during a high-diversity scan.
        if (cached is null || Volatile.Read(ref slot.PendingHash) == hash)
        {
            if (lemma.Length <= MaxCachedLength) Volatile.Write(ref slot.Entry, new CachedLemma(lower, lemma));
        }
        else Volatile.Write(ref slot.PendingHash, hash);
        return lemma;
    }

    private static unsafe string LookupNativeLemma(string lower)
    {
        ByteBlock result = default;
        fixed (char* word = lower)
        {
            int status = NativeWordNet.Lookup(word, lower.Length, &result);
            if (status != 0) throw new InvalidOperationException($"Rust WordNet lookup failed ({status}).");
        }
        return result.Length == 0 ? lower : Encoding.UTF8.GetString(result.Data, checked((int)result.Length));
    }
}
