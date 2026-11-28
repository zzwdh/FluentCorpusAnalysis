using WordZ.Core.Analysis;

namespace WordZ.Core.Statistics;

public enum LikelihoodMeasure
{
    LogLikelihood4,
    LogLikelihood2,
    PearsonChiSquare,
    TextDispersion4,
    TextDispersion2
}

public enum EffectMeasure { LogRatio, MI, MI2, MI3, Dice, LogDice, TScore, ZScore }
public enum KeywordDirection { Both, Positive, Negative }

/// <summary>
/// Frequency/range cutoffs select the comparison family using max(target, reference), retaining
/// reference-only negative keywords. Range is file presence, never sentence presence.
/// Bonferroni uses every testable member of that family, before direction, p, effect or top-N filters.
/// </summary>
public sealed record KeywordComparisonOptions
{
    public LikelihoodMeasure Likelihood { get; init; } = LikelihoodMeasure.LogLikelihood4;
    public EffectMeasure Effect { get; init; } = EffectMeasure.LogRatio;
    public KeywordDirection Direction { get; init; } = KeywordDirection.Both;
    public long MinimumFrequency { get; init; } = 1;
    public int MinimumRange { get; init; }
    public double? MaximumPValue { get; init; }
    public bool Bonferroni { get; init; }
    public double? MinimumEffect { get; init; }
    /// <summary>Available only for measures with a neutral value of zero: LogRatio, MI, TScore and ZScore.</summary>
    public double? MinimumAbsoluteEffect { get; init; }
    public double NormalizationBase { get; init; } = 10_000;
    /// <summary>Keep the N largest raw effect scores before the final likelihood ordering.</summary>
    public int? EffectTopCount { get; init; }
    /// <summary>Limit the final likelihood-ranked output; this never changes the tested family.</summary>
    public int? TopCount { get; init; }
}

/// <summary>
/// Null statistics mean the relevant sample has no inferential meaning (zero population or margin).
/// NormRange is a file coverage fraction (0–1); NormFreq uses Options.NormalizationBase.
/// Direction and Effect use frequency/opportunity counts; RangeDirection uses file coverage.
/// TextDispersion changes the likelihood table only, to file presence/absence counts.
/// </summary>
public sealed record KeywordComparisonRow(
    string Item,
    long TargetFrequency,
    long ReferenceFrequency,
    int TargetRange,
    int ReferenceRange,
    double? TargetNormalizedFrequency,
    double? ReferenceNormalizedFrequency,
    double? TargetNormalizedRange,
    double? ReferenceNormalizedRange,
    double? Likelihood,
    double? RawPValue,
    double? AdjustedPValue,
    double? Effect,
    CorpusDirection? Direction,
    bool IsDegenerate,
    bool HasSmallExpectedCounts)
{
    public long TargetSentenceRange { get; init; }
    public long ReferenceSentenceRange { get; init; }
    public CorpusDirection? RangeDirection { get; init; }
    public bool EffectUsesZeroCorrection { get; init; }
    public bool TargetRangeKnown { get; init; } = true;
    public bool ReferenceRangeKnown { get; init; } = true;
    public bool TargetSentenceRangeKnown { get; init; } = true;
    public bool ReferenceSentenceRangeKnown { get; init; } = true;
    public IReadOnlyList<string>? Tokens { get; init; }
    public IReadOnlyList<int>? OpenSlotPositions { get; init; }
}

public sealed record KeywordComparisonResult(
    IReadOnlyList<KeywordComparisonRow> Rows,
    int TestedItemCount,
    KeywordComparisonOptions Options)
{
    /// <summary>Number of items passing prespecified frequency/range filters, including untestable rows.</summary>
    public int CandidateItemCount { get; init; }
}

/// <summary>
/// Comparison of Word, Cluster, N-Gram or raw-window Collocate lists with a declared opportunity
/// population. Each row frequency must fit that population. The same source/counting model must be
/// used on both sides. Zero-sized samples remain visible with null statistics instead of invented p=1.
/// </summary>
public static partial class KeywordComparison
{
    public static KeywordComparisonResult Compare(
        ResearchFrequencyList target,
        ResearchFrequencyList reference,
        KeywordComparisonOptions? options = null,
        CancellationToken cancellationToken = default)
        => Compare(target, reference, options, cancellationToken, AnalysisBackend.Auto);

    public static KeywordComparisonResult Compare(ResearchFrequencyList target, ResearchFrequencyList reference,
        KeywordComparisonOptions? options, CancellationToken cancellationToken, AnalysisBackend backend)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(reference);
        options ??= new KeywordComparisonOptions();
        ValidateOptions(options);
        if ((!target.HasDocumentRanges || !reference.HasDocumentRanges) &&
            (options.MinimumRange > 0 || options.Likelihood is LikelihoodMeasure.TextDispersion4 or LikelihoodMeasure.TextDispersion2))
            throw new ArgumentException(global::WordZ.Core.CoreText.Text("参照词表未提供可用的文件覆盖数，请将 Min Range 设为 0，并使用词频显著性方法。", "The reference list has no usable document Range. Set Min Range to 0 and select a Frequency significance measure."));
        var targetRows = ValidateList(target, nameof(target), cancellationToken);
        var referenceRows = ValidateList(reference, nameof(reference), cancellationToken);
        if (target.Source != reference.Source)
            throw new ArgumentException("Target and reference lists must use the same source.", nameof(reference));

        var candidates = new List<KeywordComparisonRow>();
        var dispersion = options.Likelihood is LikelihoodMeasure.TextDispersion4 or LikelihoodMeasure.TextDispersion2;
        IEnumerable<(ResearchFrequencyRow? A, ResearchFrequencyRow? B)> EligibleRows()
        {
            foreach (var item in targetRows.Keys.Union(referenceRows.Keys, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                targetRows.TryGetValue(item, out var a);
                referenceRows.TryGetValue(item, out var b);
                if (Math.Max(a?.Frequency ?? 0, b?.Frequency ?? 0) >= Math.Max(1, options.MinimumFrequency)
                    && Math.Max(a?.DocumentRange ?? 0, b?.DocumentRange ?? 0) >= options.MinimumRange)
                    yield return (a, b);
            }
        }
        foreach (var chunk in EligibleRows().Chunk(128))
        {
            var frequencyTables = NativeStatistics.AnalyzeBatch(chunk.Select(pair => new StatisticSample(
                pair.A?.Frequency ?? 0, target.Population, pair.B?.Frequency ?? 0, reference.Population)).ToArray(),
                dispersion ? LikelihoodMeasure.LogLikelihood4 : options.Likelihood, options.Effect, backend, cancellationToken);
            var likelihoodTables = dispersion ? NativeStatistics.AnalyzeBatch(chunk.Select(pair => new StatisticSample(
                pair.A?.DocumentRange ?? 0, target.DocumentCount, pair.B?.DocumentRange ?? 0, reference.DocumentCount)).ToArray(),
                options.Likelihood, options.Effect, backend, cancellationToken) : frequencyTables;
            for (var index = 0; index < chunk.Length; index++)
            {
                var (a, b) = chunk[index];
                var targetFrequency = a?.Frequency ?? 0;
                var referenceFrequency = b?.Frequency ?? 0;
                var targetRange = a?.DocumentRange ?? 0;
                var referenceRange = b?.DocumentRange ?? 0;
                var frequencyTable = frequencyTables[index];
                var likelihoodTable = likelihoodTables[index];

                candidates.Add(new KeywordComparisonRow(
                    (a ?? b)!.Item, targetFrequency, referenceFrequency, targetRange, referenceRange,
                    Normalize(targetFrequency, target.Population, options.NormalizationBase),
                    Normalize(referenceFrequency, reference.Population, options.NormalizationBase),
                    target.HasDocumentRanges ? Normalize(targetRange, target.DocumentCount, 1) : null,
                    reference.HasDocumentRanges ? Normalize(referenceRange, reference.DocumentCount, 1) : null,
                    likelihoodTable.Likelihood, likelihoodTable.PValue, likelihoodTable.PValue,
                    frequencyTable.Effect,
                    ResearchStatistics.Direction(targetFrequency, target.Population, referenceFrequency, reference.Population),
                    likelihoodTable.IsDegenerate, likelihoodTable.HasSmallExpectedCounts)
                {
                    TargetSentenceRange = a?.SentenceRange ?? 0,
                    ReferenceSentenceRange = b?.SentenceRange ?? 0,
                    RangeDirection = target.HasDocumentRanges && reference.HasDocumentRanges ? ResearchStatistics.Direction(targetRange, target.DocumentCount, referenceRange, reference.DocumentCount) : null,
                    EffectUsesZeroCorrection = frequencyTable.EffectUsesZeroCorrection,
                    TargetRangeKnown = target.HasDocumentRanges, ReferenceRangeKnown = reference.HasDocumentRanges,
                    TargetSentenceRangeKnown = target.HasSentenceRanges, ReferenceSentenceRangeKnown = reference.HasSentenceRanges,
                    Tokens = (a ?? b)!.Tokens, OpenSlotPositions = (a ?? b)!.OpenSlotPositions
                });
            }
        }

        if (candidates.Count >= 128 && NativeAnalysisEngine.ShouldUse(backend)
            && SelectNative(candidates, options, cancellationToken) is { } ranked) return ranked;
        var testedCount = candidates.Count(row => row.RawPValue.HasValue);
        IEnumerable<KeywordComparisonRow> selected = candidates.Select(row => row with
        {
            AdjustedPValue = row.RawPValue is { } p
                ? options.Bonferroni ? Math.Min(1, p * testedCount) : p
                : null
        });
        selected = selected.Where(row => options.Direction switch
        {
            KeywordDirection.Positive => row.Direction == CorpusDirection.Target,
            KeywordDirection.Negative => row.Direction == CorpusDirection.Reference,
            _ => true
        });
        if (options.MaximumPValue is { } maximumP)
            selected = selected.Where(row => row.AdjustedPValue is { } p && p <= maximumP);
        if (options.MinimumEffect is { } minimumEffect)
            selected = selected.Where(row => row.Effect is { } effect && effect >= minimumEffect);
        if (options.MinimumAbsoluteEffect is { } minimumAbsolute)
            selected = selected.Where(row => row.Effect is { } effect && Math.Abs(effect) >= minimumAbsolute);
        if (options.EffectTopCount is { } effectTop)
            selected = selected.Where(row => row.Effect.HasValue)
                .OrderByDescending(row => row.Effect).ThenBy(row => row.Item, StringComparer.Ordinal).Take(effectTop);
        selected = selected.OrderByDescending(row => row.Likelihood ?? double.NegativeInfinity)
            .ThenBy(row => row.Item, StringComparer.Ordinal);
        if (options.TopCount is { } top)
            selected = selected.Take(top);
        cancellationToken.ThrowIfCancellationRequested();
        return new KeywordComparisonResult(selected.ToArray(), testedCount, options)
        {
            CandidateItemCount = candidates.Count
        };
    }

    private static double? Normalize(long frequency, long population, double scale) =>
        population > 0 ? (double)frequency / population * scale : null;

    private static Dictionary<string, ResearchFrequencyRow> ValidateList(
        ResearchFrequencyList list, string parameter, CancellationToken cancellationToken)
    {
        if (list.Population < 0 || list.DocumentCount < 0 || (list.HasDocumentRanges && list.Population > 0 && list.DocumentCount == 0))
            throw new ArgumentOutOfRangeException(parameter, "Population and document count must be nonnegative.");
        if (!Enum.IsDefined(list.Source))
            throw new ArgumentOutOfRangeException(parameter, "Unknown frequency source.");
        ArgumentNullException.ThrowIfNull(list.Rows, parameter);
        var result = new Dictionary<string, ResearchFrequencyRow>(StringComparer.Ordinal);
        long totalFrequency = 0;
        foreach (var row in list.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row is null || string.IsNullOrWhiteSpace(row.Item))
                throw new ArgumentException("An item must have a nonempty identity.", parameter);
            if (row.Frequency < 0 || row.Frequency > list.Population
                || row.DocumentRange < 0 || row.DocumentRange > list.DocumentCount
                || row.SentenceRange < 0 || row.LeftFrequency < 0 || row.RightFrequency < 0
                || row.DocumentRange > row.Frequency || row.SentenceRange > row.Frequency
                || row.LeftFrequency > row.Frequency || row.RightFrequency > row.Frequency
                || (list.HasDocumentRanges && row.Frequency > 0 && row.DocumentRange == 0)
                || (!list.HasDocumentRanges && row.DocumentRange != 0)
                || (!list.HasSentenceRanges && row.SentenceRange != 0))
                throw new ArgumentOutOfRangeException(parameter, "Item counts must fit the declared frequency and population.");
            var tokens = row.Tokens ?? (list.Source is ResearchItemSource.NGram or ResearchItemSource.Cluster
                ? row.Item.Split(' ') : new[] { row.Item });
            if (tokens.Count == 0 || tokens.Any(string.IsNullOrEmpty))
                throw new ArgumentException("Token identities cannot be empty.", parameter);
            var slots = row.OpenSlotPositions ?? (list.Source is ResearchItemSource.NGram or ResearchItemSource.Cluster
                ? tokens.Select((token, position) => (token, position)).Where(item => item.token == "*").Select(item => item.position).ToArray()
                : Array.Empty<int>());
            if (slots.Count > 2 || slots.Count >= tokens.Count || slots.Distinct().Count() != slots.Count || slots.Any(slot => slot < 0 || slot >= tokens.Count))
                throw new ArgumentException("Open slots must be distinct valid positions with at least one fixed token.", parameter);
            var snapshot = row with { Tokens = TokenSequence.Capture(tokens), OpenSlotPositions = Array.AsReadOnly(slots.ToArray()) };
            if (!result.TryAdd(TokenSequence.PatternKey(snapshot.Tokens!, snapshot.OpenSlotPositions!), snapshot))
                throw new ArgumentException("Item identities must be unique within a frequency list.", parameter);
            if (row.Frequency > list.Population - totalFrequency)
                throw new ArgumentOutOfRangeException(parameter, "The sum of item frequencies exceeds the declared population.");
            totalFrequency += row.Frequency;
        }
        return result;
    }

    private static void ValidateOptions(KeywordComparisonOptions options)
    {
        if (!Enum.IsDefined(options.Likelihood) || !Enum.IsDefined(options.Effect) || !Enum.IsDefined(options.Direction))
            throw new ArgumentOutOfRangeException(nameof(options), "Unknown statistic or direction.");
        if (options.MinimumFrequency < 0 || options.MinimumRange < 0 || options.TopCount < 0 || options.EffectTopCount < 0
            || !double.IsFinite(options.NormalizationBase) || options.NormalizationBase <= 0
            || (options.MaximumPValue is { } p && (!double.IsFinite(p) || p < 0 || p > 1))
            || (options.MinimumEffect is { } e && !double.IsFinite(e))
            || (options.MinimumAbsoluteEffect is { } absolute && (!double.IsFinite(absolute) || absolute < 0)))
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid comparison threshold or normalization base.");
        if (options.MinimumAbsoluteEffect.HasValue && options.Effect is not
            (EffectMeasure.LogRatio or EffectMeasure.MI or EffectMeasure.TScore or EffectMeasure.ZScore))
            throw new ArgumentException("Absolute thresholds require an effect measure with a neutral value of zero.", nameof(options));
    }
}

/// <summary>One validated 2×2 comparison. Null means the table or measure is undefined.</summary>
public sealed record ResearchStatisticResult(
    double? Likelihood, double? PValue, double? Effect,
    bool IsDegenerate, bool HasSmallExpectedCounts, bool EffectUsesZeroCorrection);

/// <summary>
/// Measures from Anthony (2023) and AntConc 4.4.2 Statistics. TScore deliberately preserves this
/// application's conventional (O11−E11)/sqrt(O11) definition; both referenced PDFs print sqrt(O12).
/// These formulas have been checked independently, not against the AntConc executable.
/// https://www.laurenceanthony.net/resources/statistics/common_statistics_used_in_corpus_linguistics.pdf
/// https://www.laurenceanthony.net/software/antconc/releases/AntConc442/docs/help.pdf
/// </summary>
public static class ResearchStatistics
{
    /// <summary>
    /// Table [[targetCount,targetPopulation−targetCount],[referenceCount,referencePopulation−referenceCount]].
    /// For TextDispersion, the caller must supply file ranges and document populations.
    /// LL2 omits the complement column; all asymptotic p-values use one degree of freedom.
    /// MI/MI2/MI3 and LogDice have the defined −infinity limit when O11=0 and E11&gt;0.
    /// LogRatio replaces only zero observed item counts by 0.5, preserving the declared populations.
    /// </summary>
    public static ResearchStatisticResult Analyze(
        long targetCount, long targetPopulation, long referenceCount, long referencePopulation,
        LikelihoodMeasure likelihood = LikelihoodMeasure.LogLikelihood4,
        EffectMeasure effect = EffectMeasure.LogRatio)
        => Analyze(targetCount, targetPopulation, referenceCount, referencePopulation, likelihood, effect, AnalysisBackend.Auto);

    public static ResearchStatisticResult Analyze(long targetCount, long targetPopulation, long referenceCount, long referencePopulation,
        LikelihoodMeasure likelihood, EffectMeasure effect, AnalysisBackend backend)
    {
        if (targetPopulation < 0 || referencePopulation < 0 || targetCount < 0 || referenceCount < 0
            || targetCount > targetPopulation || referenceCount > referencePopulation)
            throw new ArgumentOutOfRangeException(nameof(targetCount), "Counts must fit nonnegative populations.");
        if (!Enum.IsDefined(likelihood) || !Enum.IsDefined(effect))
            throw new ArgumentOutOfRangeException(nameof(likelihood), "Unknown statistic.");
        if (NativeAnalysisEngine.ShouldUse(backend))
            return NativeStatistics.AnalyzeOne(new(targetCount, targetPopulation, referenceCount, referencePopulation), likelihood, effect);
        var table = ContingencyTable.Analyze(targetCount, targetPopulation - targetCount,
            referenceCount, referencePopulation - referenceCount, false, AnalysisBackend.Managed);
        if (targetPopulation == 0 || referencePopulation == 0 || (targetCount == 0 && referenceCount == 0))
            return new ResearchStatisticResult(null, null, null, true, table.HasSmallExpectedCounts, false);
        var statistic = likelihood switch
        {
            LikelihoodMeasure.PearsonChiSquare => table.ChiSquare,
            LikelihoodMeasure.LogLikelihood2 or LikelihoodMeasure.TextDispersion2 =>
                Math.Max(0, 2 * (StatisticsMath.DevianceTerm(targetCount, table.Expected.A)
                              + StatisticsMath.DevianceTerm(referenceCount, table.Expected.C))),
            _ => table.LogLikelihood
        };
        var a = (double)targetCount;
        var c = (double)referenceCount;
        var expected = table.Expected.A;
        var logA = targetCount == 0 ? double.NegativeInfinity : Math.Log2(a);
        var value = effect switch
        {
            EffectMeasure.LogRatio => Math.Log2(targetCount == 0 ? 0.5 : a) - Math.Log2(targetPopulation)
                                   - Math.Log2(referenceCount == 0 ? 0.5 : c) + Math.Log2(referencePopulation),
            EffectMeasure.MI => logA - Math.Log2(expected),
            EffectMeasure.MI2 => 2 * logA - Math.Log2(expected),
            EffectMeasure.MI3 => 3 * logA - Math.Log2(expected),
            EffectMeasure.Dice => 2 * a / ((double)targetPopulation + targetCount + referenceCount),
            EffectMeasure.LogDice => 14 + 1 + logA - Math.Log2((double)targetPopulation + targetCount + referenceCount),
            EffectMeasure.TScore => targetCount == 0 ? double.NaN : (a - expected) / Math.Sqrt(a),
            EffectMeasure.ZScore => (a - expected) / Math.Sqrt(expected),
            _ => throw new ArgumentOutOfRangeException(nameof(effect))
        };
        return new ResearchStatisticResult(table.IsDegenerate ? null : statistic,
            table.IsDegenerate ? null : StatisticsMath.ChiSquareOneDegreeSurvival(statistic),
            double.IsNaN(value) ? null : value, table.IsDegenerate, table.HasSmallExpectedCounts,
            effect == EffectMeasure.LogRatio && (targetCount == 0 || referenceCount == 0));
    }

    /// <summary>Compare exact integer cross-products; a zero population has no direction.</summary>
    internal static CorpusDirection? Direction(long target, long targetPopulation, long reference, long referencePopulation)
    {
        if (targetPopulation == 0 || referencePopulation == 0)
            return null;
        var difference = ((Int128)target * referencePopulation).CompareTo((Int128)reference * targetPopulation);
        return difference == 0 ? CorpusDirection.Equal : difference > 0 ? CorpusDirection.Target : CorpusDirection.Reference;
    }
}

/// <summary>Association uses unique window-token exposures and a corpus frequency, never repeated raw windows.</summary>
public static class ResearchAssociation
{
    public static ResearchStatisticResult[] AnalyzeCandidates(IReadOnlyList<ResearchCollocateCandidate> candidates,
        long uniqueExposureTokens, long corpusPopulation, LikelihoodMeasure likelihood, EffectMeasure effect,
        AnalysisBackend backend, CancellationToken cancellationToken)
    {
        if (candidates.Count == 0) return [];
        if (likelihood is LikelihoodMeasure.TextDispersion4 or LikelihoodMeasure.TextDispersion2)
            throw new ArgumentException("Text dispersion requires document-presence counts.", nameof(likelihood));
        if (!Enum.IsDefined(likelihood) || !Enum.IsDefined(effect)) throw new ArgumentOutOfRangeException(nameof(likelihood));
        var samples = new StatisticSample[candidates.Count];
        for (var i = 0; i < samples.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = candidates[i];
            samples[i] = Sample(row.UniqueWindowFrequency, uniqueExposureTokens, row.CorpusFrequency, corpusPopulation);
        }
        return NativeStatistics.AnalyzeBatch(samples, likelihood, effect, backend, cancellationToken);
    }

    public static ResearchStatisticResult Analyze(
        long joint, long uniqueExposureTokens, long corpusFrequency, long corpusPopulation,
        LikelihoodMeasure likelihood = LikelihoodMeasure.LogLikelihood4,
        EffectMeasure effect = EffectMeasure.LogDice)
    {
        if (likelihood is LikelihoodMeasure.TextDispersion4 or LikelihoodMeasure.TextDispersion2)
            throw new ArgumentException("Text dispersion requires document-presence counts.", nameof(likelihood));
        var sample = Sample(joint, uniqueExposureTokens, corpusFrequency, corpusPopulation);
        return ResearchStatistics.Analyze(sample.A, sample.Target, sample.C, sample.Reference, likelihood, effect);
    }

    private static StatisticSample Sample(long joint, long uniqueExposureTokens, long corpusFrequency, long corpusPopulation)
    {
        if (corpusPopulation < 0 || uniqueExposureTokens < 0 || uniqueExposureTokens > corpusPopulation
            || corpusFrequency < 0 || corpusFrequency > corpusPopulation || joint < 0
            || joint > uniqueExposureTokens || joint > corpusFrequency
            || corpusFrequency - joint > corpusPopulation - uniqueExposureTokens)
            throw new ArgumentOutOfRangeException(nameof(joint), "The unique-exposure contingency table must have nonnegative cells.");
        return new(joint, uniqueExposureTokens, corpusFrequency - joint, corpusPopulation - uniqueExposureTokens);
    }
}
