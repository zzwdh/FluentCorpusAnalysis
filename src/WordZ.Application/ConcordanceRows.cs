using System.Collections;
using System.Globalization;
using WordZ.Core.Analysis;

namespace WordZ.Workflows;

/// <summary>Frozen row order and source data; rows may be materialized on demand.</summary>
public interface IImmutableResultRows : IReadOnlyList<ResultRow> { }

public sealed class ConcordanceRows : IImmutableResultRows
{
    private readonly ConcordanceSnapshot _snapshot;
    private readonly ResearchConcordanceQuery _query;
    private readonly int[]? _order;
    private ConcordanceRows(ConcordanceSnapshot snapshot, ResearchConcordanceQuery query, int[]? order)
        => (_snapshot, _query, _order) = (snapshot, query, order);

    public ConcordanceRows(ConcordanceSnapshot snapshot, ResearchConcordanceQuery query)
        : this(snapshot, AnalysisOptionsSnapshot.Concordance(query), null) { }

    public TextDocument Source(string id) => _snapshot.Source(id);
    public int Count => _order?.Length ?? _snapshot.Count;
    public ConcordanceOccurrence At(int i) => _snapshot[_order is null ? i : _order[i]];

    public ResultRow this[int i]
    {
        get
        {
            var h = At(i);
            var left = new string[h.LeftWords];
            for (int k = 0; k < left.Length; k++) left[k] = h.Word(-k - 1);
            var right = new string[h.RightWords];
            for (int k = 0; k < right.Length; k++) right[k] = h.Word(k + 1);
            return new([h.DocumentName, h.Text(1).ToString(), h.Text(2).ToString(), h.Text(3).ToString(), h.Start + 1],
                h.DocumentId, h.Start, h.Length, Lookup: _query, Kwic: new(left, right));
        }
    }

    internal IReadOnlyList<object?> Export(int i, int[] columns)
    {
        var h = At(i);
        var cells = new object?[columns.Length];
        for (int c = 0; c < cells.Length; c++) cells[c] = columns[c] == 4 ? h.Start + 1 : h.Text(columns[c]).ToString();
        return cells;
    }

    public ConcordanceRows View(string? filter, IReadOnlyList<int> displayed, int sortColumn, bool sortDescending,
        IReadOnlyList<string> contextKeys, bool contextDescending, Func<ConcordanceOccurrence, bool>? policy = null)
    {
        bool hasFilter = !string.IsNullOrWhiteSpace(filter);
        var keys = contextKeys.Where(k => k != "none").ToArray();
        if (!hasFilter && policy is null && sortColumn < 0 && keys.Length == 0) return this;
        var order = new List<int>(Count);
        for (int i = 0; i < Count; i++)
        {
            int id = _order is null ? i : _order[i];
            var hit = _snapshot[id];
            if (policy?.Invoke(hit) == false) continue;
            if (hasFilter && !Contains(hit, displayed, filter!)) continue;
            order.Add(id);
        }
        var ids = order.ToArray();
        if (ids.Length > 1 && (sortColumn >= 0 || keys.Length > 0))
        {
            var ranks = new ConcordanceRank[ids.Length];
            for (int i = 0; i < ids.Length; i++) ranks[i].Row = i;
            if (sortColumn == 4)
                for (int i = 0; i < ids.Length; i++) ranks[i].First = _snapshot[ids[i]].Start;
            else if (sortColumn >= 0)
                RankStrings(0, h => h.Text(sortColumn).ToString(), StringComparer.CurrentCultureIgnoreCase);
            else
            {
                for (int k = 0; k < keys.Length; k++)
                {
                    string key = keys[k];
                    int offset = key == "hit" ? 0 : int.Parse(key.AsSpan(1)) * (key[0] == 'L' ? -1 : 1);
                    RankStrings(k, h => offset == 0 ? h.Text(2).ToString() : h.Word(offset), StringComparer.CurrentCultureIgnoreCase);
                }
                RankStrings(3, h => h.DocumentId, StringComparer.Ordinal);
                for (int i = 0; i < ids.Length; i++) ranks[i].Start = _snapshot[ids[i]].Start;
            }
            _snapshot.Sort(ranks, sortColumn >= 0 ? sortDescending : contextDescending);
            var sorted = new int[ids.Length];
            for (int i = 0; i < sorted.Length; i++) sorted[i] = ids[ranks[i].Row];
            ids = sorted;

            // Rank distinct strings with the same culture as the desktop. Rust can
            // then sort fixed-width records without copying text across the ABI.
            void RankStrings(int field, Func<ConcordanceOccurrence,string> selector, StringComparer comparer)
            {
                var dictionary = new Dictionary<string,int>(StringComparer.Ordinal);
                var codes = new int[ids.Length];
                for (int i = 0; i < codes.Length; i++)
                {
                    string value = selector(_snapshot[ids[i]]);
                    if (!dictionary.TryGetValue(value, out int code)) dictionary.Add(value, code = dictionary.Count);
                    codes[i] = code;
                }
                var words = dictionary.Keys.ToArray();
                Array.Sort(words, comparer);
                var values = new int[words.Length];
                int rank = 0;
                for (int i = 0; i < words.Length; i++)
                {
                    if (i > 0 && !comparer.Equals(words[i-1], words[i])) rank++;
                    values[dictionary[words[i]]] = rank;
                }
                for (int i = 0; i < codes.Length; i++)
                {
                    int value = values[codes[i]];
                    switch (field)
                    {
                        case 0: ranks[i].First = value; break;
                        case 1: ranks[i].Second = value; break;
                        case 2: ranks[i].Third = value; break;
                        case 3: ranks[i].Document = value; break;
                        default: throw new ArgumentOutOfRangeException(nameof(field));
                    }
                }
            }
        }
        return new(_snapshot, _query, ids);
    }

    private static bool Contains(ConcordanceOccurrence h, IReadOnlyList<int> columns, string filter)
    {
        foreach (int col in columns)
        {
            if (col == 4)
            {
                if ((h.Start + 1).ToString(CultureInfo.CurrentCulture).Contains(filter, StringComparison.CurrentCultureIgnoreCase)) return true;
            }
            else if (h.Text(col).Contains(filter, StringComparison.CurrentCultureIgnoreCase)) return true;
        }
        return false;
    }
    public IEnumerator<ResultRow> GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
