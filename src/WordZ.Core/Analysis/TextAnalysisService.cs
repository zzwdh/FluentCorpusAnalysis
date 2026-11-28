using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WordZ.Core.Analysis;

/// <summary>Deterministic offline analyses. Source text is never rewritten; search views map back to original UTF-16 positions.</summary>
public sealed partial class TextAnalysisService
{
    private readonly IChineseWordSegmenter _chinese;
    private readonly IEnglishLemmatizer _english;
    private readonly IAnalysisTokenCache? _tokenCache;
    private readonly object _chineseGate = new(), _englishGate = new();
    private readonly bool _customEnglish;
    private static readonly SearchValues<char> AsciiWordCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789");
    private static readonly HashSet<string> EnglishTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mr", "Mrs", "Ms", "Mx", "Dr", "Prof", "Rev"
    };

    public TextAnalysisService(IChineseWordSegmenter? chinese = null, IEnglishLemmatizer? english = null,
        IAnalysisTokenCache? tokenCache = null, AnalysisExecutionOptions? executionOptions = null)
    {
        _chinese = chinese ?? new JiebaChineseWordSegmenter();
        _english = english ?? new WordNetEnglishLemmatizer();
        _tokenCache = tokenCache;
        _customEnglish = english is not null;
        if (executionOptions is not null) ExecutionOptions = executionOptions;
    }

    public IReadOnlyList<AnalysisToken> Tokenize(TextDocument document, TokenizationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ValidateDocument(document);
        var prepared = Prepared(options);
        options = prepared.Options;
        _ = prepared.TokenRegex.Value;
        cancellationToken.ThrowIfCancellationRequested();
        var fingerprint = _tokenCache is null || !options.UsePersistentIndex ? null : prepared.IndexFingerprint.Value;
        var cached = fingerprint is null ? null : _tokenCache!.TryRead(document, fingerprint, cancellationToken);
        if (cached is not null) return cached;
        IReadOnlyList<AnalysisToken> tokens;
        var backend = ExecutionOptions.AnalysisBackend;
        if (string.IsNullOrWhiteSpace(options.TokenPattern)
            && (backend == AnalysisBackend.Rust || document.Text.Length >= 1024)
            && NativeAnalysisEngine.ShouldUse(backend))
            tokens = TokenizeNative(document, options, cancellationToken);
        else
        {
            var raw = string.IsNullOrWhiteSpace(options.TokenPattern)
                ? TokenizeDefaultCore(document, options, cancellationToken)
                : TokenizePatternCore(document, options, cancellationToken);
            tokens = ApplyLexicalLayer(document, raw, options, cancellationToken);
        }
        if (fingerprint is not null)
        {
            if (_tokenCache is Storage.SqliteAnalysisTokenCache sqlite) sqlite.Write(document, fingerprint, tokens, backend, cancellationToken);
            else _tokenCache!.Write(document, fingerprint, tokens, cancellationToken);
        }
        return tokens;
    }

    private IReadOnlyList<AnalysisToken> TokenizeDefaultCore(TextDocument document, TokenizationOptions? options,
        CancellationToken cancellationToken)
    {
        ValidateDocument(document);
        options ??= new();
        var tokens = new List<AnalysisToken>();
        var text = document.Text;
        var customChinese = Prepared(options).Chinese.Value;
        int cursor = 0, sentence = 0;
        while (cursor < text.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsHanAt(text, cursor, out var runeLength))
            {
                var start = cursor;
                cursor += runeLength;
                while (cursor < text.Length && IsHanAt(text, cursor, out runeLength)) cursor += runeLength;
                var run = text[start..cursor];
                var consumed = 0;
                foreach (var piece in SegmentChineseWithCustomWords(run, customChinese, cancellationToken))
                {
                    // Accurate mode yields ordered non-overlapping pieces. IndexOf protects offsets if a segmenter skips whitespace.
                    var relative = run.IndexOf(piece, consumed, StringComparison.Ordinal);
                    if (relative < consumed) throw new InvalidOperationException(global::WordZ.Core.CoreText.Text("中文分词器返回了无法映射到原文的词。", "The Chinese segmenter returned a token that cannot be mapped to the source text."));
                    if (piece.EnumerateRunes().Any(Rune.IsLetterOrDigit))
                        tokens.Add(new(piece, piece, start + relative, piece.Length, sentence));
                    consumed = relative + piece.Length;
                }
                continue;
            }
            if (Rune.TryGetRuneAt(text, cursor, out var firstRune) && Rune.IsLetterOrDigit(firstRune))
            {
                var start = cursor;
                cursor += firstRune.Utf16SequenceLength;
                while (cursor < text.Length && Rune.TryGetRuneAt(text, cursor, out var nextRune))
                {
                    // SearchValues uses the runtime's available SIMD instructions. Resume the
                    // Unicode path at combining marks, apostrophes and non-ASCII letters.
                    if (char.IsAsciiLetterOrDigit(text[cursor]))
                    {
                        var remaining = text.AsSpan(cursor);
                        var length = remaining.IndexOfAnyExcept(AsciiWordCharacters);
                        cursor += length < 0 ? remaining.Length : length;
                        continue;
                    }
                    if (IsHanAt(text, cursor, out _)) break;
                    var category = Rune.GetUnicodeCategory(nextRune);
                    if (Rune.IsLetterOrDigit(nextRune) || category is UnicodeCategory.NonSpacingMark
                        or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
                    {
                        cursor += nextRune.Utf16SequenceLength;
                        continue;
                    }
                    if (nextRune.Value is '\'' or '’' && cursor + nextRune.Utf16SequenceLength < text.Length
                        && Rune.TryGetRuneAt(text, cursor + nextRune.Utf16SequenceLength, out var afterApostrophe)
                        && Rune.IsLetterOrDigit(afterApostrophe)
                        && !IsHanAt(text, cursor + nextRune.Utf16SequenceLength, out _))
                    { cursor += nextRune.Utf16SequenceLength; continue; }
                    break;
                }
                var surface = text[start..cursor];
                tokens.Add(new(surface, surface, start, cursor - start, sentence));
                continue;
            }
            if (!options.ExcludePunctuation && Rune.TryGetRuneAt(text, cursor, out var symbol) && !Rune.IsWhiteSpace(symbol))
                tokens.Add(new(symbol.ToString(), symbol.ToString(), cursor, symbol.Utf16SequenceLength, sentence));
            if (IsSentenceBoundary(text, cursor)) sentence++;
            cursor += char.IsSurrogatePair(text, cursor) ? 2 : 1;
        }
        return tokens;
    }

    public IReadOnlyList<TextMatch> Search(TextDocument document, SearchOptions search,
        TokenizationOptions? tokenization = null, CancellationToken cancellationToken = default)
    {
        ValidateDocument(document); ArgumentNullException.ThrowIfNull(search);
        tokenization = PrepareTokenization(tokenization);
        var indexed = TryIndexedLiteral(document, search, tokenization, cancellationToken);
        if (indexed is not null) return indexed;
        var tokens = Tokenize(document, tokenization, cancellationToken);
        return SearchCore(document, tokens, search, tokenization, cancellationToken);
    }

    private IReadOnlyList<TextMatch>? TryIndexedLiteral(TextDocument document, SearchOptions search,
        TokenizationOptions tokenization, CancellationToken cancellationToken)
    {
        if (_tokenCache is not null && tokenization.UsePersistentIndex && search.Advanced is null && !search.MatchSurface && search.Mode == SearchMode.Literal && search.WholeWord &&
            !tokenization.LemmatizeEnglish && !tokenization.ReadPosTags && tokenization.Grouping == LexicalGrouping.Surface &&
            string.IsNullOrWhiteSpace(tokenization.TokenPattern) &&
            Ascii.IsValid(search.Query) && Ascii.IsValid(document.Text) &&
            !string.IsNullOrWhiteSpace(search.Query) && !search.Query.Any(char.IsWhiteSpace) && search.CaseSensitive == tokenization.CaseSensitive)
        {
            if (search.MaxMatches is < 1 or > 10_000_000) throw new ArgumentOutOfRangeException(nameof(search.MaxMatches));
            if (search.RegexTimeoutMilliseconds is < 1 or > 60_000) throw new ArgumentOutOfRangeException(nameof(search.RegexTimeoutMilliseconds));
            var queryTokens = Tokenize(new("query", "query", search.Query), tokenization with { UsePersistentIndex = false }, cancellationToken);
            if (queryTokens.Count == 1 && queryTokens[0].Start == 0 && queryTokens[0].End == search.Query.Length)
            {
                var identity = NormalizeCandidateWord(search.Query, tokenization);
                var fingerprint = TokenIndexFingerprint(tokenization);
                var cachedMatches = _tokenCache is Storage.SqliteAnalysisTokenCache sqlite
                    ? sqlite.TrySearchLiteral(document, fingerprint, identity, search.MaxMatches, ExecutionOptions.AnalysisBackend, cancellationToken)
                    : _tokenCache.TrySearchLiteral(document, fingerprint, identity, search.MaxMatches, cancellationToken);
                if (cachedMatches is not null)
                {
                    var exact = Prepared(tokenization).SearchRegex("\\A" + Regex.Escape(search.Query) + "\\z", RegexOptions.CultureInvariant | (search.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase), search.RegexTimeoutMilliseconds);
                    return cachedMatches.Where(hit => exact.IsMatch(document.Text.Substring(hit.Start, hit.Length))).ToArray();
                }
            }
        }
        return null;
    }

    public IReadOnlyList<KwicHit> Kwic(IReadOnlyList<TextDocument> documents, SearchOptions search,
        int contextCharacters = 50, TokenizationOptions? tokenization = null, CancellationToken cancellationToken = default)
    {
        if (contextCharacters < 0 || contextCharacters > 100_000) throw new ArgumentOutOfRangeException(nameof(contextCharacters));
        tokenization = PrepareTokenization(tokenization);
        var hits = new List<KwicHit>();
        var docs = UniqueDocuments(documents);
        if (docs.Count > 1)
            return MapDocumentsOrdered(docs, document => Kwic(new[] { document }, search, contextCharacters, tokenization, cancellationToken), cancellationToken)
                .SelectMany(rows => rows).ToArray();
        foreach (var document in docs)
        {
            foreach (var match in Search(document, search, tokenization, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var leftStart = Math.Max(0, match.Start - contextCharacters);
                var rightEnd = Math.Min(document.Text.Length, match.End + contextCharacters);
                // Do not slice through a surrogate pair at a context edge.
                if (leftStart > 0 && char.IsLowSurrogate(document.Text[leftStart])) leftStart--;
                if (rightEnd < document.Text.Length && rightEnd > 0 && char.IsLowSurrogate(document.Text[rightEnd])) rightEnd++;
                hits.Add(new(document.Id, document.Name, match.Start, match.Length, document.Text[leftStart..match.Start],
                    document.Text[match.Start..match.End], document.Text[match.End..rightEnd], match.TokenIndex, match.TokenLength));
            }
        }
        return hits;
    }

    public WordFrequencyResult WordFrequencies(IReadOnlyList<TextDocument> documents,
        TokenizationOptions? tokenization = null, CancellationToken cancellationToken = default)
    {
        tokenization = PrepareTokenization(tokenization);
        var include = CandidateFilter(tokenization);
        var docs = UniqueDocuments(documents);
        if (NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend))
        {
            var counts = AnalyzeNativeCorpus(docs, tokenization, 0, cancellationToken);
            var rows = counts.OrderedRows(include).Select(p => new WordFrequencyRow(p.Word, p.Frequency, p.DocumentCount)).ToArray();
            return new(rows, counts.Tokens, docs.Count);
        }
        var aggregate = new Dictionary<string, FrequencyAccumulator>(StringComparer.Ordinal);
        long total = 0;
        if (docs.Count > 1)
        {
            foreach (var partial in MapDocumentsOrdered(docs, document => WordFrequencies(new[] { document }, tokenization, cancellationToken), cancellationToken))
            {
                total += partial.TotalTokens;
                foreach (var row in partial.Rows)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!aggregate.TryGetValue(row.Word, out var counter)) aggregate[row.Word] = counter = new();
                    counter.Frequency += row.Frequency; counter.DocumentCount += row.DocumentCount;
                }
            }
            return new(aggregate.Select(p => new WordFrequencyRow(p.Key, p.Value.Frequency, p.Value.DocumentCount))
                .OrderByDescending(p => p.Frequency).ThenBy(p => p.Word, StringComparer.Ordinal).ToArray(), total, docs.Count);
        }
        foreach (var document in docs)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var token in Tokenize(document, tokenization, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                total++;
                if (!include(token.Normalized)) continue;
                AddFrequency(aggregate, token.Normalized, seen);
            }
        }
        return new(aggregate.Select(p => new WordFrequencyRow(p.Key, p.Value.Frequency, p.Value.DocumentCount))
            .OrderByDescending(p => p.Frequency).ThenBy(p => p.Word, StringComparer.Ordinal).ToArray(), total, docs.Count);
    }

    public IReadOnlyList<NGramRow> NGrams(IReadOnlyList<TextDocument> documents, int n,
        TokenizationOptions? tokenization = null, CancellationToken cancellationToken = default)
        => CountSequences(documents, null, n, tokenization ?? new(), cancellationToken);

    public IReadOnlyList<NGramRow> Clusters(IReadOnlyList<TextDocument> documents, SearchOptions search, int n,
        TokenizationOptions? tokenization = null, CancellationToken cancellationToken = default)
        => CountSequences(documents, search, n, tokenization ?? new(), cancellationToken);

    private IReadOnlyList<NGramRow> CountSequences(IReadOnlyList<TextDocument> documents, SearchOptions? search, int n,
        TokenizationOptions options, CancellationToken cancellationToken)
    {
        if (n < 1 || n > 100) throw new ArgumentOutOfRangeException(nameof(n), global::WordZ.Core.CoreText.Text("N 必须在 1–100 之间。", "N must be between 1 and 100."));
        options = PrepareTokenization(options);
        var aggregate = new Dictionary<string, SequenceAccumulator>(StringComparer.Ordinal);
        var include = CandidateFilter(options);
        var docs = UniqueDocuments(documents);
        if (docs.Count > 1)
        {
            foreach (var partial in MapDocumentsOrdered(docs, document => CountSequences(new[] { document }, search, n, options, cancellationToken), cancellationToken))
            foreach (var row in partial)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tokens = row.Tokens ?? row.Phrase.Split(' ');
                var key = TokenSequence.Key(tokens);
                if (!aggregate.TryGetValue(key, out var counter)) aggregate[key] = counter = new(tokens);
                counter.Frequency += row.Frequency; counter.DocumentCount += row.DocumentCount;
            }
            return aggregate.Values.Select(counter => new NGramRow(TokenSequence.Display(counter.Tokens), counter.Frequency, counter.DocumentCount) { Tokens = counter.Tokens })
                .OrderByDescending(p => p.Frequency).ThenBy(p => p.Phrase, StringComparer.Ordinal).ToArray();
        }
        foreach (var document in docs)
        {
            var tokens = Tokenize(document, options, cancellationToken);
            var matches = search is null ? null : SearchCore(document, tokens, search, options, cancellationToken);
            if (NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend))
            {
                var partial = NativeSequences(tokens, matches, n, ClusterNodePosition.Anywhere, [], options, include, cancellationToken);
                return partial.Rows.Values.Select(c => c.ToRow(cancellationToken))
                    .Select(r => new NGramRow(r.Pattern, r.Frequency, r.DocumentRange) { Tokens = r.PatternTokens })
                    .OrderByDescending(r => r.Frequency).ThenBy(r => r.Phrase, StringComparer.Ordinal).ToArray();
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var matchCursor = 0;
            var stoppedTokens = 0;
            for (var i = 0; i < Math.Min(n - 1, tokens.Count); i++)
                if (!include(tokens[i].Normalized)) stoppedTokens++;
            for (var i = 0; i + n <= tokens.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!include(tokens[i + n - 1].Normalized)) stoppedTokens++;
                var includesStopword = stoppedTokens > 0;
                if (!include(tokens[i].Normalized)) stoppedTokens--;
                if (includesStopword) continue;
                if (options.RespectSentenceBoundaries && tokens[i].SentenceIndex != tokens[i + n - 1].SentenceIndex) continue;
                if (matches is not null)
                {
                    while (matchCursor < matches.Count && matches[matchCursor].Start < tokens[i].Start) matchCursor++;
                    var containsNode = false;
                    for (var m = matchCursor; m < matches.Count && matches[m].Start < tokens[i + n - 1].End; m++)
                        if (matches[m].Start >= tokens[i].Start && matches[m].End <= tokens[i + n - 1].End)
                        { containsNode = true; break; }
                    if (!containsNode) continue;
                }
                var sequence = TokenSequence.Capture(Enumerable.Range(i, n).Select(t => tokens[t].Normalized));
                var key = TokenSequence.Key(sequence);
                if (!aggregate.TryGetValue(key, out var counter)) aggregate[key] = counter = new(sequence);
                counter.Frequency++;
                if (seen.Add(key)) counter.DocumentCount++;
            }
        }
        return aggregate.Values.Select(counter => new NGramRow(TokenSequence.Display(counter.Tokens), counter.Frequency, counter.DocumentCount) { Tokens = counter.Tokens })
            .OrderByDescending(p => p.Frequency).ThenBy(p => p.Phrase, StringComparer.Ordinal).ToArray();
    }

    public CollocationResult Collocates(IReadOnlyList<TextDocument> documents, SearchOptions search,
        int leftWindow = 5, int rightWindow = 5, TokenizationOptions? tokenization = null,
        CancellationToken cancellationToken = default)
    {
        if (leftWindow < 0 || rightWindow < 0 || leftWindow > 10_000 || rightWindow > 10_000)
            throw new ArgumentOutOfRangeException(nameof(leftWindow), global::WordZ.Core.CoreText.Text("左右窗口须分别在 0–10000 词之间。", "Each left and right window must contain 0–10000 tokens."));
        if (leftWindow + rightWindow == 0) throw new ArgumentException(global::WordZ.Core.CoreText.Text("左右窗口不能同时为零。", "The left and right windows cannot both be zero."));
        tokenization = PrepareTokenization(tokenization);
        var include = CandidateFilter(tokenization);
        var candidates = new Dictionary<string, CollocateAccumulator>(StringComparer.Ordinal);
        var corpusFrequency = new Dictionary<string, long>(StringComparer.Ordinal);
        long hitCount = 0, totalTokens = 0, nodeTokenCount = 0, uniqueExposure = 0;
        var docs = UniqueDocuments(documents);
        if (NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend))
        {
            var result = NativeCollocates(docs, search, leftWindow, rightWindow, tokenization, include, false, cancellationToken);
            return new(result.Candidates.Select(row => new CollocateCandidate(row.Word, row.Frequency, row.CorpusFrequency,
                row.HitWindowCount, row.CoOccurrenceRate, row.UniqueWindowFrequency)).ToArray(),
                result.HitCount, result.TotalTokens, result.NodeTokenCount, result.UniqueExposureTokens);
        }
        foreach (var partial in MapDocumentsOrdered(docs,
            document => CollectDocumentLegacyCollocates(document, search, leftWindow, rightWindow, tokenization, cancellationToken), cancellationToken))
        {
            hitCount += partial.Hits; totalTokens += partial.Tokens; nodeTokenCount += partial.NodeTokens; uniqueExposure += partial.UniqueExposure;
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
                    existing.Frequency += counter.Frequency; existing.HitWindowCount += counter.HitWindowCount;
                    existing.UniqueFrequency += counter.UniqueFrequency;
                }
            }
        }
        var rows = candidates.Where(p => include(p.Key)).Select(p => new CollocateCandidate(p.Key, p.Value.Frequency,
            corpusFrequency.GetValueOrDefault(p.Key), p.Value.HitWindowCount,
            hitCount == 0 ? 0 : (double)p.Value.HitWindowCount / hitCount, p.Value.UniqueFrequency))
            .OrderByDescending(p => p.Frequency).ThenBy(p => p.Word, StringComparer.Ordinal).ToArray();
        return new(rows, hitCount, totalTokens, nodeTokenCount, uniqueExposure);
    }

    private LegacyCollocationPartial CollectDocumentLegacyCollocates(TextDocument document, SearchOptions search,
        int leftWindow, int rightWindow, TokenizationOptions tokenization, CancellationToken cancellationToken)
    {
        var candidates = new Dictionary<string, CollocateAccumulator>(StringComparer.Ordinal);
        var corpusFrequency = new Dictionary<string, long>(StringComparer.Ordinal);
        long hitCount = 0, totalTokens = 0, nodeTokenCount = 0, uniqueExposure = 0;
        {
            var tokens = Tokenize(document, tokenization, cancellationToken);
            totalTokens += tokens.Count;
            foreach (var token in tokens) corpusFrequency[token.Normalized] = corpusFrequency.GetValueOrDefault(token.Normalized) + 1;
            var matches = SearchCore(document, tokens, search, tokenization, cancellationToken);
            hitCount += matches.Count;
            var exposure = new bool[tokens.Count];
            foreach (var hit in matches)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (hit.TokenIndex < 0 || hit.TokenLength == 0) continue;
                nodeTokenCount += hit.TokenLength;
                var nodeStart = hit.TokenIndex;
                var nodeEnd = hit.TokenIndex + hit.TokenLength;
                var wordsInWindow = new HashSet<string>(StringComparer.Ordinal);
                var start = Math.Max(0, nodeStart - leftWindow);
                var end = Math.Min(tokens.Count, nodeEnd + rightWindow);
                for (var i = start; i < end; i++)
                {
                    if (i >= nodeStart && i < nodeEnd) continue;
                    if (tokenization.RespectSentenceBoundaries && tokens[i].SentenceIndex != tokens[nodeStart].SentenceIndex) continue;
                    var word = tokens[i].Normalized;
                    if (!candidates.TryGetValue(word, out var counter)) candidates[word] = counter = new();
                    counter.Frequency++;
                    if (wordsInWindow.Add(word)) counter.HitWindowCount++;
                    if (!exposure[i])
                    {
                        exposure[i] = true;
                        uniqueExposure++;
                        counter.UniqueFrequency++;
                    }
                }
            }
        }
        return new(candidates, corpusFrequency, hitCount, totalTokens, nodeTokenCount, uniqueExposure);
    }

    private sealed record LegacyCollocationPartial(Dictionary<string, CollocateAccumulator> Candidates,
        Dictionary<string, long> CorpusFrequency, long Hits, long Tokens, long NodeTokens, long UniqueExposure);

    private IReadOnlyList<TextMatch> SearchCore(TextDocument document, IReadOnlyList<AnalysisToken> tokens,
        SearchOptions search, TokenizationOptions tokenization, CancellationToken cancellationToken, PlotSearchCache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (search.Advanced is not null) return SearchAdvancedCore(document, tokens, search, tokenization, cancellationToken, cache);
        if (string.IsNullOrWhiteSpace(search.Query)) throw new ArgumentException(global::WordZ.Core.CoreText.Text("请输入检索词或表达式。", "Enter a search term or expression."), nameof(search));
        if (search.RegexTimeoutMilliseconds is < 1 or > 60_000) throw new ArgumentOutOfRangeException(nameof(search.RegexTimeoutMilliseconds));
        if (search.MaxMatches is < 1 or > 10_000_000) throw new ArgumentOutOfRangeException(nameof(search.MaxMatches));
        var indexed = TryIndexedLiteral(document, search, tokenization, cancellationToken);
        if (indexed is not null) return indexed;
        var matchingOptions = Prepared(tokenization).Matching(search.CaseSensitive, search.MatchSurface);
        SearchView? view = null;
        if (matchingOptions.LemmatizeEnglish || matchingOptions.ReadPosTags || matchingOptions.Grouping != LexicalGrouping.Surface)
        {
            if (cache is null) view = BuildSearchView(document.Text, tokens, matchingOptions);
            else if (!cache.Views.TryGetValue(matchingOptions, out view))
                cache.Views[matchingOptions] = view = BuildSearchView(document.Text, tokens, matchingOptions);
        }
        var query = search.Query;
        if (matchingOptions.Grouping == LexicalGrouping.Headword && search.Mode == SearchMode.Literal)
        {
            var queryOptions = Prepared(matchingOptions).LiteralQueryProfile.Value;
            query = BuildSearchView(query, Tokenize(new TextDocument("query", "query", query), queryOptions, cancellationToken), queryOptions).Text;
        }
        else if (matchingOptions.LemmatizeEnglish && search.Mode == SearchMode.Literal)
            query = NormalizeQuery(query, search.CaseSensitive);
        var pattern = search.Mode switch
        {
            SearchMode.Literal => string.Join(@"\s+", Regex.Split(query.Trim(), @"\s+").Select(Regex.Escape)),
            SearchMode.Wildcard => WildcardPattern(query),
            SearchMode.Regex => query,
            _ => throw new ArgumentOutOfRangeException(nameof(search.Mode))
        };
        var regexOptions = RegexOptions.CultureInvariant | (search.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        var regex = Prepared(tokenization).SearchRegex(pattern, regexOptions, search.RegexTimeoutMilliseconds);
        if (NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend))
            return NativeSearch(document, tokens, search, query, view, regex, cancellationToken, cache);
        var source = view?.Text ?? document.Text;
        var starts = search.WholeWord ? tokens.Select(t => t.Start).ToHashSet() : null;
        var ends = search.WholeWord ? tokens.Select(t => t.End).ToHashSet() : null;
        var results = new List<TextMatch>();
        var tokenCursor = 0;
        var previousStart = -1;
        var previousLength = -1;
        for (var match = regex.Match(source); match.Success; match = match.NextMatch())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (match.Length == 0) continue;
            var start = view?.Map(match.Index, false) ?? match.Index;
            var end = view?.Map(match.Index + match.Length, true) ?? (match.Index + match.Length);
            if (search.WholeWord && (!starts!.Contains(start) || !ends!.Contains(end))) continue;
            if (start == previousStart && end - start == previousLength) continue;
            if (results.Count >= search.MaxMatches) throw new InvalidOperationException(global::WordZ.Core.CoreText.Text("命中超过 {0:N0} 条，请缩小检索范围。", "More than {0:N0} matches. Narrow the search scope.", search.MaxMatches));
            while (tokenCursor < tokens.Count && tokens[tokenCursor].End <= start) tokenCursor++;
            var first = tokenCursor;
            var last = first;
            while (last < tokens.Count && tokens[last].Start < end) last++;
            results.Add(new(document.Id, document.Name, start, end - start, first < last ? first : -1, last - first));
            previousStart = start;
            previousLength = end - start;
        }
        return results;
    }

    private SearchView BuildSearchView(string source, IReadOnlyList<AnalysisToken> tokens, bool caseSensitive)
        => BuildSearchView(source, tokens, new TokenizationOptions(caseSensitive, true));

    private SearchView BuildSearchView(string source, IReadOnlyList<AnalysisToken> tokens, TokenizationOptions options)
    {
        var builder = new StringBuilder(source.Length);
        var spans = new List<SearchSpan>(tokens.Count);
        var headwordLookup = PrepareHeadwordLookup(options);
        var cursor = 0;
        foreach (var token in tokens)
        {
            if (token.Start > cursor)
            {
                spans.Add(new(cursor, token.Start - cursor, builder.Length, token.Start - cursor));
                builder.Append(source, cursor, token.Start - cursor);
            }
            var lemma = LexicalIdentity(token.Surface, token.Pos, options, headwordLookup).Identity;
            spans.Add(new(token.Start, token.Length, builder.Length, lemma.Length));
            builder.Append(lemma);
            cursor = token.AnnotationEnd ?? token.End;
        }
        if (cursor < source.Length)
        {
            spans.Add(new(cursor, source.Length - cursor, builder.Length, source.Length - cursor));
            builder.Append(source, cursor, source.Length - cursor);
        }
        return new(builder.ToString(), spans);
    }

    private string NormalizeQuery(string query, bool caseSensitive)
    {
        var tokens = Tokenize(new("query", "query", query), new(caseSensitive, true) { UsePersistentIndex = false });
        return BuildSearchView(query, tokens, caseSensitive).Text;
    }

    private string Normalize(string surface, TokenizationOptions options)
    {
        var normalized = Ascii.IsValid(surface) ? surface : surface.Normalize(NormalizationForm.FormC);
        if (options.LemmatizeEnglish && normalized.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '\'' or '’'))
        {
            string lemma;
            if (_customEnglish) { lock (_englishGate) lemma = _english.Lemmatize(normalized.ToLowerInvariant()); }
            else lemma = ((WordNetEnglishLemmatizer)_english).Lemmatize(normalized.ToLowerInvariant(), ExecutionOptions.AnalysisBackend);
            if (options.CaseSensitive && normalized.All(c => !char.IsLetter(c) || char.IsUpper(c))) lemma = lemma.ToUpperInvariant();
            else if (options.CaseSensitive && char.IsUpper(normalized[0])) lemma = char.ToUpperInvariant(lemma[0]) + lemma[1..];
            normalized = lemma;
        }
        return options.CaseSensitive ? normalized : normalized.ToLowerInvariant();
    }

    private static string WildcardPattern(string query)
    {
        var builder = new StringBuilder();
        foreach (var ch in query)
            builder.Append(ch switch { '*' => @"[\p{L}\p{M}\p{N}_]*", '?' => @"[\p{L}\p{M}\p{N}_]", _ => Regex.Escape(ch.ToString()) });
        return builder.ToString();
    }

    private static bool IsHanAt(string text, int offset, out int length)
    {
        if (!Rune.TryGetRuneAt(text, offset, out var rune)) { length = 1; return false; }
        length = rune.Utf16SequenceLength;
        return rune.Value is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF
            or >= 0x20000 and <= 0x323AF;
    }

    private static bool IsSentenceBoundary(string text, int index)
    {
        var ch = text[index];
        return ch == '.' ? !ContinuesEnglishTitle(text, index)
            : ch is '!' or '?' or '。' or '！' or '？' or '\r' or '\n' or '；' or ';';
    }

    private static bool ContinuesEnglishTitle(string text, int period)
    {
        var start = period;
        while (start > 0 && char.IsAsciiLetterOrDigit(text[start - 1]))
        {
            if (period - start == 4) return false;
            start--;
        }
        if (!EnglishTitles.GetAlternateLookup<ReadOnlySpan<char>>().Contains(text.AsSpan(start, period - start)))
            return false;

        var next = period + 1;
        while (next < text.Length && text[next] is not ('\r' or '\n') && char.IsWhiteSpace(text[next])) next++;
        return next < text.Length && Rune.TryGetRuneAt(text, next, out var firstLetter) && Rune.IsLetter(firstLetter);
    }

    private static IReadOnlyList<TextDocument> UniqueDocuments(IReadOnlyList<TextDocument> documents)
    {
        if (documents is Storage.FileCorpusSnapshot) return documents;
        ArgumentNullException.ThrowIfNull(documents);
        var unique = new List<TextDocument>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            ValidateDocument(document);
            if (ids.Add(document.Id)) unique.Add(document);
        }
        return unique;
    }

    private static void ValidateDocument(TextDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(document.Id);
        ArgumentNullException.ThrowIfNull(document.Text);
    }

    private static void AddFrequency(Dictionary<string, FrequencyAccumulator> aggregate, string value, HashSet<string> seen)
    {
        if (!aggregate.TryGetValue(value, out var counter)) aggregate[value] = counter = new();
        counter.Frequency++;
        if (seen.Add(value)) counter.DocumentCount++;
    }

    private sealed class FrequencyAccumulator { public long Frequency; public int DocumentCount; }
    private sealed class SequenceAccumulator(IReadOnlyList<string> tokens)
    {
        public IReadOnlyList<string> Tokens { get; } = TokenSequence.Capture(tokens);
        public long Frequency;
        public int DocumentCount;
    }
    private sealed class CollocateAccumulator { public long Frequency; public long HitWindowCount; public long UniqueFrequency; }
    private readonly record struct SearchSpan(int SourceStart, int SourceLength, int SearchStart, int SearchLength);

    private sealed record SearchView(string Text, List<SearchSpan> Spans)
    {
        public int Map(int offset, bool end)
        {
            if (Spans.Count == 0) return offset;
            if (end && offset == 0) return Spans[0].SourceStart;
            var position = end ? offset - 1 : offset;
            var lo = 0; var hi = Spans.Count - 1;
            while (lo <= hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (Spans[mid].SearchStart <= position) lo = mid + 1; else hi = mid - 1;
            }
            if (hi < 0) return offset;
            var span = Spans[hi];
            var within = position - span.SearchStart;
            if (within >= span.SearchLength) return span.SourceStart + span.SourceLength;
            return span.SourceLength == span.SearchLength ? span.SourceStart + within + (end ? 1 : 0)
                : span.SourceStart + (end ? span.SourceLength : 0);
        }
    }
}
