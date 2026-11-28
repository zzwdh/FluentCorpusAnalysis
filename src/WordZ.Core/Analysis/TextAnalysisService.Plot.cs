using System.Collections.Immutable;

namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    /// <summary>Searches every overlay against the same source tokens and returns their UTF-16 coordinates.</summary>
    public (IReadOnlyList<IReadOnlyList<TextMatch>> Matches, ImmutableArray<int> TokenStarts, ImmutableArray<int> TokenEnds)
        SearchPlotLayers(TextDocument document, IReadOnlyList<SearchOptions> layers, TokenizationOptions? options = null,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layers);
        options = PrepareTokenization(options);
        var tokens = Tokenize(document, options, cancellationToken);
        var cache = new PlotSearchCache();
        var hits = new IReadOnlyList<TextMatch>[layers.Count];
        for (var i = 0; i < layers.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hits[i] = SearchCore(document, tokens, layers[i], options, cancellationToken, cache);
        }

        var starts = ImmutableArray.CreateBuilder<int>(tokens.Count);
        var ends = ImmutableArray.CreateBuilder<int>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var token = tokens[i];
            starts.Add(token.Start);
            ends.Add(token.End);
        }
        return (hits, starts.MoveToImmutable(), ends.MoveToImmutable());
    }

    // All entries belong to a single document and request, including nested advanced queries.
    private sealed class PlotSearchCache
    {
        internal NativeTokenBounds[]? Bounds;
        internal Dictionary<TokenizationOptions, SearchView> Views { get; } = new(ReferenceEqualityComparer.Instance);
    }
}
