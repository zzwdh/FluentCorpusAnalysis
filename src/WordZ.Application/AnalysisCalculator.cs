using System.Globalization;
using WordZ.Core.Analysis;
using WordZ.Core.Statistics;
using static WordZ.Workflows.ResultFormatting;

namespace WordZ.Workflows;

public delegate string ApplicationMessage(string chinese, string english, params object?[] arguments);

/// <summary>Calculates and projects results without a window, controls or desktop services.</summary>
public sealed class AnalysisCalculator
{
    private readonly TextAnalysisService _engine;
    private readonly ApplicationMessage _localize;
    private readonly Func<string, object> _fragment;

    public AnalysisCalculator(TextAnalysisService engine, ApplicationMessage? localize = null, Func<string, object>? fragment = null)
    {
        _engine = engine;
        _localize = localize ?? ((_, english, arguments) => string.Format(CultureInfo.CurrentCulture, english, arguments));
        _fragment = fragment ?? (text => text);
    }

    private string L(string chinese, string english, params object?[] arguments) => _localize(chinese, english, arguments);

    public CalculationResult Calculate(AnalysisRequest request, CancellationToken ct = default)
    {
        var route = request.Route; var docs = request.Documents; var refs = request.References;
        var singleDocument = docs.Count == 1;
        var search = request.Search; var options = _engine.PrepareTokenization(request.Tokenization);
        var n = request.N; var left = request.Left; var right = request.Right;
        var normalizationBase = request.NormalizationBase; var sttrSegmentSize = request.SttrSegmentSize;
        var research = request.Research; var concordanceQuery = request.ConcordanceQuery;
        var referenceList = request.ReferenceList;
        ct.ThrowIfCancellationRequested();
        if (route == "frequency")
        {
            var disk = docs as WordZ.Core.Storage.FileCorpusSnapshot;
            var profile = disk is null ? _engine.AnalyzeCorpus(docs, options, normalizationBase, sttrSegmentSize, ct)
                : _engine.AnalyzeDiskCorpus(disk, options, normalizationBase, sttrSegmentSize, research.MinFrequency, research.MinRange, research.SentenceRange, ct);
            var members = disk is null ? BuildLexicalMemberDetails(docs, options, ct) : null;
            ResultRow Project(CorpusFrequencyRow r, int i)
            {
                ResultDetail? detail = members?.GetValueOrDefault(r.Word);
                if (profile.Rows is IDiskFrequencyRows source && source.Members(r.Word) is { Count: > 0 } variants)
                    detail = MemberDetail(r.Word, variants, docs, options);
                return new ResultRow(FrequencyValues(r, i, profile),
                        Lookup: new ResearchConcordanceQuery(new SearchOptions("", CaseSensitive: options.CaseSensitive), new[] { r.Word }) { OpenSlotPositions = Array.Empty<int>() },
                        Detail: detail, Sources: docs);
            }
            IReadOnlyList<ResultRow> rows = disk is null ? profile.Rows.Where(r => r.Frequency >= research.MinFrequency &&
                (research.SentenceRange ? r.SentenceRange : r.DocumentCount) >= research.MinRange).Select(Project).ToArray()
                : new DiskResultRows((IDiskFrequencyRows)profile.Rows, Project, profile);
            return new([new("Rank", 80), new("Word", 210), new("Frequency", 110), new($"Normalized Frequency / {normalizationBase:N0}", 185, ToolTip: L("频次 ÷ 全部 token 数 × 基数", "Frequency ÷ all Tokens × Normalization Base")),
                new("Range (sentences)", 140, ToolTip: L("出现该词的句子数；同句重复只计一次。", "Number of sentences containing the word; repeated occurrences in one sentence count once.")), new($"NormRange (sentences) / {normalizationBase:N0}", 200, ToolTip: L("句子 Range ÷ 全部非空句子数 × 基数", "Sentence Range ÷ all nonempty sentences × Normalization Base")),
                new("Range (documents)", 150, HiddenByDefault: singleDocument), new($"NormRange (documents) / {normalizationBase:N0}", 220, ToolTip: L("文件 Range ÷ 分析文本总数 × 基数", "Document Range ÷ all analyzed documents × Normalization Base"))],
                rows, Overview: profile.Overview);
        }
        if (route == "plot")
        {
            var queries = new[] { search.Query }.Concat(research.PlotQueries.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct(StringComparer.Ordinal).ToArray();
            if (queries.Length > 5) throw new InvalidOperationException(L("主查询外最多叠加 4 个查询。", "You can overlay up to four additional queries."));
            var searches = queries.Select((q, index) => search with
            {
                Query = q,
                Advanced = index == 0 || search.Advanced is null ? search.Advanced : search.Advanced with { Queries = Array.Empty<SearchOptions>() }
            }).ToArray();
            return new([], [], docs.Select(d =>
            {
                var (matches, starts, ends) = _engine.SearchPlotLayers(d, searches, options, ct);
                var layers = searches.Select((s, i) =>
                    new PlotLayer(string.IsNullOrWhiteSpace(s.Query) ? "Query List" : s.Query, matches[i], s)).ToArray();
                return new PlotDocument(d, layers[0].Matches, layers, starts.Length, starts, ends);
            }).ToArray());
        }
        if (route == "kwic")
        {
            var query = concordanceQuery ?? new ResearchConcordanceQuery(search);
            var hits = _engine.OpenConcordance(docs, query, research.ContextSize, research.ContextUnit, options, ct);
            return new(KwicColumns, new ConcordanceRows(hits, query));
        }
        if (route is "ngram" or "cluster")
        {
            var slots = route == "ngram" ? ReadOpenSlots(research.OpenSlots, n) : [];
            var nodePosition = route == "cluster" ? research.NodePosition : ClusterNodePosition.Anywhere;
            var sequences = _engine.ResearchSequences(docs, n, route == "cluster" ? search : null, nodePosition, slots, options, ct);
            var columns = new List<ResultColumn> { new("Sequence", 390), new("Frequency", 110), new("Range (documents)", 145, HiddenByDefault: singleDocument), new("Range (sentences)", 140), new("Variants", 100) };
            foreach (var slot in slots)
            { columns.Add(new($"S{slot + 1} Types", 110)); columns.Add(new($"S{slot + 1} TTR", 120)); columns.Add(new($"S{slot + 1} Entropy", 140, ToolTip: L("Shannon entropy，单位 bit", "Shannon Entropy, measured in bits"))); }
            var rows = new List<ResultRow>();
            foreach (var r in sequences.Rows.Where(r => r.Frequency >= research.MinFrequency && (research.SentenceRange ? r.SentenceRange : r.DocumentRange) >= research.MinRange))
            {
                ct.ThrowIfCancellationRequested();
                var values = new List<object?> { r.Pattern, r.Frequency, r.DocumentRange, r.SentenceRange, r.Variants.Count };
                foreach (var slot in slots) { var s = r.Slots.Single(s => s.Position == slot); values.Add(s.Types); values.Add(s.Ttr); values.Add(s.Entropy); }
                var query = new ResearchConcordanceQuery(route == "cluster" ? search : new SearchOptions("", CaseSensitive: options.CaseSensitive), r.PatternTokens, NodePosition: nodePosition) { OpenSlotPositions = slots };
                var detail = new ResultDetail(L("{0} · 变体", "{0} · Variants", r.Pattern), [new("Sequence", 420), new("Frequency", 110), new("Range (documents)", 140, HiddenByDefault: singleDocument)],
                    r.Variants.Select(v => new ResultRow([v.Phrase, v.Frequency, v.DocumentRange], Lookup: new ResearchConcordanceQuery(query.Search, v.Tokens ?? v.Phrase.Split(' '), NodePosition: nodePosition) { OpenSlotPositions = Array.Empty<int>() }, Sources: docs)).ToArray());
                rows.Add(new(values.ToArray(), Lookup: query, Detail: detail, Sources: docs));
            }
            return new(columns.ToArray(), rows, Summary: L("候选位置 {0:N0}", "Candidate positions {0:N0}", sequences.Population));
        }
        if (route is "compare" or "keyword")
        {
            var slots = research.Source == ResearchItemSource.NGram ? ReadOpenSlots(research.OpenSlots, n) : [];
            ResearchFrequencyList List(IReadOnlyList<TextDocument> documents) => _engine.ResearchFrequencies(documents, research.Source, search, n, left, right, research.NodePosition, slots, options, ct);
            var a = List(docs); var b = referenceList ?? List(refs);
            var comparison = KeywordComparison.Compare(a, b, new KeywordComparisonOptions
            {
                Likelihood = research.Likelihood, Effect = research.Effect, Direction = research.Direction,
                MinimumFrequency = research.MinFrequency, MinimumRange = research.MinRange,
                MaximumPValue = research.PThreshold < 1 ? research.PThreshold : null, Bonferroni = research.Bonferroni,
                MinimumAbsoluteEffect = research.Effect == EffectMeasure.LogRatio && research.EffectThreshold > 0 ? research.EffectThreshold : null,
                MinimumEffect = research.Effect != EffectMeasure.LogRatio && research.EffectThreshold > 0 ? research.EffectThreshold : null, NormalizationBase = normalizationBase
            }, ct, _engine.ExecutionOptions.AnalysisBackend);
            ResearchConcordanceQuery Lookup(KeywordComparisonRow row) => research.Source switch
            {
                ResearchItemSource.Collocate => new(search, Collocate: row.Tokens?[0] ?? row.Item, LeftWindow: left, RightWindow: right),
                ResearchItemSource.Cluster => new ResearchConcordanceQuery(search, row.Tokens ?? row.Item.Split(' '), NodePosition: research.NodePosition) { OpenSlotPositions = row.OpenSlotPositions },
                _ => new ResearchConcordanceQuery(new SearchOptions("", CaseSensitive: options.CaseSensitive), row.Tokens ?? new[] { row.Item }) { OpenSlotPositions = row.OpenSlotPositions }
            };
            return new([new("Word / Sequence", 230), new("A Frequency", 100), new("B Frequency", 100), new($"A Normalized Frequency / {normalizationBase:N0}", 180), new($"B Normalized Frequency / {normalizationBase:N0}", 180),
                new("A Range (documents)", 155, HiddenByDefault: a.DocumentCount == 1), new("B Range (documents)", 155, HiddenByDefault: b.DocumentCount == 1), new("A NormRange (documents)", 205), new("B NormRange (documents)", 205), new("A Range (sentences)", 150), new("B Range (sentences)", 150),
                new(research.Likelihood.ToString(), 175), new("p (raw)", 150, PValueFormat), new(research.Bonferroni ? "p (Bonferroni)" : "p (filtered)", 175, PValueFormat), new(research.Effect.ToString(), 140), new("Direction", 100)],
                comparison.Rows.Select(r => new ResultRow([r.Item, r.TargetFrequency, r.ReferenceFrequency, r.TargetNormalizedFrequency, r.ReferenceNormalizedFrequency,
                    r.TargetRangeKnown ? r.TargetRange : null, r.ReferenceRangeKnown ? r.ReferenceRange : null, r.TargetNormalizedRange, r.ReferenceNormalizedRange,
                    r.TargetSentenceRangeKnown ? r.TargetSentenceRange : null, r.ReferenceSentenceRangeKnown ? r.ReferenceSentenceRange : null,
                    r.Likelihood, r.RawPValue, r.AdjustedPValue, r.Effect, r.Direction == CorpusDirection.Target ? "+ A" : r.Direction == CorpusDirection.Reference ? "− B" : r.Direction == CorpusDirection.Equal ? "Equal" : "—"],
                    Lookup: Lookup(r), Sources: referenceList is not null ? docs : r.Direction == CorpusDirection.Reference || r.TargetFrequency == 0 ? refs : docs,
                    LinkUnavailableReason: referenceList is not null && r.TargetFrequency == 0 ? L("该词仅存在于参照词频表，词表不含原文。", "This word occurs only in the reference frequency list, which contains no source text.") : null)).ToArray(),
                Summary: L("A 分母 {0:N0} / B 分母 {1:N0} · {2} · 检验族 m={3:N0}", "A denominator {0:N0} / B denominator {1:N0} · {2} · test family m={3:N0}", a.Population, b.Population,
                    _fragment(research.Source switch
                    {
                        ResearchItemSource.Word => "Tokens",
                        ResearchItemSource.Cluster => L("包含 Node 的有效 {0} 词窗口", "Valid {0}-Token windows containing the Node", n),
                        ResearchItemSource.NGram => L("有效 {0} 词窗口", "Valid {0}-Token windows", n),
                        _ => L("各 Node Context Window 的词位次数", "Token positions in each Node Context Window")
                    }), comparison.TestedItemCount));
        }
        var collocations = _engine.ResearchCollocates(docs, search, left, right, options, ct);
        var family = collocations.Candidates.Where(c => c.Frequency >= research.MinFrequency && (research.SentenceRange ? c.SentenceRange : c.DocumentRange) >= research.MinRange).ToArray();
        var familyMetrics = ResearchAssociation.AnalyzeCandidates(family, collocations.UniqueExposureTokens, collocations.TotalTokens,
            research.Likelihood, research.Effect, _engine.ExecutionOptions.AnalysisBackend, ct);
        var familyCount = familyMetrics.Count(metric => metric.PValue.HasValue);
        var collocateRows = new List<ResultRow>();
        foreach (var (candidate, metrics) in family.Zip(familyMetrics))
        {
            ct.ThrowIfCancellationRequested();
            var adjusted = metrics.PValue is { } p ? research.Bonferroni ? Math.Min(1, p * familyCount) : p : (double?)null;
            if (research.PThreshold < 1 && (adjusted is null || adjusted > research.PThreshold)) continue;
            if (research.EffectThreshold > 0 && (metrics.Effect is not { } effect || (research.Effect == EffectMeasure.LogRatio ? Math.Abs(effect) : effect) < research.EffectThreshold)) continue;
            collocateRows.Add(new ResultRow([candidate.Word, candidate.Frequency, candidate.LeftFrequency, candidate.RightFrequency, candidate.DocumentRange, candidate.SentenceRange, candidate.HitWindowCount, candidate.CoOccurrenceRate, metrics.Likelihood, metrics.PValue, adjusted, metrics.Effect, candidate.CorpusFrequency, candidate.UniqueWindowFrequency],
                Lookup: new ResearchConcordanceQuery(search, Collocate: candidate.Word, LeftWindow: left, RightWindow: right), Sources: docs));
        }
        var collocationStatistics = L("列联表汇总各窗口的词位，每个位置计一次。", "The contingency table counts each distinct token position across the windows once.");
        return new([new("Collocates", 170), new("Freq LR", 120, ToolTip: L("逐命中窗口累计的原始共现次数；重叠窗口可重复计数。", "Raw co-occurrences summed over hit windows; overlapping windows may count the same occurrence repeatedly.")), new("Freq L", 100), new("Freq R", 100), new("Range (documents)", 150, HiddenByDefault: singleDocument), new("Range (sentences)", 140), new("Hit Windows", 130), new("Co-occurrence Rate", 110, "P2"),
            new(research.Likelihood.ToString(), 170, ToolTip: collocationStatistics), new("p (raw)", 150, PValueFormat), new(research.Bonferroni ? "p (Bonferroni)" : "p (filtered)", 175, PValueFormat), new(research.Effect.ToString(), 140, ToolTip: collocationStatistics), new("Corpus Frequency", 120), new("Unique Window Frequency", 120, ToolTip: collocationStatistics)], collocateRows, Summary: L("检验族 m={0:N0}", "Test family m={0:N0}", familyCount));
    }

    private Dictionary<string, ResultDetail> BuildLexicalMemberDetails(IReadOnlyList<TextDocument> documents,
        TokenizationOptions options, CancellationToken cancellationToken)
    {
        if (options.Grouping == LexicalGrouping.Surface && !options.ReadPosTags && !options.LemmatizeEnglish && options.HeadwordMap is not { Count: > 0 }) return new(StringComparer.Ordinal);
        var members = _engine.LexicalMembers(documents, options, cancellationToken);
        return members.GroupBy(member => member.Group, StringComparer.Ordinal).ToDictionary(group => group.Key,
            group => MemberDetail(group.Key, group, documents, options), StringComparer.Ordinal);
    }
    private ResultDetail MemberDetail(string key, IEnumerable<LexicalMember> group, IReadOnlyList<TextDocument> documents, TokenizationOptions options)
        => new ResultDetail(L("{0} · 成员词形", "{0} · Surface Forms", key), [new("Surface", 200), new("Headword", 200), new("POS", 100), new("Frequency", 100), new("Range (documents)", 140, HiddenByDefault: documents.Count == 1)],
                group.Select(member => new ResultRow([member.Surface, member.Headword, member.Pos, member.Frequency, member.DocumentRange],
                    Lookup: new ResearchConcordanceQuery(new SearchOptions(member.Surface, CaseSensitive: options.CaseSensitive) { MatchSurface = true }, new[] { member.Group }) { OpenSlotPositions = Array.Empty<int>() }, Sources: documents)).ToArray());
    private static object?[] FrequencyValues(CorpusFrequencyRow row, int index, CorpusProfile profile) =>
        [index + 1, row.Word, row.Frequency, row.NormalizedFrequency, row.SentenceRange, row.NormRange, row.DocumentCount,
         profile.Overview.DocumentCount == 0 ? 0 : row.DocumentCount * profile.NormalizationBase / profile.Overview.DocumentCount];

    private sealed class DiskResultRows(IDiskFrequencyRows rows, Func<CorpusFrequencyRow, int, ResultRow> project, CorpusProfile profile,
        int[]? ranks = null) : IFrequencyResultRows
    {
        public int Count => ranks?.Length ?? rows.Count;
        public ResultRow this[int index]
        {
            get
            {
                int original = ranks is null ? index : ranks[index];
                return project(rows[original], original);
            }
        }

        public IReadOnlyList<ResultRow> CreateView(string filter, IReadOnlyList<int> columns, int sortColumn, bool descending, CultureInfo culture)
        {
            bool hasFilter = !string.IsNullOrWhiteSpace(filter);
            if (!hasFilter && sortColumn < 0) return this;
            var order = sortColumn switch
            {
                1 => FrequencyOrder.Word, 2 or 3 => FrequencyOrder.Frequency, 4 or 5 => FrequencyOrder.SentenceRange,
                6 or 7 => FrequencyOrder.DocumentRange, _ => FrequencyOrder.Rank
            };
            bool Include(CorpusFrequencyRow row)
            {
                var values = FrequencyValues(row, row.Rank - 1, profile);
                return columns.Any(i => culture.CompareInfo.IndexOf(Convert.ToString(values[i], culture) ?? "", filter, CompareOptions.IgnoreCase) >= 0);
            }
            return new DiskResultRows(rows, project, profile, rows.FindRanks(order, sortColumn >= 0 && descending, culture, hasFilter ? Include : null));
        }

        public IEnumerator<ResultRow> GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
    public int[] ReadOpenSlots(string text, int n)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var parts = text.Split([',', '，', ' ', ';', '；'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => !int.TryParse(p, out _))) throw new InvalidOperationException(L("开放槽位置应为整数，例如 2,4。", "Open Slots must be integer positions, for example 2,4."));
        var positions = parts.Select(int.Parse).Distinct().Order().ToArray();
        if (positions.Length > 2 || positions.Length >= n || positions.Any(p => p < 1 || p > n))
            throw new InvalidOperationException(L("最多设置两个开放槽，位置应在 1–N 内，且至少保留一个固定词。", "Use at most two Open Slots within 1–N and keep at least one fixed word."));
        return positions.Select(p => p - 1).ToArray();
    }

    public static IReadOnlyList<ResultColumn> KwicColumns { get; } =
    [new("Document", 190), new("Left Context", 360), new("Hit", 145), new("Right Context", 360), new("Source Position", 105)];

    public static IReadOnlyList<ResultRow> BuildKwicResultRows(IReadOnlyList<ResearchKwicHit> hits, ResearchConcordanceQuery? lookup = null)
    {
        // Every hit belongs to the same query. Freeze its potentially large query list once.
        lookup = lookup is null ? null : AnalysisOptionsSnapshot.Concordance(lookup);
        return hits.Select(row => new ResultRow(
            [row.Hit.DocumentName, row.Hit.Left, row.Hit.Match, row.Hit.Right, row.Hit.Start + 1],
            row.Hit.DocumentId, row.Hit.Start, row.Hit.Length, Lookup: lookup,
            Kwic: new(row.LeftWords, row.RightWords))).ToArray();
    }

}
