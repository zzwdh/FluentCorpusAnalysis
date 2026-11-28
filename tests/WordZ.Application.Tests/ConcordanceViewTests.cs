using WordZ.Core.Analysis;
using WordZ.Core.Storage;
using WordZ.Workflows;

namespace WordZ.Workflows.Tests;

public sealed class ConcordanceViewTests
{
    [Fact]
    public void DiskLiteralPruningPreservesCompatibleProfilesAndOffsets()
    {
        var documents = new TextDocument[] {new("a", "case", "dusk UNICORN dusk"), new("b", "none", "quiet"),
            new("c","mapped","ponies"), new("d","unicode","K k fox"), new("e","inflection","horses"), new("f","pos","cat/unicorn")};
        var disk = FileCorpusSnapshot.Capture(documents);
        var engine = new TextAnalysisService();
        foreach (var (search, profile) in new (SearchOptions, TokenizationOptions)[] {
            (new("unicorn"),new()), (new("unicorn",CaseSensitive:true),new()),
            (new("unicorn"),new(){ Grouping = LexicalGrouping.Headword, HeadwordMap = new Dictionary<string,string>{{"ponies","unicorn"}} }),
            (new("horse"),new(LemmatizeEnglish:true)), (new("k"),new()), (new("cat"),new(){ReadPosTags=true}),
            (new("unc.*n", SearchMode.Regex), new()), (new("quiet"),new(){TokenPattern="[A-Za-z]+"}) })
        {
            var query = new ResearchConcordanceQuery(search);
            var expected = engine.ResearchKwic(documents,query, options:profile).Select(h => (h.Hit.DocumentId,h.Hit.Start,h.Hit.Length));
            var rows = new ConcordanceRows(engine.OpenConcordance(disk,query, options:profile),query);
            Assert.Equal(expected, rows.Select(r => (r.DocumentId!,r.Start,r.Length)));
        }
    }

    [Fact]
    public void LargeResultReadsAcrossSpilledBlocksAndSparseContexts()
    {
        const int perDocument = 22000;
        const string words = "top fox dew. ";
        string dense = string.Concat(Enumerable.Repeat(words, perDocument));
        string sparse = string.Concat(Enumerable.Repeat("xyz ", 48));
        var documents = FileCorpusSnapshot.Capture([
            new TextDocument("0","first",dense), new TextDocument("1","second",dense),
            new TextDocument("2","third",dense), new TextDocument("3","last",sparse + "fox fox " + sparse + sparse)]);
        var query = new ResearchConcordanceQuery(new SearchOptions("fox"));
        var engine = new TextAnalysisService();
        var snapshot = engine.OpenConcordance(documents, query, 3);
        var rows = new ConcordanceRows(snapshot, query);
        Assert.Equal(3 * perDocument + 2, rows.Count);
        foreach (int index in new[] { 0, perDocument - 1, perDocument, perDocument * 2, perDocument * 3 - 1 })
        {
            var row = rows[index];
            Assert.Equal((index / perDocument).ToString(), row.DocumentId);
            Assert.Equal(words.Length * (index % perDocument) + 4, row.Start);
            Assert.Equal("top", row.Kwic!.LeftWords[0]);
            Assert.Equal("dew", row.Kwic.RightWords[0]);
        }
        var last = rows[^1];
        Assert.Equal("fox", last.Kwic!.LeftWords[0]);
        Assert.Equal("xyz", last.Kwic.LeftWords[31]);
        Assert.All(last.Kwic.RightWords, w => Assert.Equal("xyz", w));
        Assert.Equal(32, last.Kwic.RightWords.Count);
        var view = rows.View("last", [0], 4, true, [], false);
        var export = TabularExportSnapshot.Create(AnalysisCalculator.KwicColumns, view, [4,2]);
        Assert.Equal(new object?[] {sparse.Length + 5, "fox"}, export.Rows[0]);
        Assert.Equal(new object?[] {sparse.Length + 1, "fox"}, export.Rows[1]);
    }

    [Theory]
    [InlineData(AnalysisBackend.Auto, ContextUnit.Words, 0)]
    [InlineData(AnalysisBackend.Auto, ContextUnit.Characters, 2)]
    [InlineData(AnalysisBackend.Managed, ContextUnit.Words, 2)]
    public void DiskAndMemoryViewsMatchEagerRowsForSubstringsAndEmptyDocuments(AnalysisBackend backend, ContextUnit unit, int window)
    {
        TextDocument[] documents =
        [
            new("3", "three", "ä fox Å. 🙂föx! FoX with suffix end."),
            new("0", "none", "A quiet lake."), new("1", "one", "été x Fox 🙂 fox FoX."),
            new("1", "duplicate", "fox")
        ];
        var query = new ResearchConcordanceQuery(new SearchOptions("f.x|ff", SearchMode.Regex, WholeWord: false));
        var engine = new TextAnalysisService(executionOptions: new() { AnalysisBackend = backend });
        var expected = AnalysisCalculator.BuildKwicResultRows(engine.ResearchKwic(documents, query, window, unit), query);
        foreach (var sources in new IReadOnlyList<TextDocument>[] { documents, FileCorpusSnapshot.Capture(documents) })
        {
            var view = new ConcordanceRows(engine.OpenConcordance(sources, query, window, unit), query);
            Assert.Equal(expected.Count, view.Count);
            for (int i = 0; i < view.Count; i++)
            {
                var row = view[i];
                Assert.Equal(expected[i].DocumentId, row.DocumentId);
                Assert.Equal(expected[i].Start, row.Start);
                Assert.Equal(expected[i].Length, row.Length);
                Assert.Equal(expected[i].Values.ToArray(), row.Values.ToArray());
                Assert.Equal(expected[i].Kwic!.LeftWords, row.Kwic!.LeftWords);
                Assert.Equal(expected[i].Kwic!.RightWords, row.Kwic!.RightWords);
                Assert.Equal(documents.First(d => d.Id == row.DocumentId), view.Source(row.DocumentId!));
            }
            int[] columns = [2, 0, 4];
            var sorted = view.View("fox", columns, -1, false, ["L1","R1","hit"], true);
            var reference = expected.Where(r => ((string)r.Values[2]!).Contains("fox", StringComparison.CurrentCultureIgnoreCase))
                .OrderByDescending(r => r.Kwic!.LeftWords.FirstOrDefault() ?? "", StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(r => r.Kwic!.RightWords.FirstOrDefault() ?? "", StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(r => (string)r.Values[2]!, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(r => r.DocumentId, StringComparer.Ordinal).ThenBy(r => r.Start).ToArray();
            Assert.Equal(reference.Select(r => (r.DocumentId,r.Start)), sorted.Select(r => (r.DocumentId,r.Start)));
            var export = TabularExportSnapshot.Create(AnalysisCalculator.KwicColumns, sorted, columns);
            columns[0] = 3;
            Assert.Equal(reference.Select(r => r.Values[2]), export.Rows.Select(r => r[0]));
            Assert.Equal(reference.Select(r => r.Values[4]), export.Rows.Select(r => r[2]));
            Assert.Same(view, new CalculationResult(AnalysisCalculator.KwicColumns, view).Rows);
        }
        Assert.Throws<OperationCanceledException>(() => engine.OpenConcordance(documents, query, ct: new CancellationToken(true)));
    }
}
