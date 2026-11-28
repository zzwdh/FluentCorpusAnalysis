using System.Runtime.InteropServices;
using WordZ.Core.Analysis;

namespace WordZ.Core.Tests;

public sealed class NativeSearchTests
{
    [Fact]
    public void NativeSearchPreservesUtf16SpansAcrossMatchModesAndLexicalViews()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var managed = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Managed });
        var native = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Rust });
        var body = string.Concat(Enumerable.Repeat("aa aaa fox FOXFOX FOX. run ran running fox\t\r\nred. 算法研究 𠀀. K k K. be/VBD. ", 140));
        var document = new TextDocument("a", "body", body);
        var lexical = new[] {
            new TokenizationOptions(),
            new TokenizationOptions(LemmatizeEnglish:true),
            new TokenizationOptions { ReadPosTags = true, Grouping = LexicalGrouping.Headword, HeadwordMap = new Dictionary<string,string> { ["fox"] = "vulpes" } }
        };
        foreach (var options in lexical)
        foreach (var query in new[] {
            new SearchOptions("fox"), new("aa", WholeWord:false), new("aa"), new("算", CaseSensitive:true),
            new("𠀀", CaseSensitive:true), new("k", WholeWord:false), new("  fox red  "), new("run"), new("vulpes"),
            new(@"r(?:an|un(?:ning)?)", SearchMode.Regex), new("fo?",SearchMode.Wildcard),
            new(@"(?=f)|[A-Z]+|\.", SearchMode.Regex, WholeWord:false),
            new("fox", RegexTimeoutMilliseconds: 100), new("be") { MatchSurface = true } })
        {
            var expected = managed.Search(document, query, options);
            var actual = native.Search(document, query, options);
            Assert.Equal(expected.ToArray(), actual.ToArray());
        }
    }

    [Fact]
    public void LiteralAsciiBatchesFilterBeforeCappingAndPreserveNonoverlap()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var managed = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Managed });
        var native = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Rust });
        var body = string.Concat(Enumerable.Repeat("foxy FOXFOX FOX fox. aaaa aa. ", 400));
        var doc = new TextDocument("id","file",body);
        foreach (var query in new[] {
            new SearchOptions("  fox  ", MaxMatches:800), new("FOx",WholeWord:false),
            new("aa", MaxMatches:400), new("aaa",WholeWord:false), new("AA",CaseSensitive:true),
            new(@"(?<=f)o|fox",SearchMode.Regex,WholeWord:false), new("not-present"),
            new("fox",SearchMode.Regex,WholeWord:false,MaxMatches:2000) })
        {
            Assert.Equal(managed.Search(doc, query).ToArray(), native.Search(doc, query).ToArray());
        }
        foreach (var mode in new[] { SearchMode.Literal, SearchMode.Regex, SearchMode.Wildcard })
        {
            var capped = new SearchOptions("fox",mode,MaxMatches:799);
            Assert.Equal(Assert.Throws<InvalidOperationException>(() => managed.Search(doc, capped)).Message,
                Assert.Throws<InvalidOperationException>(() => native.Search(doc, capped)).Message);
        }
        Assert.Throws<OperationCanceledException>(() => native.Search(doc, new("fox"), cancellationToken: new CancellationToken(true)));
    }
}
