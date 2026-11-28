using System.Runtime.InteropServices;
using System.Text.Json;
using WordZ.Core.Analysis;

namespace WordZ.Core.Tests;

public sealed class RustEngineParityTests
{
    private static bool Supported => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
    private static TextAnalysisService Engine(AnalysisBackend mode) => new(executionOptions: new() { AnalysisBackend = mode });

    [Fact]
    public void DefaultTokenizerPreservesEveryFieldAcrossPagesAndLexicalRules()
    {
        if (!Supported) return;
        var csharp = Engine(AnalysisBackend.Managed);
        var rust = Engine(AnalysisBackend.Rust);
        var text = "Dr. Ada; MRS.  Émilie. prof.李。甲乙𠀀，上海自然语言！ Foo’bar 'ALPHA' red/NN red/VB "
            + "1\u0301a a\u20DDx ① ¼ 𐐀 ١ 1_a \u0085\v\f\tDr.\r\nX!\uD800ok\uDFFF; ";
        var doc = new TextDocument("unicode", "", string.Concat(Enumerable.Repeat(text, 64)));
        foreach (var options in new TokenizationOptions[] {
            new(), new(CaseSensitive: true){ExcludePunctuation=false}, new(LemmatizeEnglish:true),
            new(){CustomChineseWords=["上海自然语言"]}, new(){ReadPosTags=true, Grouping=LexicalGrouping.HeadwordPos,
                HeadwordMap=new Dictionary<string,string>{{"red","color"}}}, new(){TokenPattern=@"\p{L}+"} })
            Assert.Equal(csharp.Tokenize(doc, options).ToArray(), rust.Tokenize(doc, options).ToArray());
    }

    [Fact]
    public void GeneralSequencesPreservePopulationsVariantsRangesAndLookupOrder()
    {
        if (!Supported) return;
        var csharp = Engine(AnalysisBackend.Managed);
        var rust = Engine(AnalysisBackend.Rust);
        TextDocument[] docs = [new("a","","one * x a b. one a x a q. one b x a b."),
            new("b","","one a x a b. one q x a c. one a x a b."), new("empty","","")];
        var opts = new TokenizationOptions(Stopwords:new HashSet<string>{"q"}){ExcludePunctuation=false};
        foreach (int n in new[]{1,2,3,6,7,100})
        foreach (var slots in new[]{Array.Empty<int>(),new[]{0},new[]{0,n-1}}.Where(s => s.Length < n))
        foreach (var search in new SearchOptions?[]{null,new("a")})
        foreach (var edge in search is null ? new[]{ClusterNodePosition.Anywhere} : Enum.GetValues<ClusterNodePosition>())
        {
            var managed = csharp.ResearchSequences(docs,n,search,edge,slots,opts);
            var native = rust.ResearchSequences(docs,n,search,edge,slots,opts);
            Assert.Equal(JsonSerializer.Serialize(managed),JsonSerializer.Serialize(native));
        }
        foreach (var query in new[]{new SearchOptions("a"),new SearchOptions("[ax]",SearchMode.Regex)})
        {
            Assert.Equal(JsonSerializer.Serialize(csharp.Clusters(docs,query,3,opts)),
                         JsonSerializer.Serialize(rust.Clusters(docs,query,3,opts)));
        }
    }
}
