using WordZ.Core.Analysis;
using WordZ.Core.Storage;
using WordZ.Workflows;

namespace WordZ.Workflows.Tests;

public class DiskFrequencyTests
{
    [Theory]
    [InlineData(AnalysisBackend.Managed, true)]
    [InlineData(AnalysisBackend.Auto, true)]
    [InlineData(AnalysisBackend.Auto, false)]
    public void DiskProfilePreservesOrderingFiltersDenominatorsAndMemberDetails(AnalysisBackend backend, bool grouped)
    {
        var engine = new TextAnalysisService { ExecutionOptions = new() { AnalysisBackend = backend } };
        var calculator = new AnalysisCalculator(engine);
        TextDocument[] docs = [new("1", "A", "Wolves/n fox/n wolf/n. Skip/v 狼/n. 𐐀/n"),
            new("2", "B", "wolf/n skip/v. Wolves/n fox/n. 𐐀/n"),
            new("1", "duplicate", "wrong")];
        var disk = FileCorpusSnapshot.Capture(docs);
        var options = new TokenizationOptions(Stopwords: new HashSet<string> { "skip" })
        {
            ReadPosTags = grouped, Grouping = grouped ? LexicalGrouping.Headword : LexicalGrouping.Surface,
            HeadwordMap = grouped ? new Dictionary<string, string> { ["wolves"] = "wolf" } : null
        };
        var parameters = ResearchParameters.Default with { MinFrequency = 2, MinRange = 2, SentenceRange = true };
        CalculationResult Run(IReadOnlyList<TextDocument> source) => calculator.Calculate(
            new("frequency", source, [], new(""), options, 2, 2, 2, 1000, 3, parameters));
        var expected = Run(docs.Take(2).ToArray());
        var actual = Run(disk);
        Assert.Equal(expected.Overview, actual.Overview);
        Assert.True(actual.Rows.Count > 0);
        Assert.Equal(expected.Rows.Count, actual.Rows.Count);
        for (int i = 0; i < expected.Rows.Count; i++)
        {
            var before = expected.Rows[i];
            var after = actual.Rows[i];
            Assert.Equal(before.Values.ToArray(), after.Values.ToArray());
            Assert.Same(disk, after.Sources);
            Assert.Equal(before.Detail?.Rows.Count, after.Detail?.Rows.Count);
            for (int j = 0; j < (before.Detail?.Rows.Count ?? 0); j++)
                Assert.Equal(before.Detail!.Rows[j].Values.ToArray(), after.Detail!.Rows[j].Values.ToArray());
        }
    }

    [Fact]
    public void DiskRanksSupportRandomPagesEmptySelectionsAndCancellation()
    {
        var calculator = new AnalysisCalculator(new TextAnalysisService());
        var words = Enumerable.Range(0, 950).Select(i => $"term{i:D4}").ToArray();
        var disk = FileCorpusSnapshot.Capture([new TextDocument("1", "Page", string.Join(" ", words.Reverse()))]);
        var result = calculator.Calculate(new("frequency", disk, [], new(""), new(), 2, 2, 2));
        Assert.Equal(words.Length, result.Rows.Count);
        foreach (var i in new[] { 949, 0, 256, 255, 800 })
        {
            Assert.Equal(i + 1, result.Rows[i].Values[0]);
            Assert.Equal(words[i], result.Rows[i].Values[1]);
        }
        var ranked = Assert.IsAssignableFrom<IFrequencyResultRows>(result.Rows);
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var sorted = ranked.CreateView("term00", [1], 1, true, culture);
        Assert.Equal(100, sorted.Count);
        Assert.Equal("term0099", sorted[0].Values[1]);
        Assert.Equal(100, sorted[0].Values[0]);
        var byFrequency = ranked.CreateView("", [1], 2, true, culture);
        Assert.Equal(words[0], byFrequency[0].Values[1]);
        var empty = FileCorpusSnapshot.Capture(Array.Empty<TextDocument>());
        var blank = calculator.Calculate(new("frequency", empty, [], new(""), new(), 2, 2, 2));
        Assert.Empty(blank.Rows);
        Assert.Equal(0, blank.Overview!.Tokens);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => FileCorpusSnapshot.Capture(Array.Empty<TextDocument>(), cancelled.Token));
    }

    [Fact]
    public void InterruptedCaptureAndCountCanBeRetried()
    {
        using var cancellation = new CancellationTokenSource();
        IEnumerable<TextDocument> Interrupted()
        {
            yield return new("1", "first", "red fox.");
            cancellation.Cancel();
            yield return new("2", "second", "blue fox.");
        }
        Assert.Throws<OperationCanceledException>(() => FileCorpusSnapshot.Capture(Interrupted(), cancellation.Token));

        var disk = FileCorpusSnapshot.Capture([new TextDocument("2", "second", "blue fox.")]);
        using var counting = new CancellationTokenSource();
        var engine = new TextAnalysisService();
        engine.ExecutionOptions = new() { EnterWorkerScope = () => { counting.Cancel(); return null!; } };
        var calculator = new AnalysisCalculator(engine);
        var request = new AnalysisRequest("frequency", disk, [], new(""), new(), 2, 2, 2);
        Assert.Throws<OperationCanceledException>(() => calculator.Calculate(request, counting.Token));
        engine.ExecutionOptions = new();
        Assert.Equal(2, calculator.Calculate(request).Overview!.Tokens);
    }

    [Fact]
    public void OrderedViewsKeepExactUtf16OffsetsAndOriginalVersions()
    {
        TextDocument[] docs = [new("1", "Emoji", "ab😸cd"), new("2", "Second", "雪。")];
        var disk = FileCorpusSnapshot.Capture(docs);
        var view = disk.SelectOrdered([2, 1, 2, 999]);
        docs[0] = new("1", "Edited", "changed");
        Assert.Equal("Second", view.GetName(0));
        Assert.Equal("😸", view.ReadTextRange(1, 2, 2));
        Assert.Equal(2, view.Union(disk).Count);
        Assert.Equal("ab😸cd", view[1].Text);
        Assert.Throws<ArgumentOutOfRangeException>(() => view.ReadTextRange(1, 3, 9));
    }
}
