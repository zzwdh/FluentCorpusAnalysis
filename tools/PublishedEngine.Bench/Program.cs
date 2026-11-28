using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WordZ.Core.Analysis;
using WordZ.Workflows;

// Compile once against the older publication's public API and run the same IL
// with each published pair of Core/Application assemblies under default options.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
string operation = args.Single();
bool mixed = operation == "mixed-frequency";
string route = operation switch { "mixed-frequency" => "frequency", "ngram3" or "slots7" => "ngram", _ => operation };
int width = operation == "slots7" ? 7 : 3;
var research = operation == "slots7" ? ResearchParameters.Default with { OpenSlots = "2,4" } : ResearchParameters.Default;
string verse = mixed ? "南京市长江大桥，研究生命起源。corpus analysis 与语言研究。 " :
    "The quick fox walks by the river. A quick fox walks through the woods. Researchers study words and compare texts. ";
int bytesPerDoc = mixed ? 65536 : 262144;
int repeats = bytesPerDoc / Encoding.UTF8.GetByteCount(verse);
var body = string.Concat(Enumerable.Repeat(verse, repeats));
var docs = Enumerable.Range(0,4).Select(i => new TextDocument(i.ToString(),"sample"+i,body+" marker"+i+".")).ToArray();
var calc = new AnalysisCalculator(new TextAnalysisService(executionOptions:new(){ MaxDegreeOfParallelism=4 }));
AnalysisRequest Request(TextDocument[] source) => new(route, source, [], new("fox"), new(), width, 5, 5, research:research);
_ = calc.Calculate(Request([new("warm","warm",string.Concat(Enumerable.Repeat(verse,128)))]));
var input = Request(docs);
GC.Collect();
GC.WaitForPendingFinalizers();
GC.Collect();
var process = Process.GetCurrentProcess();
long allocated = GC.GetTotalAllocatedBytes(true);
long start = Stopwatch.GetTimestamp();
var result = calc.Calculate(input);
double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
long bytes = GC.GetTotalAllocatedBytes(true)-allocated;
process.Refresh();
long peak = process.PeakWorkingSet64;
var digestRows = result.Rows.Select(r => new { r.Values,r.Start,r.Length,r.Lookup,
    Variants = r.Detail?.Rows.Select(v => new { v.Values,v.Lookup }) });
var payload = JsonSerializer.SerializeToUtf8Bytes(new { result.Summary, result.Overview, Rows = digestRows });
Console.WriteLine(JsonSerializer.Serialize(new {
    operation, ms, allocated = bytes, peakWorkingSet = peak, rows=result.Rows.Count,
    utf8Bytes=docs.Sum(d=>Encoding.UTF8.GetByteCount(d.Text)),
    nativeLoaded=process.Modules.Cast<ProcessModule>().Any(m=>m.ModuleName=="fluent_corpus_engine.dll"),
    digest=Convert.ToHexString(SHA256.HashData(payload))
}));
