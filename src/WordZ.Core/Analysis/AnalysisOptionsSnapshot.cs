using System.Collections.Frozen;
using System.Collections.ObjectModel;

namespace WordZ.Core.Analysis;

/// <summary>
/// Takes ownership of the collection values used by a queued analysis. Strings and records retain
/// their original case and normalization; the engine continues to apply its explicit lexical rules.
/// Standard hash/sorted collection comparers are retained. Other read-only collection implementations
/// are copied by their enumerated entries using ordinal keys, as the analysis rules themselves do.
/// Callers must not modify input collections while a snapshot is being taken.
/// </summary>
public static class AnalysisOptionsSnapshot
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TokenizationOptions, object> OwnedTokenizations = new();

    public static TokenizationOptions Tokenization(TokenizationOptions? options = null)
    {
        options ??= new();
        if (OwnedTokenizations.TryGetValue(options, out _)) return options;
        var snapshot = options with
        {
            Stopwords = CopySet(options.Stopwords),
            HeadwordMap = CopyMap(options.HeadwordMap),
            CustomChineseWords = options.CustomChineseWords is null ? null : Array.AsReadOnly(options.CustomChineseWords.ToArray()),
            StopwordLists = CopyLists(options.StopwordLists),
            AllowwordLists = CopyLists(options.AllowwordLists)
        };
        OwnedTokenizations.Add(snapshot, new object());
        return snapshot;
    }

    public static SearchOptions Search(SearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        // A search without an advanced plan contains only immutable scalar values.
        if (options.Advanced is not { } plan) return options;
        ArgumentNullException.ThrowIfNull(plan.Queries);
        ArgumentNullException.ThrowIfNull(plan.ContextConditions);
        if (plan.Queries is OwnedList<SearchOptions> && plan.ContextConditions is OwnedList<ContextCondition>) return options;
        var queries = plan.Queries as OwnedList<SearchOptions> ?? new(plan.Queries.Select(CopyChildSearch));
        var conditions = plan.ContextConditions as OwnedList<ContextCondition> ?? new(plan.ContextConditions.Select(condition =>
        {
            ArgumentNullException.ThrowIfNull(condition);
            return condition with { Search = CopyChildSearch(condition.Search) };
        }));
        return options with
        {
            Advanced = plan with { Queries = queries, ContextConditions = conditions }
        };
    }

    public static ResearchConcordanceQuery Concordance(ResearchConcordanceQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var search = Search(query.Search);
        var sequence = query.SequenceTokens is null ? null : query.SequenceTokens as OwnedList<string> ?? new(query.SequenceTokens);
        var slots = query.OpenSlotPositions is null ? null : query.OpenSlotPositions as OwnedList<int> ?? new(query.OpenSlotPositions);
        if (ReferenceEquals(search, query.Search) && ReferenceEquals(sequence, query.SequenceTokens) && ReferenceEquals(slots, query.OpenSlotPositions)) return query;
        return query with
        {
            Search = search,
            SequenceTokens = sequence,
            OpenSlotPositions = slots
        };
    }

    private static SearchOptions CopyChildSearch(SearchOptions query)
    {
        ArgumentNullException.ThrowIfNull(query);
        // Advanced children are already rejected by the analysis API. Reject here as well, so a
        // malformed cyclic request cannot make snapshot creation recurse indefinitely.
        if (query.Advanced is not null)
            throw new ArgumentException(CoreText.Text("高级查询不能嵌套。", "Advanced queries cannot be nested."), nameof(query));
        return query with { };
    }

    // Recognize only storage allocated here. A general ReadOnlyCollection can still wrap an
    // array that its caller can change, so it must not be treated as an owned snapshot.
    private sealed class OwnedList<T>(IEnumerable<T> values) : ReadOnlyCollection<T>(values.ToArray()) { }

    private static IReadOnlyList<IReadOnlySet<string>>? CopyLists(IReadOnlyList<IReadOnlySet<string>>? lists)
        => lists is null ? null : Array.AsReadOnly(lists.Select(list => CopySet(list)!).ToArray());

    private static IReadOnlySet<string>? CopySet(IReadOnlySet<string>? source) => source is null ? null :
        new SetSnapshot(source switch
        {
            SetSnapshot snapshot => snapshot,
            HashSet<string> hash => new HashSet<string>(hash, hash.Comparer),
            SortedSet<string> sorted => new SortedSet<string>(sorted, sorted.Comparer),
            FrozenSet<string> frozen => frozen,
            _ => new HashSet<string>(source, StringComparer.Ordinal)
        });

    private static IReadOnlyDictionary<string, string>? CopyMap(IReadOnlyDictionary<string, string>? source) => source switch
    {
        null => null,
        MapSnapshot snapshot => snapshot,
        FrozenDictionary<string, string> frozen => frozen,
        Dictionary<string, string> hash => new MapSnapshot(new Dictionary<string, string>(hash, hash.Comparer)),
        SortedDictionary<string, string> sorted => new MapSnapshot(new SortedDictionary<string, string>(sorted, sorted.Comparer)),
        SortedList<string, string> sorted => new MapSnapshot(new SortedList<string, string>(sorted, sorted.Comparer)),
        _ => new MapSnapshot(source.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal))
    };

    private sealed class SetSnapshot(IReadOnlySet<string> values) : IReadOnlySet<string>
    {
        public int Count => values.Count;
        public bool Contains(string item) => values.Contains(item);
        public bool IsProperSubsetOf(IEnumerable<string> other) => values.IsProperSubsetOf(other);
        public bool IsProperSupersetOf(IEnumerable<string> other) => values.IsProperSupersetOf(other);
        public bool IsSubsetOf(IEnumerable<string> other) => values.IsSubsetOf(other);
        public bool IsSupersetOf(IEnumerable<string> other) => values.IsSupersetOf(other);
        public bool Overlaps(IEnumerable<string> other) => values.Overlaps(other);
        public bool SetEquals(IEnumerable<string> other) => values.SetEquals(other);
        public IEnumerator<string> GetEnumerator() => values.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class MapSnapshot(IReadOnlyDictionary<string, string> values) : IReadOnlyDictionary<string, string>
    {
        public int Count => values.Count;
        public IEnumerable<string> Keys => values.Keys;
        public IEnumerable<string> Values => values.Values;
        public string this[string key] => values[key];
        public bool ContainsKey(string key) => values.ContainsKey(key);
        public bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => values.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
