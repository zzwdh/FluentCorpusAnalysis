using System.IO.Compression;
using System.Reflection;

namespace WordZ.Core.Analysis;

/// <summary>
/// Offline WordNet 3.0 dictionary-backed Morphy. Exceptions and suffix candidates must resolve to
/// a WordNet lemma. Unknown words remain intact. This is not a contextual POS tagger: ambiguous
/// forms use verb, noun, adjective, adverb priority. English-only; other languages remain intact.
/// </summary>
public sealed partial class WordNetEnglishLemmatizer : IEnglishLemmatizer
{
    private static readonly Lazy<Lexicon[]> Lexicons = new(LoadLexicons);
    private static readonly (string Suffix, string Replacement)[] VerbRules =
        [("s", ""), ("ies", "y"), ("es", "e"), ("es", ""), ("ed", "e"), ("ed", ""), ("ing", "e"), ("ing", "")];
    private static readonly (string Suffix, string Replacement)[] NounRules =
        [("s", ""), ("ses", "s"), ("xes", "x"), ("zes", "z"), ("ches", "ch"), ("shes", "sh"), ("men", "man"), ("ies", "y")];
    private static readonly (string Suffix, string Replacement)[] AdjectiveRules =
        [("er", ""), ("est", ""), ("er", "e"), ("est", "e")];

    public string Lemmatize(string word) => Lemmatize(word, AnalysisBackend.Auto);

    internal string Lemmatize(string word, AnalysisBackend backend)
    {
        ArgumentNullException.ThrowIfNull(word);
        if (word.Length == 0) return word;
        var lower = word.ToLowerInvariant();
        if (lower.Any(c => c is not (>= 'a' and <= 'z'))) return lower;
        if (NativeAnalysisEngine.ShouldUse(backend)) return NativeLemma(lower);
        var dictionaries = Lexicons.Value;
        // Check exceptions before rules, as specified by Princeton Morphy.
        foreach (var lexicon in dictionaries)
            if (lexicon.Exceptions.TryGetValue(lower, out var bases))
                foreach (var lemma in bases)
                    if (lexicon.Words.Contains(lemma)) return lemma;
        for (var p = 0; p < dictionaries.Length; p++)
        {
            // A base form in this POS is already valid. Do not blindly strip its ending
            // (e.g. gas -> ga, or species -> specie). Verb morphology is tried before
            // later POS categories, so nominal/adjectival "walking" can still map to walk.
            if (dictionaries[p].Words.Contains(lower)) return lower;
            var rules = p switch { 0 => VerbRules, 1 => NounRules, 2 => AdjectiveRules, _ => [] };
            foreach (var (suffix, replacement) in rules)
            {
                if (lower.Length <= suffix.Length || !lower.EndsWith(suffix, StringComparison.Ordinal)) continue;
                var candidate = lower[..^suffix.Length] + replacement;
                if (dictionaries[p].Words.Contains(candidate)) return candidate;
            }
        }
        return lower;
    }

    private static Lexicon[] LoadLexicons()
        => new[] { "verb", "noun", "adj", "adv" }.Select(Load).ToArray();

    private static Lexicon Load(string partOfSpeech)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        using (var reader = OpenResource($"index.{partOfSpeech}.gz"))
        {
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0 || char.IsWhiteSpace(line[0])) continue;
                var firstSpace = line.IndexOf(' ');
                if (firstSpace > 0) words.Add(line[..firstSpace]);
            }
        }
        var exceptions = new Dictionary<string, string[]>(StringComparer.Ordinal);
        using (var reader = OpenResource($"{partOfSpeech}.exc.gz"))
        {
            while (reader.ReadLine() is { } line)
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length >= 2) exceptions[fields[0]] = fields[1..];
            }
        }
        return new(words, exceptions);
    }

    private static StreamReader OpenResource(string filename)
    {
        var assembly = typeof(WordNetEnglishLemmatizer).Assembly;
        var name = assembly.GetManifestResourceNames().SingleOrDefault(n => n.EndsWith(".Data." + filename, StringComparison.Ordinal));
        if (name is null) throw new FileNotFoundException(global::WordZ.Core.CoreText.Text("缺少离线英文词形词典 {0}，请修复应用安装。", "The offline English Lemmatization dictionary {0} is missing. Repair the app installation.", filename));
        var stream = assembly.GetManifestResourceStream(name) ?? throw new FileNotFoundException(filename);
        return new(new GZipStream(stream, CompressionMode.Decompress));
    }

    private sealed record Lexicon(HashSet<string> Words, Dictionary<string, string[]> Exceptions);
}
