namespace WordZ.Core.Analysis;

/// <summary>Immutable source text. All positions in this namespace are UTF-16 character offsets.</summary>
public sealed record TextDocument(string Id, string Name, string Text);

public sealed record TokenizationOptions(bool CaseSensitive = false, bool LemmatizeEnglish = false,
    bool RespectSentenceBoundaries = true, IReadOnlySet<string>? Stopwords = null)
{
    public LexicalGrouping Grouping { get; init; } = LexicalGrouping.Surface;
    public IReadOnlyDictionary<string, string>? HeadwordMap { get; init; }
    public bool ReadPosTags { get; init; }
    public string PosDelimiter { get; init; } = "/";
    public string? TokenPattern { get; init; }
    public int TokenPatternTimeoutMilliseconds { get; init; } = 2000;
    public IReadOnlyList<string>? CustomChineseWords { get; init; }
    public IReadOnlyList<IReadOnlySet<string>>? StopwordLists { get; init; }
    public IReadOnlyList<IReadOnlySet<string>>? AllowwordLists { get; init; }
    public WordListCombination AllowlistMode { get; init; } = WordListCombination.Any;
    public bool ExcludePunctuation { get; init; } = true;
    public bool UsePersistentIndex { get; init; } = true;
}

public sealed record AnalysisToken(string Surface, string Normalized, int Start, int Length, int SentenceIndex)
{
    public int End => Start + Length;
    public string? Headword { get; init; }
    public string? Pos { get; init; }
    /// <summary>End of an explicit source annotation, excluding following whitespace.</summary>
    public int? AnnotationEnd { get; init; }
}

public enum SearchMode { Literal, Wildcard, Regex }

/// <summary>Regex operates on source text, or on a position-mapped lemmatized view when enabled.</summary>
public sealed record SearchOptions(string Query, SearchMode Mode = SearchMode.Literal,
    bool WholeWord = true, bool CaseSensitive = false, int RegexTimeoutMilliseconds = 2000,
    int MaxMatches = 1_000_000)
{
    public AdvancedQueryPlan? Advanced { get; init; }
    public bool MatchSurface { get; init; }
}

public sealed record TextMatch(string DocumentId, string DocumentName, int Start, int Length,
    int TokenIndex, int TokenLength)
{
    public int End => Start + Length;
}

public sealed record KwicHit(string DocumentId, string DocumentName, int Start, int Length,
    string Left, string Match, string Right, int TokenIndex, int TokenLength);

public sealed record NGramRow(string Phrase, long Frequency, int DocumentCount)
{
    public IReadOnlyList<string>? Tokens { get; init; }
}
public sealed record WordFrequencyRow(string Word, long Frequency, int DocumentCount);
public sealed record WordFrequencyResult(IReadOnlyList<WordFrequencyRow> Rows, long TotalTokens, int DocumentCount);

public sealed record CorpusFrequencyRow(int Rank, string Word, long Frequency, double NormalizedFrequency,
    long SentenceRange, double NormRange, int DocumentCount);

/// <summary>TTR/STTR are fractions (0–1). STTR is null when no complete segment exists.</summary>
public sealed record CorpusOverview(long Tokens, long Types, double TTR, double? STTR,
    long SentenceCount, int DocumentCount, int SttrSegmentSize, long SttrSegmentCount,
    long IncludedTokens, long IncludedTypes);

public sealed record CorpusProfile(IReadOnlyList<CorpusFrequencyRow> Rows, CorpusOverview Overview,
    double NormalizationBase);

/// <param name="Frequency">Raw occurrences summed over all hit windows; overlapping positions can repeat.</param>
/// <param name="HitWindowCount">Number of hit windows containing this word, counted once per window.</param>
/// <param name="UniqueWindowFrequency">Unique source token positions in the union of windows.</param>
public sealed record CollocateCandidate(string Word, long Frequency, long CorpusFrequency,
    long HitWindowCount, double CoOccurrenceRate, long UniqueWindowFrequency = 0);

/// <param name="UniqueExposureTokens">Unique source token positions in the union of context windows.
/// Each window excludes its own node; another node inside the window remains eligible.</param>
public sealed record CollocationResult(IReadOnlyList<CollocateCandidate> Candidates, long HitCount,
    long TotalTokens, long NodeTokenCount, long UniqueExposureTokens = 0);

public interface IChineseWordSegmenter
{
    IEnumerable<string> Segment(string text, CancellationToken cancellationToken = default);
}

public interface IEnglishLemmatizer
{
    string Lemmatize(string word);
}
