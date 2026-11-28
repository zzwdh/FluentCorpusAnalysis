using System.Runtime.InteropServices;
using System.Text.Json;
using WordZ.Core.Analysis;

namespace WordZ.Core.Tests;

public sealed class RustCollocationTests
{
    [Theory]
    [InlineData(false, 3, 3, 4)]
    [InlineData(true, 0, 3, 1)]
    [InlineData(true, 3, 0, 4)]
    public void BothCollocationModelsMatchAcrossQueriesAndScopes(bool sentences, int left, int right, int workers)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var managed = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Managed, MaxDegreeOfParallelism = workers });
        var native = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Rust, MaxDegreeOfParallelism = workers });
        var first = new TextDocument("one", "One", "fox node x node. next x node. node x foo. node ˚.");
        var second = new TextDocument("two", "Two", "x node dog. x node. next node x.");
        var noHits = new TextDocument("none", "No nodes", "x x x x x dog.");
        var options = new TokenizationOptions(RespectSentenceBoundaries: sentences, Stopwords: new HashSet<string> { "dog" });
        TextDocument[][] scopes = [[first], [first, second, noHits, first, new("empty", "Empty", "")], []];
        SearchOptions[] queries = [new("node"), new(@"node\. next", SearchMode.Regex), new(@"[.˚]", SearchMode.Regex, WholeWord: false), new("absent")];
        foreach (var docs in scopes)
        foreach (var query in queries)
        {
            var research = managed.ResearchCollocates(docs, query, left, right, options);
            Assert.Equal(JsonSerializer.Serialize(research),
                JsonSerializer.Serialize(native.ResearchCollocates(docs, query, left, right, options)));
            var legacy = managed.Collocates(docs, query, left, right, options);
            Assert.Equal(JsonSerializer.Serialize(legacy),
                JsonSerializer.Serialize(native.Collocates(docs, query, left, right, options)));
        }
    }
}
