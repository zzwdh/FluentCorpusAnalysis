using System.Runtime.InteropServices;
using System.Text.Json;
using WordZ.Core.Analysis;

namespace WordZ.Core.Tests;

public sealed class RustFixedNGramTests
{
    [Theory]
    [InlineData(2, 4, true)]
    [InlineData(3, 1, true)]
    [InlineData(4, 1, false)]
    [InlineData(5, 4, true)]
    [InlineData(3, 4, false)]
    public void FixedNGramsPreserveResearchRowsAndLookups(int width, int workers, bool respectSentences)
    {
        TextDocument[] docs =
        [
            new("one", "First", "a b c x y z. a b c x y z. skip * 𠀀 cat y z."),
            new("two", "Second", "a\tb c x y z. skip * 𠀀 cat y z. a b c x y z."),
            new("two", "Duplicate ID", "already seen"),
            new("short", "Short", "a b"),
            new("empty", "Empty", "")
        ];
        var options = new TokenizationOptions(RespectSentenceBoundaries: respectSentences,
            Stopwords: new HashSet<string> { "skip" })
        {
            ExcludePunctuation = false,
            TokenPattern = @"a b|b c|[^\s.]+"
        };
        var managed = new TextAnalysisService(executionOptions: new() { MaxDegreeOfParallelism = workers, FixedNGramBackend = FixedNGramBackend.Managed });
        var rust = new TextAnalysisService(executionOptions: new() { MaxDegreeOfParallelism = workers, FixedNGramBackend = FixedNGramBackend.Rust });
        var expected = managed.ResearchSequences(docs, width, options: options);
        Assert.NotEmpty(expected.Rows);
        Assert.True(expected.Population > expected.Rows.Sum(row => row.Frequency));
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            Assert.Throws<PlatformNotSupportedException>(() => rust.ResearchSequences(docs, width, options: options));
            Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(new TextAnalysisService().ResearchSequences(docs, width, options: options)));
            return;
        }
        var actual = rust.ResearchSequences(docs, width, options: options);
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));
        Assert.Contains(actual.Rows, row => row.PatternTokens.Contains("a b"));
        Assert.Contains(actual.Rows, row => row.PatternTokens.Contains("b c"));
        Assert.Contains(actual.Rows, row => row.PatternTokens.Contains("*"));
        foreach (var row in actual.Rows)
        {
            var query = new ResearchConcordanceQuery(new(""), row.PatternTokens) { OpenSlotPositions = [] };
            var hits = rust.ResearchKwic(docs, query, options: options);
            Assert.Equal(row.Frequency, hits.Count);
        }
    }
}
