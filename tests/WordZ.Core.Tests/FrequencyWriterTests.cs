using System.Runtime.InteropServices;
using WordZ.Core.Analysis;
using WordZ.Core.Storage;

namespace WordZ.Core.Tests;

public sealed class FrequencyWriterTests
{
    [Fact]
    public void RustMergePreservesFilteredRangesAndKeysAcrossBatchAndDocumentBoundaries()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var words = Enumerable.Range(0, 779).Select(i => $"word{i:D4}").Append("café").Append("κόσμος").Append("𐐀").ToArray();
        var docs = FileCorpusSnapshot.Capture([
            new TextDocument("1", "first", string.Join(" ", words) + ". " + string.Join(" ", words.Where((_, i) => i % 3 == 0))),
            new TextDocument("2", "second", string.Join(". ", words.Where((_, i) => i % 2 == 0).Reverse())),
            new TextDocument("3", "third", string.Join(" ", words.Where((_, i) => i % 7 == 0)))
        ]);
        var stops = words.Where((_, i) => i % 11 == 0).ToHashSet(StringComparer.Ordinal);
        var profile = new TokenizationOptions(CaseSensitive: true, Stopwords: stops);
        CorpusProfile Run(AnalysisBackend backend) => new TextAnalysisService(executionOptions: new() { AnalysisBackend = backend })
            .AnalyzeDiskCorpus(docs, profile, 1000, 50, 1, 1, false);
        var managed = Run(AnalysisBackend.Managed);
        var rust = Run(AnalysisBackend.Rust);
        Assert.Equal(managed.Overview, rust.Overview);
        Assert.True(rust.Rows.Count > 512);
        Assert.Equal(managed.Rows.ToArray(), rust.Rows.ToArray());
        Assert.All(rust.Rows, row => Assert.DoesNotContain(row.Word, stops));
    }
}
