using WordZ.Core.Analysis;
using WordZ.Workflows;

namespace WordZ.Workflows.Tests;

public sealed class PlotOverlayTests
{
    [Theory]
    [InlineData(AnalysisBackend.Managed)]
    [InlineData(AnalysisBackend.Auto)]
    public void OverlaysShareOneTokenizationAndMatchIndependentQueries(AnalysisBackend backend)
    {
        var segmenter = new CountingSegmenter();
        var policy = new AnalysisExecutionOptions { AnalysisBackend = backend };
        var engine = new TextAnalysisService(chinese: segmenter, executionOptions: policy);
        var reference = new TextAnalysisService(chinese: new CountingSegmenter(), executionOptions: policy);
        var document = new TextDocument("id", "source", "🙂 中文 Fox fox red blue red.");
        var primary = new SearchOptions("fox")
        {
            Advanced = new([new("bl.e", SearchMode.Regex), new("Fox", CaseSensitive: true) { MatchSurface = true }],
                [new(new("red"), 0, 1)])
        };
        var options = new TokenizationOptions
        {
            Grouping = LexicalGrouping.Headword,
            HeadwordMap = new Dictionary<string, string> { ["red"] = "color" }
        };
        var request = new AnalysisRequest("plot", [document], [], primary, options, 2, 2, 2,
            research: ResearchParameters.Default with { PlotQueries = "red\nbl.e\nred\nmissing\nFox" });
        var plot = Assert.Single(new AnalysisCalculator(engine).Calculate(request).Plots!);
        Assert.Equal(1, segmenter.Calls);
        var tokens = reference.Tokenize(document, options);
        Assert.Equal(tokens.Select(t => t.Start), plot.TokenStarts!);
        Assert.Equal(tokens.Select(t => t.End), plot.TokenEnds!);
        var layers = plot.Layers!;
        Assert.Equal(new[] { "fox", "red", "bl.e", "missing", "Fox" }, layers.Select(layer => layer.Query));
        foreach (var layer in layers)
            Assert.Equal(reference.Search(document, layer.Search!, options).ToArray(), layer.Matches.ToArray());
        Assert.NotEmpty(plot.Matches);
        Assert.Equal(layers[0].Matches, plot.Matches);
        Assert.Throws<OperationCanceledException>(() => engine.SearchPlotLayers(document, [primary], options, new(true)));
    }

    [Fact]
    public void IndexedPlotQueriesContinueToUseLiteralPostings()
    {
        var cache = new RecordingCache();
        var engine = new TextAnalysisService(tokenCache: cache);
        var document = new TextDocument("id", "source", "red green red");
        var result = engine.SearchPlotLayers(document, [new("red"), new("green")]);
        Assert.Equal(1, cache.Reads);
        Assert.Equal(new[] { "red", "green" }, cache.Searches);
        Assert.Equal(new[] { 0, 10 }, result.Matches[0].Select(hit => hit.Start));
        Assert.Equal(4, Assert.Single(result.Matches[1]).Start);
    }

    private sealed class CountingSegmenter : IChineseWordSegmenter
    {
        internal int Calls { get; private set; }
        public IEnumerable<string> Segment(string text, CancellationToken cancellationToken = default)
        {
            Calls++;
            return [text];
        }
    }

    private sealed class RecordingCache : IAnalysisTokenCache
    {
        private IReadOnlyList<AnalysisToken> _tokens = [];
        internal int Reads { get; private set; }
        internal List<string> Searches { get; } = [];
        public IReadOnlyList<AnalysisToken>? TryRead(TextDocument doc, string fingerprint, CancellationToken ct)
        {
            Reads++;
            return null;
        }
        public void Write(TextDocument doc, string fingerprint, IReadOnlyList<AnalysisToken> tokens, CancellationToken ct)
            => _tokens = tokens;
        public IReadOnlyList<TextMatch>? TrySearchLiteral(TextDocument doc, string fingerprint, string query, int max, CancellationToken ct)
        {
            Searches.Add(query);
            return _tokens.Select((t, i) => new TextMatch(doc.Id, doc.Name, t.Start, t.Length, i, 1))
                .Where(h => _tokens[h.TokenIndex].Normalized == query).ToArray();
        }
    }
}
