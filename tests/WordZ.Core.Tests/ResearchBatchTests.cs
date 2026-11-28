using System.Runtime.InteropServices;
using System.Text.Json;
using WordZ.Core.Analysis;
using WordZ.Core.Statistics;

namespace WordZ.Core.Tests;

public sealed class ResearchBatchTests
{
    private static bool Supported => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
    private static TextAnalysisService Engine(AnalysisBackend backend) => new(executionOptions: new() { AnalysisBackend = backend });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LiteralAlternativesTrackRawOverlapWhitespaceBoundariesAndContext(bool all)
    {
        if (!Supported) return;
        var doc = new TextDocument("d", "d", "xfoo foo foo. FOo\t\r\n  bar left foo bar aa aa aa; red, foo.");
        foreach (bool sensitive in new[] { true, false })
            foreach (bool sentences in new[] { true, false })
                foreach (bool context in new[] { true, false })
                {
                    SearchOptions Q(string q) => new(q, CaseSensitive: sensitive);
                    var plan = new AdvancedQueryPlan([Q("foo foo"), Q("foo"), Q("aa aa"), Q("foo bar"), Q("red,"), Q("foo")],
                        context ? [new(Q("left"), 2, 2), new(Q("red"), 6, 2, true)] : [], all ? QueryCombination.All : QueryCombination.Any);
                    var job = Q("foo bar") with { Advanced = plan };
                    var opts = new TokenizationOptions(RespectSentenceBoundaries: sentences);
                    Assert.Equal(Engine(AnalysisBackend.Managed).Search(doc, job, opts), Engine(AnalysisBackend.Rust).Search(doc, job, opts));
                }
    }

    [Fact]
    public void AdvancedUnionChecksCapsBeforeFiltering()
    {
        if (!Supported) return;
        var doc = new TextDocument("d", "d", "a a a b a a");
        var plan = new AdvancedQueryPlan([new("b")], [new(new("missing"), 1, 1)]);
        var query = new SearchOptions("a", MaxMatches: 2) { Advanced = plan };
        Assert.Throws<InvalidOperationException>(() => Engine(AnalysisBackend.Rust).Search(doc, query));
        var contextCap = new AdvancedQueryPlan([new("b")], [new(new("a", MaxMatches: 2), 1, 1)]);
        Assert.Throws<InvalidOperationException>(() => Engine(AnalysisBackend.Rust).Search(doc, new("") { Advanced = contextCap }));
    }

    [Fact]
    public void CorpusSequencesPreserveDistinctDocumentsVariantsAndEntropy()
    {
        if (!Supported) return;
        var texts = new[] { "a b c d e f. a x c y e f.", "a x c z e f; p x c y e q.", "apple orange; a * c y e f." };
        var docs = texts.Select((t, i) => new TextDocument(i.ToString(), "doc", t)).ToArray();
        foreach (int[] slots in new int[][] { [], [1], [1, 3] })
            foreach (SearchOptions? query in new SearchOptions?[] { null, new("c") })
            {
                var options = new TokenizationOptions() { ExcludePunctuation = false };
                string Digest(AnalysisBackend b) => JsonSerializer.Serialize(Engine(b).ResearchSequences(docs, 6, query,
                    ClusterNodePosition.Anywhere, slots, options));
                Assert.Equal(Digest(AnalysisBackend.Managed), Digest(AnalysisBackend.Rust));
            }
    }

    [Fact]
    public void DistinctTokenIdentitiesSharingDisplayTextKeepTheirEffectOrder()
    {
        if (!Supported) return;
        ResearchFrequencyList List(bool reference)
        {
            var rows = Enumerable.Range(0, 200).Select(i => new ResearchFrequencyRow("same", reference ? 1 : 1 + i % 9, 1)
            { Tokens = new[] { i.ToString() } }).ToArray();
            return new(rows, 3000, 2, ResearchItemSource.Word, "tokens");
        }
        var options = new KeywordComparisonOptions { Likelihood = LikelihoodMeasure.TextDispersion4, EffectTopCount = 200, TopCount = 50 };
        var target = List(false);
        var reference = List(true);
        string[] Identities(AnalysisBackend backend) => KeywordComparison.Compare(target, reference, options, default, backend)
            .Rows.Select(row => row.Tokens!.Single()).ToArray();
        Assert.Equal(Identities(AnalysisBackend.Managed), Identities(AnalysisBackend.Rust));
    }

    [Fact]
    public void KeywordTopFiltersRetainFullBonferroniFamilyAndOrdinalTieBreak()
    {
        if (!Supported) return;
        string[] terms = Enumerable.Range(0, 400).Select(i => (i % 2 == 0 ? "\uE001" : "😀") + i).ToArray();
        ResearchFrequencyList List(bool reference)
        {
            var rows = terms.Where((_, i) => !reference || i % 5 != 0).Select((t, i) => new ResearchFrequencyRow(t, 1 + i % 5, 1)).ToArray();
            return new(rows, 1500, 1, ResearchItemSource.Word, "tokens");
        }
        var target = List(false); var reference = List(true);
        foreach (var direction in Enum.GetValues<KeywordDirection>())
            foreach (int? top in new int?[] { null, 0, 12 })
            {
                var o = new KeywordComparisonOptions { EffectTopCount = 183, TopCount = top, Direction = direction, Bonferroni = true, MaximumPValue = 1 };
                var managed = KeywordComparison.Compare(target, reference, o, default, AnalysisBackend.Managed);
                var rust = KeywordComparison.Compare(target, reference, o, default, AnalysisBackend.Rust);
                Assert.Equal(managed.TestedItemCount, rust.TestedItemCount);
                Assert.Equal(managed.Rows.Select(r => r.Item), rust.Rows.Select(r => r.Item));
                Assert.Equal(managed.Rows.Select(r => r.AdjustedPValue), rust.Rows.Select(r => r.AdjustedPValue));
            }
    }
}
