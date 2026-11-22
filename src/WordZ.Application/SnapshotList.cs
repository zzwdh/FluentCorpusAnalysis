using System.Collections;

namespace WordZ.Workflows;

/// <summary>Owned storage: unlike a wrapper over an arbitrary caller list, this cannot change underneath a result.</summary>
internal sealed class SnapshotList<T> : IReadOnlyList<T>
{
    private readonly T[] _items;
    private SnapshotList(IEnumerable<T> items) => _items = items.ToArray();
    public static SnapshotList<T> Capture(IEnumerable<T> items) => items as SnapshotList<T> ?? new(items);
    public int Count => _items.Length;
    public T this[int index] => _items[index];
    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
