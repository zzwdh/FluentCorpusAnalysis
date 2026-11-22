namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    private IReadOnlyList<TextMatch> SearchAdvancedCore(TextDocument document, IReadOnlyList<AnalysisToken> tokens,
        SearchOptions search, TokenizationOptions tokenization, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var plan = search.Advanced ?? throw new ArgumentException(global::WordZ.Core.CoreText.Text("缺少高级查询条件。", "Advanced query conditions are missing."), nameof(search));
        ValidateAdvancedPlan(plan, search, tokenization, cancellationToken);
        var nodes = new Dictionary<(int Start, int Length), TextMatch>();
        var queries = new List<SearchOptions>(plan.Queries.Count + 1);
        if (!string.IsNullOrWhiteSpace(search.Query)) queries.Add(search with { Advanced = null });
        queries.AddRange(plan.Queries);
        foreach (var query in queries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The entire union has the parent's explicit cap, rather than one cap per list item.
            foreach (var hit in SearchCore(document, tokens, query with { MaxMatches = search.MaxMatches, Advanced = null }, tokenization, cancellationToken))
            {
                if (nodes.TryAdd((hit.Start, hit.Length), hit) && nodes.Count > search.MaxMatches)
                    throw new InvalidOperationException(global::WordZ.Core.CoreText.Text("命中超过 {0:N0} 条，请缩小检索范围。", "More than {0:N0} matches. Narrow the search scope.", search.MaxMatches));
            }
        }
        var ordered = nodes.Values.OrderBy(hit => hit.Start).ThenBy(hit => hit.Length).ToArray();
        if (plan.ContextConditions.Count == 0 || ordered.Length == 0) return ordered;
        var contexts = new List<(ContextCondition Condition, IReadOnlyList<TextMatch> Matches)>();
        foreach (var condition in plan.ContextConditions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Search the whole original document once per context condition, then test source-token
            // windows. A regex may match part of a token, but a context span cannot cross tokens.
            var matches = SearchCore(document, tokens, condition.Search with { Advanced = null }, tokenization, cancellationToken)
                .Where(hit => hit.TokenIndex >= 0 && hit.TokenLength == 1).ToArray();
            contexts.Add((condition, matches));
        }
        var selected = new List<TextMatch>();
        foreach (var node in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool Predicate((ContextCondition Condition, IReadOnlyList<TextMatch> Matches) context)
            {
                var present = HasContext(tokens, node, context.Condition, context.Matches, tokenization, cancellationToken);
                return context.Condition.Exclude ? !present : present;
            }
            var accepted = plan.Combination == QueryCombination.All ? contexts.All(Predicate) : contexts.Any(Predicate);
            if (accepted) selected.Add(node);
        }
        return selected;
    }

    private void ValidateAdvancedPlan(AdvancedQueryPlan plan, SearchOptions primary, TokenizationOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan.Queries);
        ArgumentNullException.ThrowIfNull(plan.ContextConditions);
        if (!Enum.IsDefined(plan.Combination)) throw new ArgumentOutOfRangeException(nameof(plan), global::WordZ.Core.CoreText.Text("未知的查询组合方式。", "Unknown query combination mode."));
        if (primary.RegexTimeoutMilliseconds is < 1 or > 60_000 || primary.MaxMatches is < 1 or > 10_000_000)
            throw new ArgumentOutOfRangeException(nameof(primary));
        if (plan.Queries.Count > AdvancedQueryPlan.MaximumQueries || plan.ContextConditions.Count > AdvancedQueryPlan.MaximumConditions)
            throw new ArgumentException(global::WordZ.Core.CoreText.Text("最多 {0} 项查询、{1} 个上下文条件。", "Use at most {0} queries and {1} context conditions.", AdvancedQueryPlan.MaximumQueries, AdvancedQueryPlan.MaximumConditions), nameof(plan));
        if (string.IsNullOrWhiteSpace(primary.Query) && plan.Queries.Count == 0)
            throw new ArgumentException(global::WordZ.Core.CoreText.Text("请输入检索词或查询列表。", "Enter a search term or query list."), nameof(primary));
        foreach (var query in plan.Queries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateAdvancedChild(query);
        }
        foreach (var condition in plan.ContextConditions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (condition is null) throw new ArgumentException(global::WordZ.Core.CoreText.Text("上下文条件不能为空。", "Context conditions cannot be empty."), nameof(plan));
            ValidateAdvancedChild(condition.Search);
            if (condition.LeftWindow is < 0 or > 100 || condition.RightWindow is < 0 or > 100 || condition.LeftWindow + condition.RightWindow == 0)
                throw new ArgumentException(global::WordZ.Core.CoreText.Text("上下文左右窗口应为 0–100，且至少有一侧大于零。", "Context windows must be 0–100 tokens on each side, with at least one side greater than zero."), nameof(plan));
            if (condition.Search.Mode == SearchMode.Literal)
            {
                var queryTokens = Tokenize(new TextDocument("context-query", "context-query", condition.Search.Query), options with { UsePersistentIndex = false }, cancellationToken);
                if (queryTokens.Count != 1)
                    throw new ArgumentException(global::WordZ.Core.CoreText.Text("每个上下文条件应为单个词；多个词请分行添加。", "Each context condition must contain a single token. Add multiple tokens on separate lines."), nameof(plan));
            }
        }
    }

    private static void ValidateAdvancedChild(SearchOptions? query)
    {
        if (query is null || string.IsNullOrWhiteSpace(query.Query)) throw new ArgumentException(global::WordZ.Core.CoreText.Text("查询项不能为空。", "A query item cannot be empty."));
        if (query.Advanced is not null) throw new ArgumentException(global::WordZ.Core.CoreText.Text("高级查询不能嵌套。", "Advanced queries cannot be nested."));
        if (!Enum.IsDefined(query.Mode) || query.RegexTimeoutMilliseconds is < 1 or > 60_000 || query.MaxMatches is < 1 or > 10_000_000)
            throw new ArgumentOutOfRangeException(nameof(query));
    }

    private static bool HasContext(IReadOnlyList<AnalysisToken> tokens, TextMatch node, ContextCondition condition,
        IReadOnlyList<TextMatch> matches, TokenizationOptions options, CancellationToken cancellationToken)
    {
        if (node.TokenIndex < 0 || node.TokenLength <= 0) return false;
        var nodeStart = node.TokenIndex;
        var nodeEnd = Math.Min(tokens.Count, nodeStart + node.TokenLength);
        if (nodeEnd <= nodeStart || options.RespectSentenceBoundaries && tokens[nodeStart].SentenceIndex != tokens[nodeEnd - 1].SentenceIndex)
            return false;
        var left = Math.Max(0, nodeStart - condition.LeftWindow);
        var right = Math.Min(tokens.Count, nodeEnd + condition.RightWindow);
        var lower = tokens[left].Start;
        var low = 0; var high = matches.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (matches[middle].Start < lower) low = middle + 1; else high = middle;
        }
        for (var i = low; i < matches.Count && matches[i].Start < tokens[right - 1].End; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hit = matches[i]; var position = hit.TokenIndex;
            if (position < left || position >= right || position >= nodeStart && position < nodeEnd) continue;
            if (options.RespectSentenceBoundaries && tokens[position].SentenceIndex != tokens[nodeStart].SentenceIndex) continue;
            if (hit.Start < tokens[position].Start || hit.End > tokens[position].End) continue;
            return true;
        }
        return false;
    }
}
