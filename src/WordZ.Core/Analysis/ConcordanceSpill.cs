using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace WordZ.Core.Analysis;

/// <summary>Append-only while calculating, read-only for all published views and exports.
/// The mapping is shared by all blocks. The file is deleted on final handle close.</summary>
internal sealed class ConcordanceSpill : IDisposable
{
    private readonly FileStream _stream = new(Path.Combine(Path.GetTempPath(), $"kwic-{Guid.NewGuid():N}.hits"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, 64 * 1024,
        FileOptions.RandomAccess | FileOptions.DeleteOnClose);
    private MemoryMappedViewAccessor? _view;

    internal sealed class Block(ConcordanceSpill file, long hitsAt, long wordsAt)
    {
        // A small direct-mapped cache avoids repeated string decoding of common context words.
        private sealed record WordEntry(long Position, string Value);
        private WordEntry?[]? _cache;
        internal ConcordanceSpan Hit(int index) => file.Read<ConcordanceSpan>(hitsAt + (long)index * Unsafe.SizeOf<ConcordanceSpan>());

        internal string Word(int index)
        {
            long pos = file.Read<long>(wordsAt + (long)index * sizeof(long));
            var cache = LazyInitializer.EnsureInitialized(ref _cache, static () => new WordEntry?[64]);
            ref var slot = ref cache[(int)((pos >> 1) & 63)];
            var old = Volatile.Read(ref slot);
            if (old?.Position == pos) return old.Value;
            string value = file.ReadWord(pos);
            if (value.Length <= 100) Volatile.Write(ref slot, new(pos, value));
            return value;
        }
    }

    internal Block Store(ConcordanceSpan[] hits, string[] words, CancellationToken ct)
    {
        var hitPosition = _stream.Position;
        Write(MemoryMarshal.AsBytes(hits.AsSpan()), ct);
        var positions = new long[words.Length];
        var known = new Dictionary<string,long>(StringComparer.Ordinal);
        using var writer = new BinaryWriter(_stream, System.Text.Encoding.UTF8, leaveOpen: true);
        for (int i = 0; i < words.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            string word = words[i];
            if (!known.TryGetValue(word, out long pos))
            {
                pos = _stream.Position;
                writer.Write(word.Length);
                Write(MemoryMarshal.AsBytes(word.AsSpan()), ct);
                if (known.Count < 4096) known.Add(word, pos);
            }
            positions[i] = pos;
        }
        long wordPosition = _stream.Position;
        Write(MemoryMarshal.AsBytes(positions.AsSpan()), ct);
        return new(this, hitPosition, wordPosition);
    }

    private void Write(ReadOnlySpan<byte> bytes, CancellationToken ct)
    {
        while (!bytes.IsEmpty)
        {
            ct.ThrowIfCancellationRequested();
            int n = Math.Min(bytes.Length, 1024 * 1024);
            _stream.Write(bytes[..n]);
            bytes = bytes[n..];
        }
    }

    internal void Seal()
    {
        _stream.Flush();
        using var map = MemoryMappedFile.CreateFromFile(_stream, null, 0, MemoryMappedFileAccess.Read,
            HandleInheritability.None, leaveOpen: true);
        _view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
    }

    private unsafe T Read<T>(long position) where T : unmanaged
    {
        var view = _view!;
        byte* data = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
        try { return Unsafe.ReadUnaligned<T>(data + view.PointerOffset + position); }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    private unsafe string ReadWord(long position)
    {
        var view = _view!;
        byte* data = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
        try
        {
            var address = data + view.PointerOffset + position;
            int length = Unsafe.ReadUnaligned<int>(address);
            return new string((char*)(address + sizeof(int)), 0, length);
        }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    public void Dispose() { _view?.Dispose(); _stream.Dispose(); }
}
