namespace WordZ.Core.Analysis;

public enum QueryCombination { All, Any }

/// <summary>
/// A predicate on single-token context items, outside the node itself. Left/right are token counts.
/// Exclude negates this predicate before the selected All/Any combination is applied.
/// </summary>
public sealed record ContextCondition(SearchOptions Search, int LeftWindow = 5, int RightWindow = 5,
    bool Exclude = false);

/// <summary>
/// Alternative node queries are ORed with the nonempty primary search. Identical source spans count
/// once. Context conditions operate on that union, using token windows and the current sentence policy.
/// Nested advanced plans are rejected. This model contains no arbitrary SQL execution.
/// </summary>
public sealed record AdvancedQueryPlan(IReadOnlyList<SearchOptions> Queries,
    IReadOnlyList<ContextCondition> ContextConditions, QueryCombination Combination = QueryCombination.All)
{
    public const int MaximumQueries = 256;
    public const int MaximumConditions = 64;
}
