using WordZ.Core.Analysis;

namespace WordZ.Workflows;

/// <summary>A request detached from controls and from caller-owned mutable configuration collections.</summary>
public sealed class AnalysisRequest
{
    public AnalysisRequest(string route, IReadOnlyList<TextDocument> documents, IReadOnlyList<TextDocument> references,
        SearchOptions search, TokenizationOptions tokenization, int n, int left, int right,
        double normalizationBase = 10000, int sttrSegmentSize = 1000, ResearchParameters? research = null,
        ResearchConcordanceQuery? concordanceQuery = null, ResearchFrequencyList? referenceList = null)
    {
        Route = route;
        Documents = SnapshotList<TextDocument>.Capture(documents);
        References = SnapshotList<TextDocument>.Capture(references);
        Search = AnalysisOptionsSnapshot.Search(search);
        Tokenization = AnalysisOptionsSnapshot.Tokenization(tokenization);
        N = n; Left = left; Right = right;
        NormalizationBase = normalizationBase; SttrSegmentSize = sttrSegmentSize;
        Research = research ?? ResearchParameters.Default;
        ConcordanceQuery = concordanceQuery is null ? null : AnalysisOptionsSnapshot.Concordance(concordanceQuery);
        ReferenceList = referenceList is null ? null : referenceList with
        {
            Rows = Array.AsReadOnly(referenceList.Rows.Select(row => row with
            {
                Tokens = row.Tokens is null ? null : TokenSequence.Capture(row.Tokens),
                OpenSlotPositions = row.OpenSlotPositions is null ? null : Array.AsReadOnly(row.OpenSlotPositions.ToArray())
            }).ToArray())
        };
    }

    public string Route { get; }
    public IReadOnlyList<TextDocument> Documents { get; }
    public IReadOnlyList<TextDocument> References { get; }
    public SearchOptions Search { get; }
    public TokenizationOptions Tokenization { get; }
    public int N { get; }
    public int Left { get; }
    public int Right { get; }
    public double NormalizationBase { get; }
    public int SttrSegmentSize { get; }
    public ResearchParameters Research { get; }
    public ResearchConcordanceQuery? ConcordanceQuery { get; }
    public ResearchFrequencyList? ReferenceList { get; }
}
