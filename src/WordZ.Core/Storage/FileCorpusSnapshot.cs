using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using WordZ.Core.Analysis;

namespace WordZ.Core.Storage;

/// <summary>Stable UTF-16 document versions. Views share the delete-on-close handle and never pin the library WAL.</summary>
public sealed class FileCorpusSnapshot : IReadOnlyList<TextDocument>
{
    private sealed record Entry(SafeFileHandle Handle, string Id, string Name, long Offset, int Length)
    {
        // The token cache can already own this string. Reuse its identity without retaining the corpus in RAM.
        public WeakReference<string>? CachedText;
    }
    private readonly Entry[] _entries;
    private FileCorpusSnapshot(Entry[] entries) => _entries = entries;

    public static FileCorpusSnapshot Capture(CorpusRepository library, IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        using var snapshot = library.OpenReadSnapshot(ct);
        return Capture(snapshot.ReadInOrder(ids, ct).Select(d => new TextDocument(d.Id.ToString(CultureInfo.InvariantCulture), d.Name, d.Text)), ct);
    }

    public static FileCorpusSnapshot Capture(IEnumerable<TextDocument> documents, CancellationToken ct = default)
    {
        var path = Path.Combine(Path.GetTempPath(), "fluent-corpus-" + Guid.NewGuid().ToString("N") + ".snapshot");
        var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete,
            FileOptions.RandomAccess | FileOptions.DeleteOnClose);
        try
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var entries = new List<Entry>();
            long offset = 0;
            foreach (var doc in documents)
            {
                ct.ThrowIfCancellationRequested();
                if (!ids.Add(doc.Id)) continue;
                entries.Add(new(handle, doc.Id, doc.Name, offset, doc.Text.Length));
                var remaining = MemoryMarshal.AsBytes(doc.Text.AsSpan());
                while (!remaining.IsEmpty)
                {
                    ct.ThrowIfCancellationRequested();
                    int count = Math.Min(remaining.Length, 1024 * 1024);
                    RandomAccess.Write(handle, remaining[..count], offset);
                    offset += count;
                    remaining = remaining[count..];
                }
            }
            ct.ThrowIfCancellationRequested();
            if (entries.Count == 0) handle.Dispose();
            return new(entries.ToArray());
        }
        catch { handle.Dispose(); throw; }
    }

    public int Count => _entries.Length;
    public string GetId(int index) => _entries[index].Id;
    public string GetName(int index) => _entries[index].Name;
    public int GetTextLength(int index) => _entries[index].Length;
    public FileCorpusSnapshot SelectIds(IReadOnlySet<string> ids) => new(_entries.Where(e => ids.Contains(e.Id)).ToArray());
    public FileCorpusSnapshot SelectOrdered(IEnumerable<long> ids)
    {
        var byId = _entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        return new(ids.Distinct().Select(id => id.ToString(CultureInfo.InvariantCulture)).Where(byId.ContainsKey).Select(id => byId[id]).ToArray());
    }
    public FileCorpusSnapshot Union(FileCorpusSnapshot other) => new(_entries.Concat(other._entries).DistinctBy(e => e.Id).ToArray());
    public long CharacterCount => _entries.Sum(e => (long)e.Length);
    public TextDocument this[int index] => Read(index, default);
    public TextDocument Read(int index, CancellationToken ct)
    {
        var entry = _entries[index];
        ct.ThrowIfCancellationRequested();
        var weak = Volatile.Read(ref entry.CachedText);
        if (weak is null || !weak.TryGetTarget(out var text))
        {
            text = ReadTextRange(index, 0, entry.Length, ct);
            Volatile.Write(ref entry.CachedText, new(text));
        }
        return new(entry.Id, entry.Name, text);
    }
    public string ReadTextRange(int index, int start, int length, CancellationToken ct = default)
    {
        var entry = _entries[index];
        if (start < 0 || length < 0 || start > entry.Length - length) throw new ArgumentOutOfRangeException(nameof(start));
        ct.ThrowIfCancellationRequested();
        if (Volatile.Read(ref entry.CachedText) is { } weak && weak.TryGetTarget(out var cached))
            return cached.Substring(start, length);
        return string.Create(length, (entry, ct, start), static (chars, state) =>
        {
            var bytes = MemoryMarshal.AsBytes(chars);
            long offset = state.entry.Offset + 2L * state.start;
            while (!bytes.IsEmpty)
            {
                state.ct.ThrowIfCancellationRequested();
                int read = RandomAccess.Read(state.entry.Handle, bytes[..Math.Min(bytes.Length, 1024 * 1024)], offset);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
                bytes = bytes[read..];
            }
        });
    }
    public IEnumerator<TextDocument> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
