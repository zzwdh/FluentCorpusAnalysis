using System.Runtime.InteropServices;

namespace WordZ.Core.Analysis;

public sealed partial class TextAnalysisService
{
    private sealed record DocumentFixedNGrams(string[] Words, RustFixedNGrams.Row[] Rows, long Population);

    private struct FixedNGramTotals
    {
        internal long Frequency;
        internal long Sentences;
        internal int Documents;
    }

    private ResearchSequenceResult ResearchFixedNGrams(IReadOnlyList<TextDocument> documents, int width, TokenizationOptions options,
        Func<string, bool> include, CancellationToken cancellationToken)
    {
        var totals = new Dictionary<(string First, string Second, string? Third, string? Fourth, string? Fifth), FixedNGramTotals>();
        long population = 0;
        foreach (var document in MapDocumentsOrdered(documents,
            doc => CountDocumentFixedNGrams(doc, width, options, include, cancellationToken), cancellationToken))
        {
            population += document.Population;
            foreach (var row in document.Rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = (document.Words[checked((int)row.First)], document.Words[checked((int)row.Second)],
                    width >= 3 ? document.Words[checked((int)row.Third)] : null,
                    width >= 4 ? document.Words[checked((int)row.Fourth)] : null,
                    width == 5 ? document.Words[checked((int)row.Fifth)] : null);
                ref var total = ref CollectionsMarshal.GetValueRefOrAddDefault(totals, key, out _);
                total.Frequency += row.Frequency;
                total.Sentences += row.SentenceRange;
                total.Documents++;
            }
        }
        var rows = new List<ResearchSequenceRow>(totals.Count);
        foreach (var (key, total) in totals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var terms = new string[width];
            terms[0] = key.First;
            terms[1] = key.Second;
            if (width >= 3) terms[2] = key.Third!;
            if (width >= 4) terms[3] = key.Fourth!;
            if (width == 5) terms[4] = key.Fifth!;
            var tokens = Array.AsReadOnly(terms);
            var pattern = TokenSequence.Display(tokens);
            var variant = new ResearchSequenceVariant(pattern, total.Frequency, total.Documents) { Tokens = tokens };
            rows.Add(new(pattern, total.Frequency, total.Documents, tokens, [variant], [], total.Sentences));
        }
        return new(rows.OrderByDescending(row => row.Frequency).ThenBy(row => row.Pattern, StringComparer.Ordinal).ToArray(),
            population, documents.Count);
    }

    private DocumentFixedNGrams CountDocumentFixedNGrams(TextDocument document, int width, TokenizationOptions options,
        Func<string, bool> include, CancellationToken cancellationToken)
    {
        var tokens = Tokenize(document, options, cancellationToken);
        var buffer = NativeTokenBuffer.Encode(tokens, cancellationToken);
        var allowed = CandidateFlags(buffer, include, cancellationToken);
        var (rows, population) = RustFixedNGrams.Count(buffer.Ids, buffer.Sentences, allowed, width,
            options.RespectSentenceBoundaries, cancellationToken);
        return new(buffer.Words, rows, population);
    }
}
