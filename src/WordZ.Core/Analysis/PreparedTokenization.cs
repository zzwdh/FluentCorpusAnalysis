using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    private static readonly ConditionalWeakTable<TokenizationOptions, PreparedRules> PreparedProfiles = new();
    private static readonly TokenizationOptions DefaultProfileOptions = AnalysisOptionsSnapshot.Tokenization(new());
    private readonly ConditionalWeakTable<TokenizationOptions, CandidatePredicate> _candidatePredicates = new();

    /// <summary>
    /// Captures caller-owned rules once. The returned immutable profile can be reused across a request;
    /// a record copied with changed rules is captured again rather than inheriting another profile's cache.
    /// </summary>
    public TokenizationOptions PrepareTokenization(TokenizationOptions? options = null)
    {
        var prepared = Prepared(options);
        _ = prepared.TokenRegex.Value;
        return prepared.Options;
    }

    private static PreparedRules Prepared(TokenizationOptions? options)
    {
        var owned = options is null ? DefaultProfileOptions : AnalysisOptionsSnapshot.Tokenization(options);
        return PreparedProfiles.GetValue(owned, static snapshot => new(snapshot));
    }

    private sealed class PreparedRules
    {
        public TokenizationOptions Options { get; }
        public Lazy<Regex?> TokenRegex { get; }
        public Lazy<HeadwordLookup?> Headwords { get; }
        public Lazy<ChineseDictionaryTrie?> Chinese { get; }
        public Lazy<string> IndexFingerprint { get; }
        public Lazy<string> FullFingerprint { get; }
        public Lazy<Regex?> PosRegex { get; }
        public Lazy<TokenizationOptions> LiteralQueryProfile { get; }
        private readonly ConcurrentDictionary<(bool CaseSensitive, bool Surface), TokenizationOptions> _matching = new();
        private readonly ConcurrentDictionary<(string Pattern, RegexOptions Flags, int Timeout), Lazy<Regex>> _searches = new();

        public TokenizationOptions Matching(bool caseSensitive, bool surface) => !surface && Options.CaseSensitive == caseSensitive
            ? Options : _matching.GetOrAdd((caseSensitive, surface), key => AnalysisOptionsSnapshot.Tokenization(key.Surface
                ? Options with { CaseSensitive = key.CaseSensitive, LemmatizeEnglish = false, Grouping = LexicalGrouping.Surface, HeadwordMap = null }
                : Options with { CaseSensitive = key.CaseSensitive }));

        public Regex SearchRegex(string pattern, RegexOptions flags, int timeout)
        {
            // A profile may survive several UI requests. Keep accumulated query patterns bounded.
            if (_searches.Count >= 512) _searches.Clear();
            return _searches.GetOrAdd((pattern, flags, timeout),
                key => new(() => new Regex(key.Pattern, key.Flags, TimeSpan.FromMilliseconds(key.Timeout)))).Value;
        }

        public PreparedRules(TokenizationOptions options)
        {
            Options = options;
            TokenRegex = new(() => ValidateTokenizationOptionsCore(options));
            Headwords = new(() => options.HeadwordMap is null ? null : new(options.HeadwordMap));
            Chinese = new(() => options.CustomChineseWords is not { Count: > 0 } words ? null : new(words));
            IndexFingerprint = new(() => TokenIndexFingerprintCore(options));
            FullFingerprint = new(() => TokenizationFingerprintCore(options));
            PosRegex = new(() => options.ReadPosTags ? new Regex(@"[\p{L}\p{N}_$-]+", RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(options.TokenPatternTimeoutMilliseconds)) : null);
            LiteralQueryProfile = new(() => AnalysisOptionsSnapshot.Tokenization(options with { ReadPosTags = false, TokenPattern = null, UsePersistentIndex = false }));
        }
    }

    private sealed record CandidatePredicate(Func<string, bool> Include);
}
