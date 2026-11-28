using System.Text;
using System.Text.RegularExpressions;

namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    private sealed partial class ChineseDictionaryTrie
    {
        private sealed class Node { public readonly Dictionary<char, Node> Children = new(); public string? Word; }
        private readonly Node _root = new();
        public ChineseDictionaryTrie(IReadOnlyList<string> words)
        {
            foreach (var word in words)
            {
                var node = _root;
                foreach (var character in word)
                { if (!node.Children.TryGetValue(character, out var child)) node.Children[character] = child = new(); node = child; }
                node.Word = word;
            }
            _native = new(BuildNative);
        }
        public string? LongestAt(string text, int start)
        {
            var node = _root; string? longest = null;
            for (var index = start; index < text.Length && node.Children.TryGetValue(text[index], out var child); index++)
            { node = child; if (node.Word is not null) longest = node.Word; }
            return longest;
        }
    }
    private sealed class HeadwordLookup(IReadOnlyDictionary<string, string> map)
    {
        public Dictionary<string, string> Exact { get; } = map.OrderBy(p => p.Key, StringComparer.Ordinal)
            .GroupBy(p => p.Key.Normalize(NormalizationForm.FormC), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
        public Dictionary<string, string> Folded { get; } = map.OrderBy(p => p.Key, StringComparer.Ordinal)
            .GroupBy(p => p.Key.Normalize(NormalizationForm.FormC).ToLowerInvariant(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
    }
    public static void ValidateTokenizationOptions(TokenizationOptions options)
        => _ = ValidateTokenizationOptionsCore(options);

    private static Regex? ValidateTokenizationOptionsCore(TokenizationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(options.Grouping) || !Enum.IsDefined(options.AllowlistMode)) throw new ArgumentOutOfRangeException(nameof(options));
        if (options.TokenPatternTimeoutMilliseconds is < 1 or > 60_000) throw new ArgumentOutOfRangeException(nameof(options.TokenPatternTimeoutMilliseconds));
        if (options.ReadPosTags && (string.IsNullOrEmpty(options.PosDelimiter) || options.PosDelimiter.Length > 8 || options.PosDelimiter.Any(char.IsWhiteSpace)))
            throw new ArgumentException(global::WordZ.Core.CoreText.Text("POS 分隔符须为 1–8 个非空白字符。", "The POS delimiter must contain 1–8 non-whitespace characters."), nameof(options));
        if (options.Grouping is LexicalGrouping.Pos or LexicalGrouping.HeadwordPos && !options.ReadPosTags)
            throw new ArgumentException(global::WordZ.Core.CoreText.Text("POS 聚合需要启用已有 word/POS 标注。", "POS aggregation requires existing word/POS annotations to be enabled."), nameof(options));
        if (options.TokenPattern is { Length: > 8192 }) throw new ArgumentException(global::WordZ.Core.CoreText.Text("Token 表达式最长为 8192 字符。", "The Token expression must not exceed 8192 characters."), nameof(options));
        Regex? tokenRegex = null;
        if (!string.IsNullOrWhiteSpace(options.TokenPattern))
        {
            tokenRegex = new Regex(options.TokenPattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(options.TokenPatternTimeoutMilliseconds));
            if (tokenRegex.IsMatch("")) throw new ArgumentException(global::WordZ.Core.CoreText.Text("Token 表达式不能匹配空字符串。", "The Token expression cannot match an empty string."), nameof(options));
        }
        if (options.HeadwordMap is not null)
        {
            var mapped = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in options.HeadwordMap)
            {
                if (string.IsNullOrWhiteSpace(entry.Key) || string.IsNullOrWhiteSpace(entry.Value) || entry.Key.Any(char.IsWhiteSpace) || entry.Value.Any(char.IsWhiteSpace))
                    throw new ArgumentException(global::WordZ.Core.CoreText.Text("词头映射的词形与词头均须为单个非空项。", "Each Headword mapping must contain a single nonempty form and headword."), nameof(options));
                var key = entry.Key.Normalize(NormalizationForm.FormC);
                var value = entry.Value.Normalize(NormalizationForm.FormC);
                if (!options.CaseSensitive) { key = key.ToLowerInvariant(); value = value.ToLowerInvariant(); }
                if (mapped.TryGetValue(key, out var previous) && previous != value)
                    throw new ArgumentException(global::WordZ.Core.CoreText.Text("词形“{0}”在当前大小写规则下有不同的词头映射。", "The form “{0}” has conflicting Headword mappings under the current case rules.", entry.Key), nameof(options));
                mapped[key] = value;
            }
        }
        if (options.CustomChineseWords?.Any(w => string.IsNullOrWhiteSpace(w) || w.Any(char.IsWhiteSpace)) == true)
            throw new ArgumentException(global::WordZ.Core.CoreText.Text("自定义中文词条不能包含空白。", "Custom Chinese dictionary entries cannot contain whitespace."), nameof(options));
        return tokenRegex;
    }

    private IReadOnlyList<AnalysisToken> TokenizePatternCore(TextDocument document, TokenizationOptions options, CancellationToken cancellationToken)
    {
        var regex = Prepared(options).TokenRegex.Value!;
        var results = new List<AnalysisToken>();
        var cursor = 0; var sentence = 0;
        for (var match = regex.Match(document.Text); match.Success; match = match.NextMatch())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (match.Length == 0) throw new ArgumentException(global::WordZ.Core.CoreText.Text("Token 表达式产生了零长度匹配。", "The Token expression produced a zero-length match."), nameof(options));
            var end = match.Index + match.Length;
            if (CutsSurrogate(document.Text, match.Index) || CutsSurrogate(document.Text, end))
                throw new ArgumentException(global::WordZ.Core.CoreText.Text("Token 表达式切断了 Unicode 字符，请按完整字符匹配。", "The Token expression split a Unicode character. Match complete characters."), nameof(options));
            while (cursor < match.Index) { if (IsSentenceBoundary(document.Text, cursor)) sentence++; cursor++; }
            results.Add(new(match.Value, match.Value, match.Index, match.Length, sentence));
            while (cursor < end) { if (IsSentenceBoundary(document.Text, cursor)) sentence++; cursor++; }
        }
        return results;
    }

    private IReadOnlyList<AnalysisToken> ApplyLexicalLayer(TextDocument document, IReadOnlyList<AnalysisToken> raw,
        TokenizationOptions options, CancellationToken cancellationToken)
    {
        var result = new List<AnalysisToken>(raw.Count);
        var headwordLookup = PrepareHeadwordLookup(options);
        var annotationEnd = -1;
        var posRegex = Prepared(options).PosRegex.Value;
        foreach (var token in raw)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (token.Start < annotationEnd) continue;
            var lexical = token; string? pos = null; int? taggedEnd = null;
            if (options.ReadPosTags)
            {
                var delimiterStart = token.End;
                // A custom regex may already have captured the explicit annotation.
                var embedded = token.Surface.LastIndexOf(options.PosDelimiter, StringComparison.Ordinal);
                if (embedded > 0)
                {
                    delimiterStart = token.Start + embedded;
                    lexical = token with { Surface = token.Surface[..embedded], Length = embedded };
                }
                if (delimiterStart <= document.Text.Length - options.PosDelimiter.Length &&
                    document.Text.AsSpan(delimiterStart, options.PosDelimiter.Length).SequenceEqual(options.PosDelimiter))
                {
                    var tagStart = delimiterStart + options.PosDelimiter.Length;
                    var match = posRegex!.Match(document.Text, tagStart);
                    if (match.Success && match.Index == tagStart && !CutsSurrogate(document.Text, match.Index + match.Length))
                    { pos = match.Value; taggedEnd = match.Index + match.Length; annotationEnd = taggedEnd.Value; }
                }
            }
            var identity = LexicalIdentity(lexical.Surface, pos, options, headwordLookup);
            result.Add(lexical with { Normalized = identity.Identity, Headword = identity.Headword, Pos = pos, AnnotationEnd = taggedEnd });
        }
        return result;
    }

    private static HeadwordLookup? PrepareHeadwordLookup(TokenizationOptions options) => Prepared(options).Headwords.Value;

    private (string Identity, string Headword) LexicalIdentity(string surface, string? pos, TokenizationOptions options, HeadwordLookup? prepared = null)
    {
        var normalized = Normalize(surface, options);
        var headword = normalized;
        if (options.HeadwordMap is not null)
        {
            var key = Normalize(surface, options with { LemmatizeEnglish = false });
            var lookup = prepared ?? PrepareHeadwordLookup(options)!;
            if ((options.CaseSensitive ? lookup.Exact : lookup.Folded).TryGetValue(key, out var value)) headword = Normalize(value, options);
        }
        var tag = pos is null ? "∅" : Normalize(pos, options with { LemmatizeEnglish = false });
        return (options.Grouping switch
        {
            LexicalGrouping.Headword => headword,
            LexicalGrouping.Pos => tag,
            LexicalGrouping.HeadwordPos => headword + options.PosDelimiter + tag,
            _ => normalized
        }, headword);
    }

    private string NormalizeCandidateWord(string word, TokenizationOptions options, HeadwordLookup? prepared = null)
        => options.Grouping == LexicalGrouping.Headword ? LexicalIdentity(word, null, options, prepared).Identity : Normalize(word, options);

    private IEnumerable<string> SegmentChineseWithCustomWords(string text, ChineseDictionaryTrie? custom, CancellationToken cancellationToken)
    {
        if (custom is null) return SegmentChineseSafely(text, cancellationToken);
        if (NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend))
            return NativeCustomChineseSegments(text, custom, cancellationToken);
        var pieces = new List<string>(); var cursor = 0; var ordinaryStart = 0;
        while (cursor < text.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var word = custom.LongestAt(text, cursor);
            if (word is null) { cursor += char.IsSurrogatePair(text, cursor) ? 2 : 1; continue; }
            if (ordinaryStart < cursor) pieces.AddRange(SegmentChineseSafely(text[ordinaryStart..cursor], cancellationToken));
            pieces.Add(word); cursor += word.Length; ordinaryStart = cursor;
        }
        if (ordinaryStart < text.Length) pieces.AddRange(SegmentChineseSafely(text[ordinaryStart..], cancellationToken));
        return pieces;
    }

    private string[] SegmentChineseSafely(string text, CancellationToken cancellationToken)
    {
        if (_chinese is JiebaChineseWordSegmenter && NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend))
            return JiebaChineseWordSegmenter.SegmentNativeHanRun(text, cancellationToken);
        // Keep custom segmenters safe as well as Jieba's shared lazy dictionaries.
        lock (_chineseGate) return _chinese.Segment(text, cancellationToken).ToArray();
    }

    private static bool CutsSurrogate(string text, int index) => index > 0 && index < text.Length && char.IsHighSurrogate(text[index - 1]) && char.IsLowSurrogate(text[index]);
}
