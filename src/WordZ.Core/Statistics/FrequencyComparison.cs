using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace WordZ.Core.Statistics;

/// <summary>The corpus with the larger relative frequency, independent of absolute corpus size.</summary>
public enum CorpusDirection
{
    Equal,
    Target,
    Reference
}

/// <summary>
/// One vocabulary item in a target/reference comparison. LogLikelihood is nonnegative four-term G²;
/// PValue is its unadjusted asymptotic upper-tail probability (one degree of freedom). LogRatio is
/// signed log₂(relative target frequency / relative reference frequency). It is an effect-size measure,
/// not a p-value. DominantCorpus uses the unsmoothed relative frequencies.
/// </summary>
public sealed record FrequencyComparisonRow(
    string Word,
    long TargetFrequency,
    long ReferenceFrequency,
    double TargetPerMillion,
    double ReferencePerMillion,
    double LogLikelihood,
    double PValue,
    double LogRatio,
    CorpusDirection DominantCorpus)
{
    public bool HasSmallExpectedCounts { get; init; }
    public bool IsDegenerate { get; init; }
    public bool LogRatioUsesZeroCorrection => TargetFrequency == 0 || ReferenceFrequency == 0;
}

/// <summary>Shared, directional word statistics for Compare and Keyword views.</summary>
/// <remarks>
/// Sources: AntConc 4.4.2 help, Statistics (July 20, 2026),
/// https://www.laurenceanthony.net/software/antconc/releases/AntConc442/docs/help.pdf ;
/// Anthony (September 27, 2023), Common statistics used in corpus linguistics, pp. 1, 3, 5,
/// https://www.laurenceanthony.net/resources/statistics/common_statistics_used_in_corpus_linguistics.pdf .
/// The table is [[target word, target other words],[reference word, reference other words]].
/// Four-term G² is selected explicitly; AntConc also offers a different two-term statistic.
/// A zero word frequency is replaced with 0.5 for LogRatio only, symmetrically on either side,
/// following Anthony's 2023 explanation. Corpus totals and the likelihood calculation are unchanged.
/// Vocabulary is the ordinal union of the supplied keys. Case folding/tokenization are the caller's
/// responsibility. A partial vocabulary is accepted, provided its frequencies do not exceed the total.
/// </remarks>
public static class FrequencyComparison
{
    /// <summary>
    /// Compares the ordinal union of both vocabularies, excluding entries zero in both. Results are
    /// sorted by descending G² then ordinal word. Both corpora must contain at least one token;
    /// an empty corpus cannot provide a reference distribution and is rejected explicitly.
    /// </summary>
    public static IReadOnlyList<FrequencyComparisonRow> Compare(
        IReadOnlyDictionary<string, long> target,
        long targetTotal,
        IReadOnlyDictionary<string, long> reference,
        long referenceTotal)
    {
        var targetCounts = ValidateAndSnapshot(target, targetTotal, nameof(target), nameof(targetTotal));
        var referenceCounts = ValidateAndSnapshot(reference, referenceTotal, nameof(reference), nameof(referenceTotal));
        var words = new HashSet<string>(targetCounts.Keys, StringComparer.Ordinal);
        words.UnionWith(referenceCounts.Keys);
        var result = new List<FrequencyComparisonRow>(words.Count);

        foreach (var word in words)
        {
            targetCounts.TryGetValue(word, out var targetFrequency);
            referenceCounts.TryGetValue(word, out var referenceFrequency);
            if (targetFrequency == 0 && referenceFrequency == 0)
                continue;

            var statistics = ContingencyTable.Analyze(
                targetFrequency, targetTotal - targetFrequency,
                referenceFrequency, referenceTotal - referenceFrequency);
            var targetRelative = (double)targetFrequency / targetTotal;
            var referenceRelative = (double)referenceFrequency / referenceTotal;
            var correctedTarget = targetFrequency == 0 ? 0.5 : targetFrequency;
            var correctedReference = referenceFrequency == 0 ? 0.5 : referenceFrequency;
            var logRatio = Math.Log2(correctedTarget / targetTotal) - Math.Log2(correctedReference / referenceTotal);

            // Exact cross-products retain direction and ties even above double's integer precision.
            var direction = ((BigInteger)targetFrequency * referenceTotal)
                .CompareTo((BigInteger)referenceFrequency * targetTotal);

            result.Add(new FrequencyComparisonRow(
                word, targetFrequency, referenceFrequency,
                targetRelative * 1_000_000, referenceRelative * 1_000_000,
                statistics.LogLikelihood, statistics.LogLikelihoodPValue, logRatio,
                direction > 0 ? CorpusDirection.Target : direction < 0 ? CorpusDirection.Reference : CorpusDirection.Equal)
            {
                HasSmallExpectedCounts = statistics.HasSmallExpectedCounts,
                IsDegenerate = statistics.IsDegenerate
            });
        }

        return result.OrderByDescending(row => row.LogLikelihood)
            .ThenBy(row => row.Word, StringComparer.Ordinal).ToArray();
    }

    private static Dictionary<string, long> ValidateAndSnapshot(
        IReadOnlyDictionary<string, long> counts, long total, string countsName, string totalName)
    {
        ArgumentNullException.ThrowIfNull(counts, countsName);
        if (total <= 0)
            throw new ArgumentOutOfRangeException(totalName, total, "Each corpus must contain at least one token.");

        var result = new Dictionary<string, long>(counts.Count, StringComparer.Ordinal);
        var sum = 0L;
        foreach (var pair in counts)
        {
            if (string.IsNullOrEmpty(pair.Key))
                throw new ArgumentException("A vocabulary item cannot be null or empty.", countsName);
            if (pair.Value < 0 || pair.Value > total - sum)
                throw new ArgumentOutOfRangeException(countsName, "Word counts must be nonnegative and their sum cannot exceed the corpus total.");
            sum += pair.Value;
            result.Add(pair.Key, pair.Value);
        }
        return result;
    }
}
