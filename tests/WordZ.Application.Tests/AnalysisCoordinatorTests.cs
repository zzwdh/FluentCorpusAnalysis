using WordZ.Workflows;

namespace WordZ.Workflows.Tests;

public sealed class AnalysisCoordinatorTests
{
    [Fact]
    public async Task ReplacementCancelsPreviousAndWaitsForItsEngineCleanup()
    {
        var coordinator = new AnalysisCoordinator();
        using var first = coordinator.Begin();
        await first.EnterAsync();
        using var next = coordinator.Begin();
        Assert.True(first.IsCancellationRequested);
        Assert.False(first.IsCurrent);
        Assert.True(next.IsCurrent);
        var waiting = next.EnterAsync();
        Assert.False(waiting.IsCompleted);
        first.Dispose();
        first.Dispose();
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(next, coordinator.Current);
        next.Dispose();
        Assert.Null(coordinator.Current);
        using var after = await coordinator.EnterExclusiveAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CancellingAQueuedOperationDoesNotReleaseSomeoneElsesLease()
    {
        var coordinator = new AnalysisCoordinator();
        using var holder = await coordinator.EnterExclusiveAsync();
        using var operation = coordinator.Begin();
        var waiting = operation.EnterAsync();
        operation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        operation.Dispose();
        using var cancellation = new CancellationTokenSource();
        var other = coordinator.EnterExclusiveAsync(cancellation.Token);
        Assert.False(other.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => other);
    }

    [Fact]
    public void NavigationInvalidatesAnOperationButAnOlderCompletionCannotClearTheNextOne()
    {
        var coordinator = new AnalysisCoordinator();
        using var first = coordinator.Begin();
        coordinator.Invalidate();
        Assert.False(first.IsCurrent);
        Assert.True(first.IsCancellationRequested);
        using var second = coordinator.Begin();
        first.Dispose();
        Assert.Same(second, coordinator.Current);
        Assert.True(second.IsCurrent);
        Assert.True(second.Generation > first.Generation);
    }

    [Fact]
    public async Task FailureReleasesEngineAndCancellationRemainsSafeAfterCleanup()
    {
        var coordinator = new AnalysisCoordinator();
        var failed = coordinator.Begin();
        await Assert.ThrowsAsync<IOException>(async () =>
        {
            using (failed)
            {
                await failed.EnterAsync();
                throw new IOException("synthetic computation failure");
            }
        });
        failed.Cancel();
        using var next = coordinator.Begin();
        await next.EnterAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task DisposingAQueuedOperationCancelsItsWaitWithoutTakingTheEngine()
    {
        var coordinator = new AnalysisCoordinator();
        using var holder = await coordinator.EnterExclusiveAsync();
        var operation = coordinator.Begin();
        var waiting = operation.EnterAsync();
        operation.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(coordinator.Current);
    }
}
