using WordZ.Workflows;

namespace WordZ.Workflows.Tests;

public sealed class RecentTaskMapTests
{
    [Fact]
    public void RepeatedEvictionKeepsTheNewestTaskAndItsExactParameters()
    {
        var tasks = new RecentTaskMap<string>();
        for (var index = 0; index < 100; index++)
        {
            tasks[$"task-{index}"] = $"query-{index}";
            while (tasks.Count > 32) tasks.Remove(tasks.Keys.First());
            Assert.Equal($"query-{index}", tasks[$"task-{index}"]);
        }
        Assert.Equal(Enumerable.Range(68, 32).Select(index => $"task-{index}"), tasks.Keys);
        var restored = tasks.ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.Equal("query-99", restored["task-99"]);
    }

    [Fact]
    public void RefreshingATaskMakesItsSnapshotRecentAndDoesNotDuplicateKeys()
    {
        var tasks = new RecentTaskMap<string> { ["a"] = "first", ["b"] = "second", ["c"] = "third" };
        tasks["a"] = "recalculated";
        Assert.Equal(new[] { "b", "c", "a" }, tasks.Keys);
        var retained = tasks.Keys.Reverse().Take(2).ToArray();
        foreach (var key in tasks.Keys.Except(retained).ToArray()) tasks.Remove(key);
        Assert.Equal(new[] { "third", "recalculated" }, tasks.Values);
        Assert.Equal(2, tasks.Count);
        tasks.Clear();
        Assert.Empty(tasks);
        tasks["new"] = "after reload";
        Assert.Equal("after reload", Assert.Single(tasks).Value);
    }
}
