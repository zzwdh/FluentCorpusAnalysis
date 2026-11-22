namespace WordZ.Core.Analysis;

public enum ContextUnit { Characters, Words }
public enum ClusterNodePosition { Anywhere, Left, Right, EitherEdge }
public enum ResearchItemSource { Word, Cluster, NGram, Collocate }

public sealed record ResearchFrequencyRow(string Item, long Frequency, int DocumentRange,
    long SentenceRange = 0, long LeftFrequency = 0, long RightFrequency = 0)
{
    public IReadOnlyList<string>? Tokens { get; init; }
    public IReadOnlyList<int>? OpenSlotPositions { get; init; }
}

/// <summary>Population counts the same opportunities as Frequency, before stopword row filtering.</summary>
public sealed record ResearchFrequencyList(IReadOnlyList<ResearchFrequencyRow> Rows, long Population,
    int DocumentCount, ResearchItemSource Source, string PopulationDescription)
{
    public bool HasDocumentRanges { get; init; } = true;
    public bool HasSentenceRanges { get; init; } = true;
}

/// <summary>
/// SequenceTokens matches contiguous analysis tokens; "*" matches one token. A nonempty Search
/// additionally constrains the node within that sequence. Collocate filters node hits by context.
/// Sequence and collocate lookups retain original UTF-16 positions, including intervening punctuation.
/// </summary>
public sealed record ResearchConcordanceQuery(SearchOptions Search, IReadOnlyList<string>? SequenceTokens = null,
    string? Collocate = null, int LeftWindow = 5, int RightWindow = 5,
    ClusterNodePosition NodePosition = ClusterNodePosition.Anywhere)
{
    /// <summary>Null retains legacy '*' inference; an explicit list distinguishes a literal '*' token.</summary>
    public IReadOnlyList<int>? OpenSlotPositions { get; init; }
}

/// <summary>Context words are normalized and nearest-first, with at most 32 words per side.</summary>
public sealed record ResearchKwicHit(KwicHit Hit, IReadOnlyList<string> LeftWords, IReadOnlyList<string> RightWords);

public sealed record SlotVariantCount(string Word, long Frequency);

/// <summary>Position is zero-based. Ttr is a fraction; Entropy is Shannon entropy in bits.</summary>
public sealed record OpenSlotStatistic(int Position, long Tokens, long Types, double Ttr, double Entropy,
    IReadOnlyList<SlotVariantCount> Variants);

public sealed record ResearchSequenceVariant(string Phrase, long Frequency, int DocumentRange)
{
    public IReadOnlyList<string>? Tokens { get; init; }
}

/// <summary>SentenceRange counts distinct source sentences containing an occurrence's first token.</summary>
public sealed record ResearchSequenceRow(string Pattern, long Frequency, int DocumentRange,
    IReadOnlyList<string> PatternTokens, IReadOnlyList<ResearchSequenceVariant> Variants,
    IReadOnlyList<OpenSlotStatistic> Slots, long SentenceRange = 0);

public sealed record ResearchSequenceResult(IReadOnlyList<ResearchSequenceRow> Rows, long Population, int DocumentCount);

/// <summary>
/// Frequency/LeftFrequency/RightFrequency count occurrences per node window, including repeated
/// exposure from overlapping windows. UniqueWindowFrequency counts each exposed source token once.
/// </summary>
public sealed record ResearchCollocateCandidate(string Word, long Frequency, long LeftFrequency,
    long RightFrequency, int DocumentRange, long CorpusFrequency, long HitWindowCount,
    double CoOccurrenceRate, long UniqueWindowFrequency, long SentenceRange = 0);

/// <summary>
/// RawExposureTokens is the population for raw per-hit Frequency. UniqueExposureTokens is the
/// population for UniqueWindowFrequency and a source-token association contingency table.
/// Context excludes each hit's own node; other nodes remain eligible context tokens.
/// </summary>
public sealed record ResearchCollocationResult(IReadOnlyList<ResearchCollocateCandidate> Candidates,
    long HitCount, long TotalTokens, long NodeTokenCount, long UniqueExposureTokens,
    long RawExposureTokens, int DocumentCount);
