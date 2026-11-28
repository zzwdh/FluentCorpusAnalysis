using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WordZ.Core.Analysis;

public enum LexicalGrouping { Surface, Headword, Pos, HeadwordPos }
public enum WordListCombination { Any, All }

public interface IAnalysisTokenCache
{
    IReadOnlyList<AnalysisToken>? TryRead(TextDocument document, string fingerprint, CancellationToken cancellationToken = default);
    void Write(TextDocument document, string fingerprint, IReadOnlyList<AnalysisToken> tokens, CancellationToken cancellationToken = default);
    IReadOnlyList<TextMatch>? TrySearchLiteral(TextDocument document, string fingerprint, string normalizedQuery, int maxMatches,
        CancellationToken cancellationToken = default) => null;
}

public sealed record LexicalMember(string Group, string Surface, string Headword, string? Pos, long Frequency, int DocumentRange);

public sealed partial class TextAnalysisService
{
    /// <summary>
    /// Stable identity of the complete analysis profile, including row filters and sentence policy.
    /// Sessions and result caches use this identity; persistent token indexes use <see cref="TokenIndexFingerprint"/>.
    /// </summary>
    public static string TokenizationFingerprint(TokenizationOptions? options = null)
        => Prepared(options).FullFingerprint.Value;

    private static string TokenizationFingerprintCore(TokenizationOptions options)
    {
        options ??= new();
        var canonical = new
        {
            Version = 4, options.CaseSensitive, options.LemmatizeEnglish, options.RespectSentenceBoundaries,
            options.Grouping, options.ReadPosTags, options.PosDelimiter, options.TokenPattern,
            options.TokenPatternTimeoutMilliseconds, options.ExcludePunctuation, options.AllowlistMode,
            Headwords = options.HeadwordMap?.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new[] { p.Key, p.Value }).ToArray(),
            Chinese = options.CustomChineseWords?.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            Stopwords = options.Stopwords?.Order(StringComparer.Ordinal).ToArray(),
            Stops = options.StopwordLists?.Select(l => l.Order(StringComparer.Ordinal).ToArray()).OrderBy(l => string.Join('\n', l), StringComparer.Ordinal).ToArray(),
            Allows = options.AllowwordLists?.Select(l => l.Order(StringComparer.Ordinal).ToArray()).OrderBy(l => string.Join('\n', l), StringComparer.Ordinal).ToArray()
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical))));
    }

    /// <summary>
    /// Stable identity of rules that produce tokens, lexical annotations and original source positions.
    /// Row filters and the policy for combining tokens across sentences do not change stored tokens.
    /// The separate identity intentionally invalidates indexes made with the older complete profile key.
    /// </summary>
    public static string TokenIndexFingerprint(TokenizationOptions? options = null)
        => Prepared(options).IndexFingerprint.Value;

    private static string TokenIndexFingerprintCore(TokenizationOptions options)
    {
        options ??= new();
        var canonical = new
        {
            TokenIndexVersion = 2, options.CaseSensitive, options.LemmatizeEnglish,
            options.Grouping, options.ReadPosTags, options.PosDelimiter, options.TokenPattern,
            options.TokenPatternTimeoutMilliseconds, options.ExcludePunctuation,
            Headwords = options.HeadwordMap?.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new[] { p.Key, p.Value }).ToArray(),
            Chinese = options.CustomChineseWords?.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical))));
    }

    public IReadOnlyList<LexicalMember> LexicalMembers(IReadOnlyList<TextDocument> documents,
        TokenizationOptions? options = null, CancellationToken cancellationToken = default)
    {
        options = PrepareTokenization(options);
        var counts = new Dictionary<(string Group, string Surface, string Headword, string? Pos), (long Count, HashSet<string> Documents)>();
        var included = CandidateFilter(options);
        var docs = UniqueDocuments(documents);
        if (docs.Count == 1 && NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend))
            return CountNativeLexicalMembers(docs[0], options, included, cancellationToken);
        if (docs.Count > 1)
        {
            foreach (var partial in MapDocumentsOrdered(docs,
                document => (document.Id, Rows: LexicalMembers(new[] { document }, options, cancellationToken)), cancellationToken))
            foreach (var row in partial.Rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = (row.Group, row.Surface, row.Headword, row.Pos);
                if (!counts.TryGetValue(key, out var counter)) counter = (0, new(StringComparer.Ordinal));
                counter.Documents.Add(partial.Id); counts[key] = (counter.Count + row.Frequency, counter.Documents);
            }
            return counts.Select(p => new LexicalMember(p.Key.Group, p.Key.Surface, p.Key.Headword, p.Key.Pos, p.Value.Count, p.Value.Documents.Count))
                .OrderBy(p => p.Group, StringComparer.Ordinal).ThenByDescending(p => p.Frequency).ThenBy(p => p.Surface, StringComparer.Ordinal).ToArray();
        }
        foreach (var document in docs)
        foreach (var token in Tokenize(document, options, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!included(token.Normalized)) continue;
            var key = (token.Normalized, token.Surface, token.Headword ?? token.Normalized, token.Pos);
            if (!counts.TryGetValue(key, out var counter)) counter = (0, new(StringComparer.Ordinal));
            counter.Documents.Add(document.Id); counts[key] = (counter.Count + 1, counter.Documents);
        }
        return counts.Select(p => new LexicalMember(p.Key.Group, p.Key.Surface, p.Key.Headword, p.Key.Pos, p.Value.Count, p.Value.Documents.Count))
            .OrderBy(p => p.Group, StringComparer.Ordinal).ThenByDescending(p => p.Frequency).ThenBy(p => p.Surface, StringComparer.Ordinal).ToArray();
    }

    public IReadOnlyList<LexicalMember> GetLexicalMembers(IReadOnlyList<TextDocument> documents,
        TokenizationOptions? options = null, CancellationToken cancellationToken = default)
        => LexicalMembers(documents, options, cancellationToken);

    private Func<string, bool> CandidateFilter(TokenizationOptions? options)
    {
        options = PrepareTokenization(options);
        return _candidatePredicates.GetValue(options, profile => new(BuildCandidateFilter(profile))).Include;
    }

    private Func<string, bool> BuildCandidateFilter(TokenizationOptions options)
    {
        var stops = NormalizedStopwords(options);
        var allows = options.AllowwordLists?.Select(l => NormalizeStopwords(l, options)).ToArray() ?? [];
        return word => !stops.Contains(word)
            && (!options.ExcludePunctuation || options.Grouping == LexicalGrouping.Pos || word.EnumerateRunes().Any(Rune.IsLetterOrDigit))
            && (allows.Length == 0 || (options.AllowlistMode == WordListCombination.All ? allows.All(l => l.Contains(word)) : allows.Any(l => l.Contains(word))));
    }
}
