using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WordZ.Core.Analysis;
using WordZ.Core.IO;
using WordZ.Core.Storage;
using WordZ.Workflows;

string scenario = args[0], path = args[1], db = args[2];
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
if (scenario.StartsWith("positions-"))
{
    var words = Enumerable.Range(0, 131072).Select(i=>i%1024==0 ? "rare" : "w"+(i%257)).ToArray();
    var source = new TextDocument("bench", "bench", string.Join(' ',words));
    var engine = new TextAnalysisService(tokenCache:new SqliteAnalysisTokenCache(db));
    engine.Tokenize(source);
    engine.Search(source,new("rare"));
    if (scenario=="positions-hot") engine.Search(source,new("rare"));
    string[] queries = ["rare","w97","absent"];
    int cycles = scenario=="positions-hot" ? 16 : 1;
    var results = new List<IReadOnlyList<TextMatch>>();
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    long allocationStart = GC.GetTotalAllocatedBytes(true);
    var clock=Stopwatch.StartNew();
    for (int i=0; i<cycles; i++)
        foreach(var query in queries) results.Add(engine.Search(source,new(query)));
    clock.Stop();
    var allocations = GC.GetTotalAllocatedBytes(true) - allocationStart;
    long workingSet = Process.GetCurrentProcess().PeakWorkingSet64;
    var expected = queries.Select(q=>words.Select((word,index)=>(word,index)).Where(p=>p.word==q).Select(p=>p.index).ToArray()).ToArray();
    for (int i=0;i<results.Count;i++)
    {
        if (!results[i].Select(m=>m.TokenIndex).SequenceEqual(expected[i%queries.Length])) throw new Exception("Token position mismatch");
        foreach(var m in results[i])
            if (!source.Text.AsSpan(m.Start,m.Length).SequenceEqual(queries[i%queries.Length])) throw new Exception("Source span mismatch");
    }
    Console.WriteLine(JsonSerializer.Serialize(new { scenario, ms=clock.Elapsed.TotalMilliseconds, delta=allocations,
        peak=workingSet, bytes=Encoding.UTF8.GetByteCount(source.Text), digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(results))) }));
    return;
}
var repo = new CorpusRepository(db);
await repo.InitializeAsync();
var lib = new LibraryImportService(repo);
string warm = Path.ChangeExtension(db, ".txt");
await File.WriteAllTextAsync(warm, "a small warm up");
await lib.ImportAsync([warm], new());
if (scenario == "duplicate") await lib.ImportAsync([path], new());
bool decode = scenario.StartsWith("decode");
GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
long allocated = GC.GetTotalAllocatedBytes(true);
var watch = Stopwatch.StartNew();
ImportedText? text = null;
if (decode) text = await CorpusFileImporter.ReadAsync(path);
else
{
    var report = await lib.ImportAsync([path], new());
    if (report.Failures.Count > 0) throw report.Failures[0].Error;
    if (scenario == "duplicate" ? report.Skipped != 1 : report.Imported != 1) throw new InvalidDataException("Import count");
}
watch.Stop();
long delta = GC.GetTotalAllocatedBytes(true) - allocated;
using var process = Process.GetCurrentProcess();
long peak = process.PeakWorkingSet64;
string actual = text?.Text ?? (await repo.LoadDocumentAsync((await repo.ListDocumentsAsync()).Single(d => d.Name == Path.GetFileName(path)).Id))!.Text;
Console.WriteLine(JsonSerializer.Serialize(new { scenario, ms=watch.Elapsed.TotalMilliseconds, delta, peak,
    bytes=Encoding.UTF8.GetByteCount(actual), digest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(actual))) }));
