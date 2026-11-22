using System.Collections;

namespace WordZ.Workflows;

/// <summary>Task snapshots ordered by their latest capture, independent of dictionary slot reuse.</summary>
public sealed class RecentTaskMap<T> : IReadOnlyDictionary<string, T>
{
    private readonly Dictionary<string, (T Value, LinkedListNode<string> Node)> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _order = new();

    public T this[string key]
    {
        get => _entries[key].Value;
        set
        {
            if (_entries.TryGetValue(key, out var previous)) _order.Remove(previous.Node);
            _entries[key] = (value, _order.AddLast(key));
        }
    }
    public int Count => _entries.Count;
    public IEnumerable<string> Keys => _order.Select(key => key);
    public IEnumerable<T> Values => _order.Select(key => _entries[key].Value);
    public bool ContainsKey(string key) => _entries.ContainsKey(key);
    public bool TryGetValue(string key, out T value)
    {
        if (_entries.TryGetValue(key, out var entry)) { value = entry.Value; return true; }
        value = default!; return false;
    }
    public bool Remove(string key)
    {
        if (!_entries.Remove(key, out var entry)) return false;
        _order.Remove(entry.Node); return true;
    }
    public void Clear() { _entries.Clear(); _order.Clear(); }
    public IEnumerator<KeyValuePair<string, T>> GetEnumerator()
        => _order.Select(key => new KeyValuePair<string, T>(key, _entries[key].Value)).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
