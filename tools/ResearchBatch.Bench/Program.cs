using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WordZ.Core.Analysis;
using WordZ.Core.Statistics;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var engine = new TextAnalysisService(executionOptions: new(){ AnalysisBackend=AnalysisBackend.Rust, MaxDegreeOfParallelism=4 });
var options=new TokenizationOptions{UsePersistentIndex=false};
string scenario=args.Single();
Func<bool,object> run;
if(scenario == "advanced" || scenario.StartsWith("advanced-", StringComparison.Ordinal))
{
    var body = new StringBuilder();
    for (int i=0; i<42000; i++)
        body.Append("left marker").Append((i%130).ToString("D3")).Append(" anchor filler; ");
    var doc = new TextDocument("doc","doc",body.ToString());
    int queryCount = scenario == "advanced" ? 96 : int.Parse(scenario.AsSpan("advanced-".Length), CultureInfo.InvariantCulture);
    var alternatives=Enumerable.Range(0,queryCount).Select(i=>new SearchOptions("marker"+i.ToString("D3")+(i%3==0?" anchor":""))).ToArray();
    var conditions=new ContextCondition[]{ new(new("left"),2,0),new(new("banned"),2,2,true) };
    var search=new SearchOptions(""){ Advanced=new(alternatives,conditions) };
    run=warm=>engine.Search(warm?doc with {Text=doc.Text[..4096]}:doc,search,options);
}
else if(scenario=="slots")
{
    var docs=Enumerable.Range(0,8).Select(d=>{
        var body=new StringBuilder();
        for(int i=0;i<3200;i++) body.Append($"pivot v{(i*31+d)%89} g{i%151} w{(i*17+d)%127} fixed end. ");
        return new TextDocument(d.ToString(),"doc"+d,body.ToString());
    }).ToArray();
    run=warm=>engine.ResearchSequences(warm?docs.Select(d=>d with {Text=d.Text[..512]}):docs,6,
        new("pivot"),ClusterNodePosition.Left,[1,3],options);
}
else if (scenario == "diverse-slots")
{
    var documents = Enumerable.Range(0, 4).Select(doc =>
    {
        var text = new StringBuilder();
        for (int i = 0; i < 50_000; i++)
        {
            var id = doc * 50_000 + i;
            text.Append("pivot v").Append(i % 13).Append(" group").Append(id.ToString("D6")).Append(" end. ");
        }
        return new TextDocument(doc.ToString(), "doc" + doc, text.ToString());
    }).ToArray();
    run = warm => engine.ResearchSequences(warm ? documents.Select(d => d with { Text = d.Text[..256] }) : documents,
        4, new("pivot"), ClusterNodePosition.Left, [1], options);
}
else if(scenario=="keyword")
{
    ResearchFrequencyList Corpus(int side,int n){
        var rows=Enumerable.Range(0,n).Select(i=>new ResearchFrequencyRow($"word{(side==0?i:i+5000):D6}",i%97+1,1)).ToArray();
        return new(rows,rows.Sum(r=>r.Frequency),8,ResearchItemSource.Word,"tokens");
    }
    var t=Corpus(0,70000);var r=Corpus(1,70000);var small=Corpus(0,256);
    var selection=new KeywordComparisonOptions{EffectTopCount=5000,TopCount=250,Bonferroni=true};
    run=warm=>KeywordComparison.Compare(warm?small:t,warm?small:r,selection,default,AnalysisBackend.Rust);
}
else throw new ArgumentOutOfRangeException(nameof(scenario));
_ = run(true); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
using var process=Process.GetCurrentProcess();
long bytes=GC.GetTotalAllocatedBytes(true);long started=Stopwatch.GetTimestamp();
var result=run(false);
double ms=Stopwatch.GetElapsedTime(started).TotalMilliseconds;
long allocated=GC.GetTotalAllocatedBytes(true)-bytes;
process.Refresh();long peak=process.PeakWorkingSet64;
int rows=result switch {IReadOnlyList<TextMatch> matches=>matches.Count, ResearchSequenceResult s=>s.Rows.Count,
    KeywordComparisonResult k=>k.Rows.Count,_=>0};
using var sha=SHA256.Create();
using var sink=new CryptoStream(Stream.Null,sha,CryptoStreamMode.Write);
JsonSerializer.Serialize(sink,result,result.GetType(),new JsonSerializerOptions{NumberHandling=JsonNumberHandling.AllowNamedFloatingPointLiterals});
sink.FlushFinalBlock();
Console.WriteLine(JsonSerializer.Serialize(new{scenario,ms,peak,allocated,rows,digest=Convert.ToHexString(sha.Hash!)}));
