using WordZ.App;
using WordZ.Workflows;

namespace WordZ.Diagnostics.Tests;

public sealed class WorkspaceAndPipelineTests
{
    public sealed record State(string Route, long[] Documents);

    [Fact]
    public void WorkspaceRoundTripsAndPreservesUnreadableOrFutureState()
    {
        var directory = Path.Combine(Path.GetTempPath(), "wordz-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "workspace.json");
        try
        {
            Assert.True(WorkspaceStateStore.Save(path, new State("kwic", [4, 7])));
            var loaded = WorkspaceStateStore.Load<State>(path)!;
            Assert.Equal("kwic", loaded.Route);
            Assert.Equal(new long[] { 4, 7 }, loaded.Documents);
            Assert.Single(Directory.GetFiles(directory));
            const string future = """{"Version":99,"State":{"Route":"plot","Documents":[3]}}""";
            File.WriteAllText(path, future);
            Assert.Null(WorkspaceStateStore.Load<State>(path));
            Assert.Equal(future, File.ReadAllText(path));
            File.WriteAllText(path, "{broken");
            Assert.Null(WorkspaceStateStore.Load<State>(path));
            Assert.Equal("{broken", File.ReadAllText(path));
        }
        finally { File.Delete(path); Directory.Delete(directory); }
    }

    [Fact]
    public void OversizedWorkspaceDoesNotReplacePreviousState()
    {
        var directory = Path.Combine(Path.GetTempPath(), "wordz-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "workspace.json");
        try
        {
            WorkspaceStateStore.Save(path, new State("library", []));
            Assert.Throws<InvalidOperationException>(() => WorkspaceStateStore.Save(path, new State(new string('x', 5 * 1024 * 1024), [])));
            Assert.Equal("library", WorkspaceStateStore.Load<State>(path)!.Route);
            Assert.Single(Directory.GetFiles(directory));
        }
        finally { File.Delete(path); Directory.Delete(directory); }
    }

    [Fact]
    public void OversizedWorkspaceSavesBoundedFallbackAndReportsIncompleteState()
    {
        var directory = Path.Combine(Path.GetTempPath(), "wordz-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "workspace.json");
        try
        {
            var oversized = new State(new string('x', 5 * 1024 * 1024), [4, 7]);
            var fallback = new State("locator", [4, 7]);
            Assert.False(WorkspaceStateStore.Save(path, oversized, oversizedFallback: fallback));
            var loaded = WorkspaceStateStore.Load<State>(path)!;
            Assert.Equal(fallback.Route, loaded.Route);
            Assert.Equal(fallback.Documents, loaded.Documents);
            Assert.InRange(new FileInfo(path).Length, 1, 4 * 1024 * 1024);
            Assert.Single(Directory.GetFiles(directory));
        }
        finally { File.Delete(path); Directory.Delete(directory); }
    }

    [Fact]
    public void OversizedFallbackDoesNotReplacePreviousState()
    {
        var directory = Path.Combine(Path.GetTempPath(), "wordz-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "workspace.json");
        try
        {
            Assert.True(WorkspaceStateStore.Save(path, new State("library", [9])));
            var original = File.ReadAllBytes(path);
            var oversized = new State(new string('x', 5 * 1024 * 1024), []);
            var stillOversized = new State(new string('y', 5 * 1024 * 1024), []);
            Assert.Throws<InvalidOperationException>(() => WorkspaceStateStore.Save(path, oversized, oversizedFallback: stillOversized));
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Equal("library", WorkspaceStateStore.Load<State>(path)!.Route);
            Assert.Single(Directory.GetFiles(directory));
        }
        finally { File.Delete(path); Directory.Delete(directory); }
    }

    [Fact]
    public async Task PrefetchPreservesOrderAndHonorsWeightedBudget()
    {
        var running = 0; var peak = 0;
        async Task<int> Prepare(int value, CancellationToken ct)
        {
            var count = Interlocked.Increment(ref running);
            lock (this) peak = Math.Max(peak, count);
            try { await Task.Delay(value % 2 == 0 ? 40 : 5, ct); return value * 2; }
            finally { Interlocked.Decrement(ref running); }
        }
        var results = new List<int>();
        await foreach (var item in OrderedWorkPipeline.Run(Enumerable.Range(0, 8), 4, 20, _ => 10, Prepare)) results.Add(item.Result);
        Assert.Equal(Enumerable.Range(0, 8).Select(x => x * 2), results);
        Assert.InRange(peak, 1, 2);
        Assert.Equal(0, running);
    }

    [Fact]
    public async Task DisposingPrefetchCancelsAndJoinsOutstandingReads()
    {
        var outstanding = 0;
        async Task<int> Prepare(int value, CancellationToken ct)
        {
            Interlocked.Increment(ref outstanding);
            try { await Task.Delay(value == 0 ? 5 : 2000, ct); return value; }
            finally { Interlocked.Decrement(ref outstanding); }
        }
        await foreach (var item in OrderedWorkPipeline.Run(Enumerable.Range(0, 20), 4, 4, _ => 1, Prepare)) break;
        Assert.Equal(0, outstanding);
    }
}
