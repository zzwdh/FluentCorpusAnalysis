using WordZ.Workflows;

namespace WordZ.Workflows.Tests;

public sealed class StartupCoordinatorTests
{
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public async Task RetryFinishesEveryStepWithoutRepeatingCompletedSubscriptions(int failingStep)
    {
        var attempts = new int[6];
        var startup = new StartupCoordinator(Enumerable.Range(0, 6).Select(index =>
            (Func<CancellationToken, Task>)(_ =>
            {
                if (++attempts[index] == 1 && index == failingStep) throw new IOException("fixture startup failure");
                return Task.CompletedTask;
            })));
        await Assert.ThrowsAsync<IOException>(() => startup.RunAsync());
        Assert.Equal(failingStep, startup.CompletedSteps);
        Assert.False(startup.IsComplete);
        await startup.RunAsync();
        await startup.RunAsync();
        Assert.True(startup.IsComplete);
        for (var index = 0; index < attempts.Length; index++) Assert.Equal(index == failingStep ? 2 : 1, attempts[index]);
    }

    [Fact]
    public async Task ConcurrentStartupAndRetryShareTheSameActiveSequence()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var startup = new StartupCoordinator([async _ => { calls++; entered.SetResult(); await release.Task; }, _ => { calls++; return Task.CompletedTask; }]);
        var first = startup.RunAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = startup.RunAsync();
        Assert.False(second.IsCompleted);
        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, calls);
        Assert.True(startup.IsComplete);
    }

    [Fact]
    public async Task CancellationKeepsTheUnfinishedStepEligibleForRetry()
    {
        var attempts = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var startup = new StartupCoordinator([async token =>
        {
            if (++attempts == 1) { entered.SetResult(); await Task.Delay(Timeout.Infinite, token); }
        }]);
        using var cancellation = new CancellationTokenSource();
        var first = startup.RunAsync(cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(0, startup.CompletedSteps);
        await startup.RunAsync();
        Assert.True(startup.IsComplete);
        Assert.Equal(2, attempts);
    }
}
