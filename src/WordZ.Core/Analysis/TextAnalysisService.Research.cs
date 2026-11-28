namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    public const int DefaultKwicContextSize = 10;

    public IReadOnlyList<ResearchKwicHit> ResearchKwic(IEnumerable<TextDocument> documents, SearchOptions search,
        int contextSize = DefaultKwicContextSize, ContextUnit contextUnit = ContextUnit.Words,
        TokenizationOptions? options = null, CancellationToken cancellationToken = default)
        => ResearchKwic(documents, new ResearchConcordanceQuery(search), contextSize, contextUnit, options, cancellationToken);

    public IReadOnlyList<ResearchKwicHit> ResearchKwic(IEnumerable<TextDocument> documents, ResearchConcordanceQuery query,
        int contextSize = DefaultKwicContextSize, ContextUnit contextUnit = ContextUnit.Words,
        TokenizationOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (contextSize is < 0 or > 100_000) throw new ArgumentOutOfRangeException(nameof(contextSize));
        if (!Enum.IsDefined(contextUnit)) throw new ArgumentOutOfRangeException(nameof(contextUnit));
        cancellationToken.ThrowIfCancellationRequested();
        options = PrepareTokenization(options);
        ValidateResearchQuery(query);
        var results = new List<ResearchKwicHit>();
        var docs = ResearchDocuments(documents, cancellationToken);
        if (docs.Count > 1)
        {
            foreach (var partial in MapDocumentsOrdered(docs,
                document => ResearchKwic(new[] { document }, query, contextSize, contextUnit, options, cancellationToken), cancellationToken))
            {
                if (partial.Count > query.Search.MaxMatches - results.Count)
                    throw new InvalidOperationException(global::WordZ.Core.CoreText.Text("全部语料命中超过 {0:N0} 条，请缩小检索范围。", "The complete corpus has more than {0:N0} matches. Narrow the search scope.", query.Search.MaxMatches));
                results.AddRange(partial);
            }
            return results;
        }
        foreach (var document in docs)
        {
            var tokens = Tokenize(document, options, cancellationToken);
            var matches = ResearchMatchesCore(document, tokens, query, options, cancellationToken);
            if (matches.Count > query.Search.MaxMatches - results.Count)
                throw new InvalidOperationException(global::WordZ.Core.CoreText.Text("全部语料命中超过 {0:N0} 条，请缩小检索范围。", "The complete corpus has more than {0:N0} matches. Narrow the search scope.", query.Search.MaxMatches));
            foreach (var match in matches)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // These bounds exclude any token partially covered by a substring/regex hit.
                var leftEnd = FirstTokenEndingAfter(tokens, match.Start);
                var rightStart = FirstTokenStartingAtOrAfter(tokens, match.End);
                int leftStart, rightEnd;
                if (contextUnit == ContextUnit.Characters)
                {
                    leftStart = Math.Max(0, match.Start - contextSize);
                    rightEnd = Math.Min(document.Text.Length, match.End + contextSize);
                    if (leftStart > 0 && char.IsLowSurrogate(document.Text[leftStart])) leftStart--;
                    if (rightEnd < document.Text.Length && char.IsLowSurrogate(document.Text[rightEnd])) rightEnd++;
                }
                else if (contextSize == 0)
                {
                    leftStart = match.Start;
                    rightEnd = match.End;
                }
                else
                {
                    leftStart = leftEnd > 0 ? tokens[Math.Max(0, leftEnd - contextSize)].Start : match.Start;
                    var rightCount = Math.Min(contextSize, tokens.Count - rightStart);
                    rightEnd = rightCount > 0 ? tokens[rightStart + rightCount - 1].End : match.End;
                }
                var leftWords = new string[Math.Min(32, leftEnd)];
                var rightWords = new string[Math.Min(32, tokens.Count - rightStart)];
                for (var i = 0; i < leftWords.Length; i++) leftWords[i] = tokens[leftEnd - i - 1].Normalized;
                for (var i = 0; i < rightWords.Length; i++) rightWords[i] = tokens[rightStart + i].Normalized;
                var hit = new KwicHit(document.Id, document.Name, match.Start, match.Length,
                    document.Text[leftStart..match.Start], document.Text[match.Start..match.End],
                    document.Text[match.End..rightEnd], match.TokenIndex, match.TokenLength);
                results.Add(new(hit, leftWords, rightWords));
            }
        }
        return results;
    }

    public IReadOnlyList<TextMatch> ResearchMatches(TextDocument document, ResearchConcordanceQuery query,
        TokenizationOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options = PrepareTokenization(options);
        ValidateResearchQuery(query);
        var tokens = Tokenize(document, options, cancellationToken);
        return ResearchMatchesCore(document, tokens, query, options, cancellationToken);
    }

    public ResearchSequenceResult ResearchSequences(IEnumerable<TextDocument> documents, int n,
        SearchOptions? search = null, ClusterNodePosition nodePosition = ClusterNodePosition.Anywhere,
        IReadOnlyList<int>? openSlotPositions = null, TokenizationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (n is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(n));
        ValidateNodePosition(nodePosition);
        if (search is null && nodePosition != ClusterNodePosition.Anywhere)
            throw new ArgumentException(global::WordZ.Core.CoreText.Text("节点位置需要检索词。", "Node position requires a search term."), nameof(nodePosition));
        if (search is not null) ValidateResearchSearch(search);
        var slots = ValidateOpenSlots(n, openSlotPositions);
        cancellationToken.ThrowIfCancellationRequested();
        options = PrepareTokenization(options);
        var include = CandidateFilter(options);
        var docs = ResearchDocuments(documents, cancellationToken);
        if (n is >= 2 and <= 5 && search is null && slots.Length == 0 && RustFixedNGrams.ShouldUse(ExecutionOptions.EffectiveFixedBackend, docs))
            return ResearchFixedNGrams(docs, n, options, include, cancellationToken);
        if (docs.Count > 1 && !(n is >= 2 and <= 5 && search is null && slots.Length == 0)
            && NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend))
            return AggregateResearchSequences(docs, n, search, nodePosition, slots, options, include, cancellationToken);
        var aggregate = new Dictionary<string, ResearchSequenceCounter>(StringComparer.Ordinal);
        long population = 0;
        foreach (var partial in MapDocumentsOrdered(docs,
            document => CollectDocumentSequences(document, n, search, nodePosition, slots, options, include, cancellationToken), cancellationToken))
        {
            population += partial.Population;
            foreach (var (pattern, counter) in partial.Rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (aggregate.TryGetValue(pattern, out var existing)) existing.MergeFrom(counter);
                else aggregate[pattern] = counter;
            }
        }
        var rows = new List<ResearchSequenceRow>(aggregate.Count);
        foreach (var (pattern, counter) in aggregate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            rows.Add(counter.ToRow(cancellationToken));
        }
        return new(rows.OrderByDescending(r => r.Frequency).ThenBy(r => r.Pattern, StringComparer.Ordinal).ToArray(), population, docs.Count);
    }

    private SequencePartial CollectDocumentSequences(TextDocument document, int n, SearchOptions? search,
        ClusterNodePosition nodePosition, int[] slots, TokenizationOptions options, Func<string, bool> include,
        CancellationToken cancellationToken)
    {
        var aggregate = new Dictionary<string, ResearchSequenceCounter>(StringComparer.Ordinal);
        long population = 0;
        {
            const int documentIndex = 0;
            var tokens = Tokenize(document, options, cancellationToken);
            var matches = search is null ? null : SearchCore(document, tokens, search, options, cancellationToken);
            if (!(n is >= 2 and <= 5 && search is null && slots.Length == 0)
                && NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend))
                return NativeSequences(tokens, matches, n, nodePosition, slots, options, include, cancellationToken);
            var matchCursor = 0;
            var stopped = 0;
            for (var i = 0; i < Math.Min(n - 1, tokens.Count); i++)
                if (!include(tokens[i].Normalized)) stopped++;
            for (var start = 0; start + n <= tokens.Count; start++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!include(tokens[start + n - 1].Normalized)) stopped++;
                var includesStopword = stopped > 0;
                if (!include(tokens[start].Normalized)) stopped--;
                var end = start + n;
                if (options.RespectSentenceBoundaries && tokens[start].SentenceIndex != tokens[end - 1].SentenceIndex) continue;
                if (matches is not null && !ContainsResearchNode(tokens, start, end, matches, nodePosition, ref matchCursor)) continue;
                // The opportunity exists even when a stopword excludes this row.
                population++;
                if (includesStopword) continue;
                var patternTokens = new string[n];
                for (var p = 0; p < n; p++) patternTokens[p] = tokens[start + p].Normalized;
                var phraseTokens = slots.Length == 0 ? patternTokens : (string[])patternTokens.Clone();
                var phrase = TokenSequence.Key(phraseTokens);
                foreach (var slot in slots) patternTokens[slot] = "*";
                var pattern = slots.Length == 0 ? phrase : TokenSequence.Key(patternTokens);
                if (!aggregate.TryGetValue(pattern, out var counter))
                    aggregate[pattern] = counter = new(patternTokens, slots);
                counter.Add(phrase, phraseTokens, tokens, start, documentIndex);
            }
        }
        return new(aggregate, population);
    }

    private sealed record SequencePartial(Dictionary<string, ResearchSequenceCounter> Rows, long Population);

    public ResearchCollocationResult ResearchCollocates(IEnumerable<TextDocument> documents, SearchOptions search,
        int leftWindow = 5, int rightWindow = 5, TokenizationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ValidateResearchWindow(leftWindow, rightWindow);
        ValidateResearchSearch(search);
        cancellationToken.ThrowIfCancellationRequested();
        options = PrepareTokenization(options);
        var include = CandidateFilter(options);
        var docs = ResearchDocuments(documents, cancellationToken);
        if (NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend))
            return NativeCollocates(docs, search, leftWindow, rightWindow, options, include, true, cancellationToken);
        var candidates = new Dictionary<string, ResearchCollocateCounter>(StringComparer.Ordinal);
        var corpusFrequency = new Dictionary<string, long>(StringComparer.Ordinal);
        long hitCount = 0, totalTokens = 0, nodeTokenCount = 0, uniqueExposure = 0, rawExposure = 0;
        foreach (var partial in MapDocumentsOrdered(docs,
            document => CollectDocumentCollocates(document, search, leftWindow, rightWindow, options, cancellationToken), cancellationToken))
        {
            hitCount += partial.Hits; totalTokens += partial.Tokens; nodeTokenCount += partial.NodeTokens;
            uniqueExposure += partial.UniqueExposure; rawExposure += partial.RawExposure;
            foreach (var (word, frequency) in partial.CorpusFrequency)
            {
                cancellationToken.ThrowIfCancellationRequested();
                corpusFrequency[word] = corpusFrequency.GetValueOrDefault(word) + frequency;
            }
            foreach (var (word, counter) in partial.Candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!candidates.TryGetValue(word, out var existing)) candidates[word] = counter;
                else
                {
                    existing.Count.MergeFrom(counter.Count);
                    existing.LeftFrequency += counter.LeftFrequency; existing.RightFrequency += counter.RightFrequency;
                    existing.HitWindowCount += counter.HitWindowCount; existing.UniqueFrequency += counter.UniqueFrequency;
                }
            }
        }
        var rows = new List<ResearchCollocateCandidate>();
        foreach (var (word, counter) in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!include(word)) continue;
            rows.Add(new(word, counter.Count.Frequency, counter.LeftFrequency, counter.RightFrequency,
                counter.Count.DocumentRange, corpusFrequency.GetValueOrDefault(word), counter.HitWindowCount,
                hitCount == 0 ? 0 : counter.HitWindowCount / (double)hitCount, counter.UniqueFrequency, counter.Count.SentenceRange));
        }
        return new(rows.OrderByDescending(r => r.Frequency).ThenBy(r => r.Word, StringComparer.Ordinal).ToArray(),
            hitCount, totalTokens, nodeTokenCount, uniqueExposure, rawExposure, docs.Count);
    }

    private CollocationPartial CollectDocumentCollocates(TextDocument document, SearchOptions search,
        int leftWindow, int rightWindow, TokenizationOptions options, CancellationToken cancellationToken)
    {
        var candidates = new Dictionary<string, ResearchCollocateCounter>(StringComparer.Ordinal);
        var corpusFrequency = new Dictionary<string, long>(StringComparer.Ordinal);
        long hitCount = 0, totalTokens = 0, nodeTokenCount = 0, uniqueExposure = 0, rawExposure = 0;
        {
            const int documentIndex = 0;
            var tokens = Tokenize(document, options, cancellationToken);
            totalTokens += tokens.Count;
            foreach (var token in tokens)
            {
                cancellationToken.ThrowIfCancellationRequested();
                corpusFrequency[token.Normalized] = corpusFrequency.GetValueOrDefault(token.Normalized) + 1;
            }
            var matches = SearchCore(document, tokens, search, options, cancellationToken);
            hitCount += matches.Count;
            var exposed = new bool[tokens.Count];
            foreach (var hit in matches)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (hit.TokenIndex < 0 || hit.TokenLength == 0) continue;
                var nodeStart = hit.TokenIndex;
                var nodeEnd = nodeStart + hit.TokenLength;
                if (options.RespectSentenceBoundaries && tokens[nodeStart].SentenceIndex != tokens[nodeEnd - 1].SentenceIndex) continue;
                nodeTokenCount += hit.TokenLength;
                var windowWords = new HashSet<string>(StringComparer.Ordinal);
                for (var i = Math.Max(0, nodeStart - leftWindow); i < Math.Min(tokens.Count, nodeEnd + rightWindow); i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (i >= nodeStart && i < nodeEnd) continue;
                    if (options.RespectSentenceBoundaries && tokens[i].SentenceIndex != tokens[nodeStart].SentenceIndex) continue;
                    rawExposure++;
                    var word = tokens[i].Normalized;
                    if (!candidates.TryGetValue(word, out var counter)) candidates[word] = counter = new();
                    counter.Count.Frequency++;
                    if (i < nodeStart) counter.LeftFrequency++; else counter.RightFrequency++;
                    if (windowWords.Add(word)) counter.HitWindowCount++;
                    if (!exposed[i])
                    {
                        exposed[i] = true;
                        uniqueExposure++;
                        counter.UniqueFrequency++;
                    }
                }
            }
            // Count ranges in source order, so an overlapping or cross-sentence window cannot
            // count a sentence twice after revisiting an earlier source position.
            for (var i = 0; i < tokens.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (exposed[i]) candidates[tokens[i].Normalized].Count.Touch(documentIndex, tokens[i].SentenceIndex);
            }
        }
        return new(candidates, corpusFrequency, hitCount, totalTokens, nodeTokenCount, uniqueExposure, rawExposure);
    }

    private sealed record CollocationPartial(Dictionary<string, ResearchCollocateCounter> Candidates,
        Dictionary<string, long> CorpusFrequency, long Hits, long Tokens, long NodeTokens, long UniqueExposure, long RawExposure);

    public ResearchFrequencyList ResearchFrequencies(IEnumerable<TextDocument> documents, ResearchItemSource source,
        SearchOptions? search = null, int n = 3, int leftWindow = 5, int rightWindow = 5,
        ClusterNodePosition nodePosition = ClusterNodePosition.Anywhere, IReadOnlyList<int>? openSlotPositions = null,
        TokenizationOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options = PrepareTokenization(options);
        switch (source)
        {
            case ResearchItemSource.Word:
            {
                // Reuse the established corpus-profile document/sentence ranges and denominator.
                var profile = AnalyzeCorpus(ResearchDocuments(documents, cancellationToken), options,
                    cancellationToken: cancellationToken);
                return new(profile.Rows.Select(r => new ResearchFrequencyRow(r.Word, r.Frequency, r.DocumentCount, r.SentenceRange) { Tokens = TokenSequence.Capture(new[] { r.Word }), OpenSlotPositions = Array.Empty<int>() }).ToArray(),
                    profile.Overview.Tokens, profile.Overview.DocumentCount, source, global::WordZ.Core.CoreText.Text("词次", "Tokens"));
            }
            case ResearchItemSource.NGram:
            case ResearchItemSource.Cluster:
            {
                if (source == ResearchItemSource.Cluster && search is null) throw new ArgumentNullException(nameof(search));
                var sequences = ResearchSequences(documents, n, source == ResearchItemSource.Cluster ? search : null,
                    source == ResearchItemSource.Cluster ? nodePosition : ClusterNodePosition.Anywhere,
                    openSlotPositions, options, cancellationToken);
                return new(sequences.Rows.Select(r => new ResearchFrequencyRow(r.Pattern, r.Frequency, r.DocumentRange, r.SentenceRange) { Tokens = r.PatternTokens, OpenSlotPositions = Array.AsReadOnly(r.Slots.Select(slot => slot.Position).ToArray()) }).ToArray(),
                    sequences.Population, sequences.DocumentCount, source,
                    source == ResearchItemSource.Cluster ? global::WordZ.Core.CoreText.Text("包含节点的有效 {0} 词窗口", "Valid {0}-token windows containing the node", n) : global::WordZ.Core.CoreText.Text("有效 {0} 词窗口", "Valid {0}-token windows", n));
            }
            case ResearchItemSource.Collocate:
            {
                ArgumentNullException.ThrowIfNull(search);
                var collocates = ResearchCollocates(documents, search, leftWindow, rightWindow, options, cancellationToken);
                return new(collocates.Candidates.Select(r => new ResearchFrequencyRow(r.Word, r.Frequency, r.DocumentRange,
                    r.SentenceRange, r.LeftFrequency, r.RightFrequency) { Tokens = TokenSequence.Capture(new[] { r.Word }), OpenSlotPositions = Array.Empty<int>() }).ToArray(), collocates.RawExposureTokens,
                    collocates.DocumentCount, source, global::WordZ.Core.CoreText.Text("各节点上下文窗口的词位次数", "Token positions in each node context window"));
            }
            default: throw new ArgumentOutOfRangeException(nameof(source));
        }
    }

    private IReadOnlyList<TextMatch> ResearchMatchesCore(TextDocument document, IReadOnlyList<AnalysisToken> tokens,
        ResearchConcordanceQuery query, TokenizationOptions options, CancellationToken cancellationToken)
    {
        IReadOnlyList<TextMatch> matches;
        if (query.SequenceTokens is { } sequence)
        {
            var slots = query.OpenSlotPositions?.ToHashSet() ?? sequence.Select((token, position) => (token, position)).Where(item => item.token == "*").Select(item => item.position).ToHashSet();
            var pattern = sequence.Select((token, position) => slots.Contains(position) ? token : NormalizeCandidateWord(token, options)).ToArray();
            var nodes = string.IsNullOrWhiteSpace(query.Search.Query) && query.Search.Advanced?.Queries.Count is not > 0 ? null
                : SearchCore(document, tokens, query.Search, options, cancellationToken);
            var include = CandidateFilter(options);
            if (NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend))
                matches = LookupSequence(document, tokens, pattern, slots, nodes, query, options.RespectSentenceBoundaries, include, cancellationToken);
            else
            {
                var results = new List<TextMatch>();
                var matchCursor = 0;
                for (var start = 0; start + pattern.Length <= tokens.Count; start++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var end = start + pattern.Length;
                    if (options.RespectSentenceBoundaries && tokens[start].SentenceIndex != tokens[end - 1].SentenceIndex) continue;
                    var accepted = true;
                    for (var p = 0; p < pattern.Length; p++)
                    {
                        var word = tokens[start + p].Normalized;
                        if (!include(word) || (!slots.Contains(p) && pattern[p] != word)) { accepted = false; break; }
                    }
                    if (!accepted || (nodes is not null && !ContainsResearchNode(tokens, start, end, nodes, query.NodePosition, ref matchCursor))) continue;
                    if (results.Count >= query.Search.MaxMatches)
                        throw new InvalidOperationException(global::WordZ.Core.CoreText.Text("命中超过 {0:N0} 条，请缩小检索范围。", "More than {0:N0} matches. Narrow the search scope.", query.Search.MaxMatches));
                    results.Add(new(document.Id, document.Name, tokens[start].Start, tokens[end - 1].End - tokens[start].Start,
                        start, pattern.Length));
                }
                matches = results;
            }
        }
        else matches = SearchCore(document, tokens, query.Search, options, cancellationToken);
        if (query.Collocate is null) return matches;
        var candidate = NormalizeCandidateWord(query.Collocate, options);
        if (NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend))
        {
            var buffer = NativeTokenBuffer.Encode(tokens, cancellationToken);
            int candidateId = Array.IndexOf(buffer.Words, candidate);
            if (candidateId < 0) return [];
            var flags = new byte[tokens.Count];
            for (int i = 0; i < flags.Length; i++)
            {
                if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                flags[i] = buffer.Ids[i] == candidateId ? (byte)1 : (byte)0;
            }
            var mask = LookupContext(buffer.Sentences, matches, flags, query.LeftWindow, query.RightWindow, options.RespectSentenceBoundaries, cancellationToken);
            return matches.Where((_, index) => mask[index] != 0).ToArray();
        }
        var filtered = new List<TextMatch>();
        foreach (var hit in matches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (hit.TokenIndex < 0 || hit.TokenLength == 0) continue;
            var nodeStart = hit.TokenIndex;
            var nodeEnd = nodeStart + hit.TokenLength;
            if (options.RespectSentenceBoundaries && tokens[nodeStart].SentenceIndex != tokens[nodeEnd - 1].SentenceIndex) continue;
            for (var i = Math.Max(0, nodeStart - query.LeftWindow); i < Math.Min(tokens.Count, nodeEnd + query.RightWindow); i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (i >= nodeStart && i < nodeEnd) continue;
                if (options.RespectSentenceBoundaries && tokens[i].SentenceIndex != tokens[nodeStart].SentenceIndex) continue;
                if (tokens[i].Normalized != candidate) continue;
                filtered.Add(hit);
                break;
            }
        }
        return filtered;
    }

    private static bool ContainsResearchNode(IReadOnlyList<AnalysisToken> tokens, int start, int end,
        IReadOnlyList<TextMatch> matches, ClusterNodePosition position, ref int matchCursor)
    {
        var first = tokens[start].Start;
        var last = tokens[end - 1].End;
        while (matchCursor < matches.Count && matches[matchCursor].Start < first) matchCursor++;
        for (var m = matchCursor; m < matches.Count && matches[m].Start < last; m++)
        {
            var match = matches[m];
            if (match.End > last) continue;
            var left = match.Start == first;
            var right = match.End == last;
            if (position == ClusterNodePosition.Anywhere || (position == ClusterNodePosition.Left && left)
                || (position == ClusterNodePosition.Right && right) || (position == ClusterNodePosition.EitherEdge && (left || right))) return true;
        }
        return false;
    }

    private static IReadOnlyList<TextDocument> ResearchDocuments(IEnumerable<TextDocument> documents, CancellationToken cancellationToken)
    {
        if (documents is Storage.FileCorpusSnapshot disk) { cancellationToken.ThrowIfCancellationRequested(); return disk; }
        ArgumentNullException.ThrowIfNull(documents);
        var unique = new List<TextDocument>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateDocument(document);
            if (ids.Add(document.Id)) unique.Add(document);
        }
        return unique;
    }

    private static int FirstTokenEndingAfter(IReadOnlyList<AnalysisToken> tokens, int offset)
    {
        var low = 0; var high = tokens.Count;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (tokens[mid].End <= offset) low = mid + 1; else high = mid;
        }
        return low;
    }

    private static int FirstTokenStartingAtOrAfter(IReadOnlyList<AnalysisToken> tokens, int offset)
    {
        var low = 0; var high = tokens.Count;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (tokens[mid].Start < offset) low = mid + 1; else high = mid;
        }
        return low;
    }

    private static int[] ValidateOpenSlots(int n, IReadOnlyList<int>? positions)
    {
        if (positions is null || positions.Count == 0) return [];
        if (positions.Count > 2 || positions.Count >= n)
            throw new ArgumentException(global::WordZ.Core.CoreText.Text("最多可指定两个开放位置，且至少保留一个固定词。", "Specify at most two open slots and retain at least one fixed token."), nameof(positions));
        var slots = positions.Order().ToArray();
        for (var i = 0; i < slots.Length; i++)
            if (slots[i] < 0 || slots[i] >= n || (i > 0 && slots[i] == slots[i - 1]))
                throw new ArgumentException(global::WordZ.Core.CoreText.Text("开放位置须互不重复并位于 N 词窗口内。", "Open slots must be distinct positions within the N-token window."), nameof(positions));
        return slots;
    }

    private static void ValidateNodePosition(ClusterNodePosition position)
    {
        if (!Enum.IsDefined(position)) throw new ArgumentOutOfRangeException(nameof(position));
    }

    private static void ValidateResearchWindow(int left, int right)
    {
        if (left is < 0 or > 10_000 || right is < 0 or > 10_000)
            throw new ArgumentOutOfRangeException(nameof(left), global::WordZ.Core.CoreText.Text("左右窗口须分别在 0–10000 词之间。", "Each left and right window must contain 0–10000 tokens."));
        if (left + right == 0) throw new ArgumentException(global::WordZ.Core.CoreText.Text("左右窗口不能同时为零。", "The left and right windows cannot both be zero."));
    }

    private static void ValidateResearchSearch(SearchOptions search, bool allowEmptyQuery = false)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (!allowEmptyQuery && string.IsNullOrWhiteSpace(search.Query) && search.Advanced?.Queries.Count is not > 0)
            throw new ArgumentException(global::WordZ.Core.CoreText.Text("请输入检索词或表达式。", "Enter a search term or expression."), nameof(search));
        if (!Enum.IsDefined(search.Mode)) throw new ArgumentOutOfRangeException(nameof(search.Mode));
        if (search.RegexTimeoutMilliseconds is < 1 or > 60_000)
            throw new ArgumentOutOfRangeException(nameof(search.RegexTimeoutMilliseconds));
        if (search.MaxMatches is < 1 or > 10_000_000) throw new ArgumentOutOfRangeException(nameof(search.MaxMatches));
    }

    private static void ValidateResearchQuery(ResearchConcordanceQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateResearchSearch(query.Search, allowEmptyQuery: query.SequenceTokens is not null);
        ValidateNodePosition(query.NodePosition);
        if (query.SequenceTokens is null && query.OpenSlotPositions is { Count: > 0 })
            throw new ArgumentException("Open slots require a token sequence.", nameof(query));
        if (query.SequenceTokens is { } sequence)
        {
            if (sequence.Count is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(query.SequenceTokens));
            foreach (var token in sequence)
                if (string.IsNullOrEmpty(token))
                    throw new ArgumentException(global::WordZ.Core.CoreText.Text("每个序列位置必须是非空 token 或开放槽。", "Each sequence position must contain a nonempty token or an open slot."), nameof(query));
            ValidateOpenSlots(sequence.Count, query.OpenSlotPositions ?? sequence.Select((t, i) => (t, i)).Where(p => p.t == "*").Select(p => p.i).ToArray());
            if (string.IsNullOrWhiteSpace(query.Search.Query) && query.Search.Advanced?.Queries.Count is not > 0 && query.NodePosition != ClusterNodePosition.Anywhere)
                throw new ArgumentException(global::WordZ.Core.CoreText.Text("节点位置需要检索词。", "Node position requires a search term."), nameof(query));
        }
        if (query.Collocate is not null)
        {
            if (string.IsNullOrWhiteSpace(query.Collocate)) throw new ArgumentException(global::WordZ.Core.CoreText.Text("搭配词不能为空。", "The Collocate cannot be empty."), nameof(query));
            ValidateResearchWindow(query.LeftWindow, query.RightWindow);
        }
    }

    private sealed class ResearchRangeCounter
    {
        public long Frequency;
        public int DocumentRange;
        public long SentenceRange;
        private int _lastDocument = -1;
        private int _lastSentence = -1;

        public void MergeFrom(ResearchRangeCounter other)
        {
            Frequency += other.Frequency; DocumentRange += other.DocumentRange; SentenceRange += other.SentenceRange;
        }

        public void Touch(int document, int sentence)
        {
            if (_lastDocument != document)
            {
                DocumentRange++;
                SentenceRange++;
                _lastDocument = document;
                _lastSentence = sentence;
            }
            else if (_lastSentence != sentence)
            {
                SentenceRange++;
                _lastSentence = sentence;
            }
        }
    }

    private sealed class ResearchSequenceCounter(string[] patternTokens, int[] slotPositions)
    {
        private readonly ResearchRangeCounter _count = new();
        private readonly Dictionary<string, SequenceVariantCounter>? _variants = slotPositions.Length == 0
            ? null : new(StringComparer.Ordinal);
        private readonly Dictionary<string, long>[] _slots = slotPositions.Select(_ => new Dictionary<string, long>(StringComparer.Ordinal)).ToArray();

        public void Add(string phrase, IReadOnlyList<string> phraseTokens, IReadOnlyList<AnalysisToken> tokens, int start, int document)
        {
            _count.Frequency++;
            _count.Touch(document, tokens[start].SentenceIndex);
            if (_variants is not null)
            {
                if (!_variants.TryGetValue(phrase, out var variant)) _variants[phrase] = variant = new(phraseTokens);
                variant.Count.Frequency++;
                variant.Count.Touch(document, tokens[start].SentenceIndex);
            }
            for (var i = 0; i < slotPositions.Length; i++)
            {
                var word = tokens[start + slotPositions[i]].Normalized;
                _slots[i][word] = _slots[i].GetValueOrDefault(word) + 1;
            }
        }

        public void SetDocumentTotals(long frequency, long sentences)
        {
            _count.Frequency = frequency;
            _count.DocumentRange = 1;
            _count.SentenceRange = sentences;
        }

        public void AddDocumentVariant(string[] terms, long frequency)
        {
            var variant = new SequenceVariantCounter(terms);
            variant.Count.Frequency = frequency;
            variant.Count.DocumentRange = 1;
            _variants!.Add(TokenSequence.Key(terms), variant);
            for (int i = 0; i < slotPositions.Length; i++)
            {
                var word = terms[slotPositions[i]];
                _slots[i][word] = _slots[i].GetValueOrDefault(word) + frequency;
            }
        }

        public void MergeFrom(ResearchSequenceCounter other)
        {
            _count.MergeFrom(other._count);
            if (_variants is not null && other._variants is not null)
            foreach (var (phrase, counts) in other._variants)
            {
                if (!_variants.TryGetValue(phrase, out var existing)) _variants[phrase] = counts;
                else existing.Count.MergeFrom(counts.Count);
            }
            for (var i = 0; i < _slots.Length; i++)
                foreach (var (word, frequency) in other._slots[i]) _slots[i][word] = _slots[i].GetValueOrDefault(word) + frequency;
        }

        public ResearchSequenceRow ToRow(CancellationToken cancellationToken)
        {
            var slots = new OpenSlotStatistic[slotPositions.Length];
            for (var i = 0; i < slots.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                double entropy = 0;
                foreach (var frequency in _slots[i].Values)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var probability = frequency / (double)_count.Frequency;
                    entropy -= probability * Math.Log2(probability);
                }
                slots[i] = new(slotPositions[i], _count.Frequency, _slots[i].Count,
                    _slots[i].Count / (double)_count.Frequency, entropy,
                    _slots[i].Select(p => new SlotVariantCount(p.Key, p.Value)).OrderByDescending(p => p.Frequency)
                        .ThenBy(p => p.Word, StringComparer.Ordinal).ToArray());
            }
            ResearchSequenceVariant[] variants = _variants is null
                ? [new(TokenSequence.Display(patternTokens), _count.Frequency, _count.DocumentRange) { Tokens = TokenSequence.Capture(patternTokens) }]
                : _variants.Select(p => new ResearchSequenceVariant(TokenSequence.Display(p.Value.Tokens), p.Value.Count.Frequency, p.Value.Count.DocumentRange) { Tokens = p.Value.Tokens })
                    .OrderByDescending(v => v.Frequency).ThenBy(v => v.Phrase, StringComparer.Ordinal).ToArray();
            return new(TokenSequence.Display(patternTokens), _count.Frequency, _count.DocumentRange, TokenSequence.Capture(patternTokens), variants, slots, _count.SentenceRange);
        }
    }

    private sealed class SequenceVariantCounter(IReadOnlyList<string> tokens)
    {
        public IReadOnlyList<string> Tokens { get; } = TokenSequence.Capture(tokens);
        public ResearchRangeCounter Count { get; } = new();
    }

    private sealed class ResearchCollocateCounter
    {
        public ResearchRangeCounter Count { get; } = new();
        public long LeftFrequency;
        public long RightFrequency;
        public long HitWindowCount;
        public long UniqueFrequency;
    }
}
