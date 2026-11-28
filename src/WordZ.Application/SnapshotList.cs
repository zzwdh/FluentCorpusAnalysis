using System.Collections;

namespace WordZ.Workflows;

/// <summary>Owned storage: unlike a wrapper over an arbitrary caller list, this cannot change underneath a result.</summary>
internal sealed class SnapshotList<T> : IReadOnlyList<T>
{
    private readonly T[] _items;
    private SnapshotList(IEnumerable<T> items) => _items = items.ToArray();
    public static IReadOnlyList<T> Capture(IEnumerable<T> items) =>
        items is WordZ.Core.Storage.FileCorpusSnapshot && items is IReadOnlyList<T> disk ? disk : items as SnapshotList<T> ?? new SnapshotList<T>(items);
    public int Count => _items.Length;
    public T this[int index] => _items[index];
    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
