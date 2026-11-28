using System.Collections.Immutable;
using WordZ.Core.Analysis;

namespace WordZ.Workflows;

public interface IFrequencyResultRows : IImmutableResultRows
{
    IReadOnlyList<ResultRow> CreateView(string filter, IReadOnlyList<int> columns, int sortColumn, bool descending, System.Globalization.CultureInfo culture);
}

// Presentation metadata is toolkit independent; the window owns its actual controls and layout state.
public sealed record ResultColumn(string Name, double Width, string? Format = null, string? ToolTip = null, bool HiddenByDefault = false);

public sealed record ResultRow
{
    public ResultRow(object?[] Values, string? DocumentId = null, int Start = 0, int Length = 0,
        string? LocatePhrase = null, ResearchConcordanceQuery? Lookup = null, KwicRowContext? Kwic = null,
        ResultDetail? Detail = null, IReadOnlyList<TextDocument>? Sources = null, string? LinkUnavailableReason = null)
    {
        this.Values = Array.AsReadOnly(Values.ToArray());
        this.DocumentId = DocumentId; this.Start = Start; this.Length = Length;
        this.LocatePhrase = LocatePhrase;
        this.Lookup = Lookup is null ? null : AnalysisOptionsSnapshot.Concordance(Lookup);
        this.Kwic = Kwic; this.Detail = Detail;
        this.Sources = Sources is null ? null : SnapshotList<TextDocument>.Capture(Sources);
        this.LinkUnavailableReason = LinkUnavailableReason;
    }

    public IReadOnlyList<object?> Values { get; }
    public string? DocumentId { get; }
    public int Start { get; }
    public int Length { get; }
    public string? LocatePhrase { get; }
    public ResearchConcordanceQuery? Lookup { get; }
    public KwicRowContext? Kwic { get; }
    public ResultDetail? Detail { get; }
    public IReadOnlyList<TextDocument>? Sources { get; }
    public string? LinkUnavailableReason { get; }
}

public sealed class ResultDetail(string Title, IReadOnlyList<ResultColumn> Columns, IReadOnlyList<ResultRow> Rows)
{
    public string Title { get; } = Title;
    public IReadOnlyList<ResultColumn> Columns { get; } = Array.AsReadOnly(Columns.ToArray());
    public IReadOnlyList<ResultRow> Rows { get; } = Array.AsReadOnly(Rows.ToArray());
}

public sealed class KwicRowContext(IReadOnlyList<string> LeftWords, IReadOnlyList<string> RightWords)
{
    public IReadOnlyList<string> LeftWords { get; } = Array.AsReadOnly(LeftWords.ToArray());
    public IReadOnlyList<string> RightWords { get; } = Array.AsReadOnly(RightWords.ToArray());
}

public sealed class CalculationResult(IReadOnlyList<ResultColumn> Columns, IReadOnlyList<ResultRow> Rows,
    IReadOnlyList<PlotDocument>? Plots = null, CorpusOverview? Overview = null, string? Summary = null)
{
    public IReadOnlyList<ResultColumn> Columns { get; } = Array.AsReadOnly(Columns.ToArray());
    public IReadOnlyList<ResultRow> Rows { get; } = Rows is IImmutableResultRows ? Rows : Array.AsReadOnly(Rows.ToArray());
    public IReadOnlyList<PlotDocument>? Plots { get; } = Plots is null ? null : Array.AsReadOnly(Plots.ToArray());
    public CorpusOverview? Overview { get; } = Overview;
    public string? Summary { get; } = Summary;
}

public sealed class PlotLayer(string Query, IReadOnlyList<TextMatch> Matches, SearchOptions? Search = null)
{
    public string Query { get; } = Query;
    public IReadOnlyList<TextMatch> Matches { get; } = Array.AsReadOnly(Matches.ToArray());
    public SearchOptions? Search { get; } = Search is null ? null : AnalysisOptionsSnapshot.Search(Search);
}

public sealed class PlotDocument(TextDocument Document, IReadOnlyList<TextMatch> Matches,
    IReadOnlyList<PlotLayer>? Layers = null, int TokenCount = 0, IReadOnlyList<int>? TokenStarts = null,
    IReadOnlyList<int>? TokenEnds = null)
{
    public TextDocument Document { get; } = Document;
    public IReadOnlyList<TextMatch> Matches { get; } = Array.AsReadOnly(Matches.ToArray());
    public IReadOnlyList<PlotLayer>? Layers { get; } = Layers is null ? null : Array.AsReadOnly(Layers.ToArray());
    public int TokenCount { get; } = TokenCount;
    public IReadOnlyList<int>? TokenStarts { get; } = TokenStarts?.ToImmutableArray();
    public IReadOnlyList<int>? TokenEnds { get; } = TokenEnds?.ToImmutableArray();
}
