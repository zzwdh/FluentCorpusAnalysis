using WordZ.Core.Analysis;
using WordZ.Core.Statistics;

namespace WordZ.Workflows;

public sealed record ResearchParameters(int MinFrequency, int MinRange, bool SentenceRange,
    int ContextSize, ContextUnit ContextUnit, ResearchItemSource Source, ClusterNodePosition NodePosition,
    string OpenSlots, KeywordDirection Direction, LikelihoodMeasure Likelihood, EffectMeasure Effect,
    double EffectThreshold, double PThreshold, bool Bonferroni, string PlotQueries)
{
    public static ResearchParameters Default { get; } = new(1, 1, false, TextAnalysisService.DefaultKwicContextSize, ContextUnit.Words,
        ResearchItemSource.Word, ClusterNodePosition.Anywhere, "", KeywordDirection.Both,
        LikelihoodMeasure.LogLikelihood4, EffectMeasure.LogRatio, 0, 1, false, "");
}
