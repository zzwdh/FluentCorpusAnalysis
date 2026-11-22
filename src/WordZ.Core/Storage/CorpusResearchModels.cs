using WordZ.Core.Analysis;

namespace WordZ.Core.Storage;

public sealed record ReferenceFrequencyEntry(string Item, long Frequency, int? DocumentRange = null);
public sealed record ReferenceFrequencyProfileSummary(long Id, string Name, long Population, int DocumentCount, bool HasDocumentRanges);

public sealed record ReferenceFrequencyProfile(long Id, string Name, long Population, int DocumentCount,
    bool HasDocumentRanges, IReadOnlyList<ReferenceFrequencyEntry> Rows, DateTimeOffset ImportedAt)
{
    public ResearchFrequencyList ToFrequencyList(bool caseSensitive = false)
    {
        var groups = Rows.GroupBy(row => caseSensitive ? row.Item : row.Item.ToLowerInvariant(), StringComparer.Ordinal).ToArray();
        var exactRanges = HasDocumentRanges && groups.All(group => group.Count() == 1);
        return new ResearchFrequencyList(groups.Select(group => new ResearchFrequencyRow(group.Key,
            group.Sum(row => row.Frequency), exactRanges ? group.First().DocumentRange ?? 0 : 0)).ToArray(),
            Population, DocumentCount, ResearchItemSource.Word, global::WordZ.Core.CoreText.Text("预计算词表总词数", "Precomputed Frequency list token population"))
        { HasDocumentRanges = exactRanges, HasSentenceRanges = false };
    }
}

public enum MetadataOperator { Equals, NotEquals, Contains, StartsWith, GreaterOrEqual, LessOrEqual, Exists, Missing }
public sealed record CorpusMetadataCondition(string Field, MetadataOperator Operator, string Value = "");
public sealed record CorpusMetadataFilter(IReadOnlyList<CorpusMetadataCondition> Conditions, bool MatchAll = true);
public sealed record CorpusMetadataSubcorpus(long Id, string Name, CorpusMetadataFilter Filter, long DocumentCount);
public sealed record CorpusMetadataRow(long DocumentId, string DocumentName, string Field, string Value);

public sealed record AnalysisIndexStatus(long Documents, long Tokens, long Bytes, long Hits, long Misses);
