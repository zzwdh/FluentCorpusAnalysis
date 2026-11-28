namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    /// <summary>
    /// Frequency and sentence range use the same selected normalization base. Sentences with
    /// no tokens are excluded. Overview metrics always describe the complete token population;
    /// stopwords filter rows and the Included counts, without changing the denominators.
    /// </summary>
    public CorpusProfile AnalyzeCorpus(IReadOnlyList<TextDocument> documents,
        TokenizationOptions? tokenization = null, double normalizationBase = 10_000,
        int sttrSegmentSize = 1_000, CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(normalizationBase) || normalizationBase <= 0 || normalizationBase > 1_000_000_000)
            throw new ArgumentOutOfRangeException(nameof(normalizationBase));
        if (sttrSegmentSize < 1 || sttrSegmentSize > 1_000_000)
            throw new ArgumentOutOfRangeException(nameof(sttrSegmentSize));
        cancellationToken.ThrowIfCancellationRequested();
        tokenization = PrepareTokenization(tokenization);
        var include = CandidateFilter(tokenization);
        var docs = UniqueDocuments(documents);
        var profile = NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend)
            ? AnalyzeNativeCorpus(docs, tokenization, sttrSegmentSize, cancellationToken)
            : AnalyzeManagedCorpus(docs, tokenization, sttrSegmentSize, cancellationToken).AsCounts();
        var included = profile.OrderedRows(include);
        var rows = new CorpusFrequencyRow[profile.Types];
        int rowCount = 0;
        long includedTokens = 0;
        foreach (var word in included)
        {
            cancellationToken.ThrowIfCancellationRequested();
            includedTokens += word.Frequency;
            rows[rowCount] = new(rowCount + 1, word.Word, word.Frequency,
                profile.Tokens == 0 ? 0 : word.Frequency / (double)profile.Tokens * normalizationBase,
                word.SentenceRange, profile.Sentences == 0 ? 0 : word.SentenceRange / (double)profile.Sentences * normalizationBase,
                word.DocumentCount);
            rowCount++;
        }
        if (rowCount != rows.Length) Array.Resize(ref rows, rowCount);
        var overview = new CorpusOverview(profile.Tokens, profile.Types, profile.Tokens == 0 ? 0 : profile.Types / (double)profile.Tokens,
            profile.Segments == 0 ? null : profile.SegmentTypes / (double)profile.Segments / sttrSegmentSize,
            profile.Sentences, docs.Count, sttrSegmentSize, profile.Segments, includedTokens, rows.Length);
        return new(rows, overview, normalizationBase);
    }

    private DocumentProfile AnalyzeManagedCorpus(IReadOnlyList<TextDocument> docs, TokenizationOptions tokenization,
        int sttrSegmentSize, CancellationToken cancellationToken)
    {
        var words = new Dictionary<string, ProfileAccumulator>(StringComparer.Ordinal);
        long total = 0, sentenceCount = 0, segmentCount = 0, segmentTypeSum = 0;
        foreach (var partial in MapDocumentsOrdered(docs, document => AnalyzeDocumentProfile(document, tokenization, sttrSegmentSize, cancellationToken), cancellationToken))
        {
            total += partial.Tokens; sentenceCount += partial.Sentences;
            segmentCount += partial.Segments; segmentTypeSum += partial.SegmentTypes;
            foreach (var (identity, counts) in partial.Words)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!words.TryGetValue(identity, out var word)) words[identity] = word = new();
                word.Frequency += counts.Frequency; word.DocumentCount += counts.DocumentCount; word.SentenceRange += counts.SentenceRange;
            }
        }
        return new(words, total, sentenceCount, segmentCount, segmentTypeSum);
    }

    private DocumentProfile AnalyzeDocumentProfile(TextDocument document, TokenizationOptions tokenization,
        int sttrSegmentSize, CancellationToken cancellationToken)
    {
        var words = new Dictionary<string, ProfileAccumulator>(StringComparer.Ordinal);
        long total = 0, sentenceCount = 0, segmentCount = 0, segmentTypeSum = 0;
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tokens = Tokenize(document, tokenization, cancellationToken);
            var lastSentence = -1;
            var segmentTypes = new HashSet<string>(StringComparer.Ordinal);
            var segmentTokens = 0;
            foreach (var token in tokens)
            {
                cancellationToken.ThrowIfCancellationRequested();
                total++;
                if (lastSentence != token.SentenceIndex)
                {
                    sentenceCount++;
                    lastSentence = token.SentenceIndex;
                }
                if (!words.TryGetValue(token.Normalized, out var word))
                    words[token.Normalized] = word = new ProfileAccumulator();
                word.Frequency++;
                if (word.DocumentCount == 0)
                {
                    word.DocumentCount++;
                    word.SentenceRange++;
                    word.LastSentence = token.SentenceIndex;
                }
                else if (word.LastSentence != token.SentenceIndex)
                {
                    word.SentenceRange++;
                    word.LastSentence = token.SentenceIndex;
                }
                segmentTypes.Add(token.Normalized);
                if (++segmentTokens == sttrSegmentSize)
                {
                    segmentTypeSum += segmentTypes.Count;
                    segmentCount++;
                    segmentTokens = 0;
                    segmentTypes.Clear();
                }
            }
            // Each document's incomplete final segment is excluded; segments never join documents.
        }
        return new(words, total, sentenceCount, segmentCount, segmentTypeSum);
    }

    public IReadOnlySet<string> NormalizeStopwords(IEnumerable<string> words, TokenizationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(words);
        options = PrepareTokenization(options);
        var headwordLookup = PrepareHeadwordLookup(options);
        return words.Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => NormalizeCandidateWord(w.Trim(), options, headwordLookup))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Build frequencies once and use the row overload for successive keystrokes.</summary>
    public IReadOnlyList<string> SuggestWords(IReadOnlyList<TextDocument> documents, string prefix,
        TokenizationOptions? tokenization = null, int limit = 12, CancellationToken cancellationToken = default)
        => SuggestWords(WordFrequencies(documents, tokenization, cancellationToken).Rows,
            prefix, tokenization, limit, cancellationToken);

    public IReadOnlyList<string> SuggestWords(IReadOnlyList<WordFrequencyRow> frequencies, string prefix,
        TokenizationOptions? tokenization = null, int limit = 12, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frequencies);
        ArgumentNullException.ThrowIfNull(prefix);
        if (limit < 1 || limit > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(prefix)) return [];
        tokenization = PrepareTokenization(tokenization);
        // A partial word is not lemmatized: e.g. "runn" is a prefix, not a complete lemma query.
        var normalizedPrefix = Normalize(prefix.Trim(), tokenization with { LemmatizeEnglish = false });
        var include = CandidateFilter(tokenization);
        var candidates = new List<WordFrequencyRow>();
        foreach (var row in frequencies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.Word.StartsWith(normalizedPrefix, StringComparison.Ordinal) && include(row.Word))
                candidates.Add(row);
        }
        return candidates.OrderByDescending(r => r.Frequency).ThenBy(r => r.Word, StringComparer.Ordinal)
            .Select(r => r.Word).Distinct(StringComparer.Ordinal).Take(limit).ToArray();
    }

    private IReadOnlySet<string> NormalizedStopwords(TokenizationOptions? options)
    {
        if (options is null) return EmptyStopwords;
        var words = (options.Stopwords ?? EmptyStopwords).Concat(options.StopwordLists?.SelectMany(l => l) ?? []);
        return NormalizeStopwords(words, options);
    }

    private static readonly IReadOnlySet<string> EmptyStopwords = new HashSet<string>(StringComparer.Ordinal);

    private sealed class ProfileAccumulator
    {
        public long Frequency;
        public long SentenceRange;
        public int DocumentCount;
        public int LastSentence = -1;
    }

    private readonly record struct ProfileEntry(string Word, long Frequency, long SentenceRange, int DocumentCount);

    private sealed record ProfileCounts(Func<Func<string, bool>, IEnumerable<ProfileEntry>> OrderedRows,
        int Types, long Tokens, long Sentences, long Segments, long SegmentTypes);

    private sealed record DocumentProfile(Dictionary<string, ProfileAccumulator> Words,
        long Tokens, long Sentences, long Segments, long SegmentTypes)
    {
        public ProfileCounts AsCounts() => new(OrderedRows, Words.Count, Tokens, Sentences, Segments, SegmentTypes);

        private IEnumerable<ProfileEntry> OrderedRows(Func<string, bool> include) =>
            Words.Where(p => include(p.Key)).OrderByDescending(p => p.Value.Frequency)
                .ThenBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => new ProfileEntry(p.Key, p.Value.Frequency, p.Value.SentenceRange, p.Value.DocumentCount));
    }
}
