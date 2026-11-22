using WordZ.Workflows;

namespace WordZ.Workflows.Tests;

public sealed class LibraryOperationCoordinatorTests
{
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task ConcurrentMutationsAreRejectedAndGateIsReleasedAfterFailure()
    {
        var coordinator = new LibraryOperationCoordinator();
        var entered = Signal(); var release = Signal();
        var active = coordinator.RunOperationAsync("move", async _ => { entered.SetResult(); await release.Task; });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var busy = await Assert.ThrowsAsync<LibraryOperationException>(() => coordinator.RunOperationAsync("delete", _ => Task.CompletedTask));
        Assert.Equal(LibraryOperationFailure.Busy, busy.Failure);
        Assert.Equal("move", busy.OperationName);
        release.SetResult(); await active;
        await Assert.ThrowsAsync<IOException>(() => coordinator.RunOperationAsync("fail", _ => throw new IOException()));
        Assert.False(coordinator.IsBusy);
        await coordinator.RunOperationAsync("next", _ => Task.CompletedTask);
    }

    [Fact]
    public async Task AlreadyCancelledMutationNeverCallsActionOrRetainsGate()
    {
        var coordinator = new LibraryOperationCoordinator();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var called = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.RunOperationAsync("cancelled", _ =>
        {
            called = true;
            return Task.CompletedTask;
        }, cancellation.Token));
        Assert.False(called);
        Assert.False(coordinator.IsBusy);
        await coordinator.RunOperationAsync("next", _ => Task.CompletedTask);
    }

    [Fact]
    public async Task CancellationDuringImportStartSkipsWorkflowAndRunsFinalCallback()
    {
        var coordinator = new LibraryOperationCoordinator();
        var called = false; var finished = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.RunImportAsync("import", _ =>
        {
            called = true;
            return Task.CompletedTask;
        }, started: coordinator.CancelImport, finished: () => finished = true));
        Assert.False(called);
        Assert.True(finished);
        Assert.False(coordinator.ImportInProgress);
        Assert.False(coordinator.IsBusy);
    }

    [Fact]
    public async Task FailedCancellationCallbackDoesNotLeaveRestorationReserved()
    {
        var coordinator = new LibraryOperationCoordinator();
        var entered = Signal(); var release = Signal();
        var import = coordinator.RunImportAsync("import", async token =>
        {
            using var registration = token.Register(() => throw new IOException("fixture cancellation callback"));
            entered.SetResult();
            await release.Task;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<AggregateException>(() => coordinator.RunRestoreAsync("restore", _ => Task.CompletedTask));
        Assert.False(coordinator.RestorePending);
        release.SetResult(); await import;
        await coordinator.RunOperationAsync("next", _ => Task.CompletedTask);
    }

    [Fact]
    public async Task RestoreWaitsForCancelledImportContinuationsAndFinalCallback()
    {
        var coordinator = new LibraryOperationCoordinator();
        var entered = Signal(); var refreshing = Signal(); var finishRefresh = Signal();
        var finalCallbackCompleted = false; var restored = false;
        var import = coordinator.RunImportAsync("import", async token =>
        {
            entered.SetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { refreshing.SetResult(); await finishRefresh.Task; }
        }, finished: () => finalCallbackCompleted = true);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var completion = coordinator.ImportCompletion!;
        var restoration = coordinator.RunRestoreAsync("restore", _ =>
        {
            Assert.True(finalCallbackCompleted);
            Assert.True(completion.IsCompletedSuccessfully);
            Assert.False(coordinator.ImportInProgress);
            restored = true;
            coordinator.CompleteReplacement();
            return Task.CompletedTask;
        });
        await refreshing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(coordinator.RestorePending);
        Assert.False(completion.IsCompleted);
        Assert.False(restored);
        var pending = await Assert.ThrowsAsync<LibraryOperationException>(() => coordinator.RunOperationAsync("move", _ => Task.CompletedTask));
        Assert.Equal(LibraryOperationFailure.RestorePending, pending.Failure);
        finishRefresh.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => import);
        await restoration.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(restored);
        Assert.False(coordinator.RestorePending);
        Assert.False(coordinator.IsBusy);
        Assert.Equal(1, coordinator.Epoch);
    }

    [Fact]
    public async Task RestoreRejectsOtherMutationsAndExpiredPickerIds()
    {
        var coordinator = new LibraryOperationCoordinator();
        var epoch = coordinator.Epoch;
        var release = Signal();
        var mutation = coordinator.RunOperationAsync("backup", _ => release.Task);
        var busy = await Assert.ThrowsAsync<LibraryOperationException>(() => coordinator.RunRestoreAsync("restore", _ => Task.CompletedTask));
        Assert.Equal(LibraryOperationFailure.RestoreBusy, busy.Failure);
        release.SetResult(); await mutation;
        await coordinator.RunRestoreAsync("restore", _ => { coordinator.CompleteReplacement(); return Task.CompletedTask; });
        var stale = Assert.Throws<LibraryOperationException>(() => coordinator.CheckPickerEpoch(epoch));
        Assert.Equal(LibraryOperationFailure.PickerExpired, stale.Failure);
        coordinator.CheckPickerEpoch(coordinator.Epoch);
    }

    [Fact]
    public async Task ClosingCancelsImportAndBlocksRestorationAndNewWork()
    {
        var coordinator = new LibraryOperationCoordinator();
        var entered = Signal(); var cleanup = Signal(); var allowCleanup = Signal();
        var import = coordinator.RunImportAsync("import", async token =>
        {
            entered.SetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { cleanup.SetResult(); await allowCleanup.Task; }
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var restoreExecuted = false;
        var restoration = coordinator.RunRestoreAsync("restore", _ => { restoreExecuted = true; return Task.CompletedTask; });
        await cleanup.Task.WaitAsync(TimeSpan.FromSeconds(5));
        coordinator.Close();
        Assert.True(coordinator.IsClosed);
        Assert.False(coordinator.CanCancelImport);
        Assert.False(restoration.IsCompleted);
        allowCleanup.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => import);
        await restoration;
        Assert.False(restoreExecuted);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.RunOperationAsync("next", _ => Task.CompletedTask));
    }

    [Fact]
    public async Task FailedRestoreUnblocksLibraryAndDoesNotExpirePicker()
    {
        var coordinator = new LibraryOperationCoordinator();
        var epoch = coordinator.Epoch;
        await Assert.ThrowsAsync<IOException>(() => coordinator.RunRestoreAsync("restore", _ => throw new IOException()));
        Assert.False(coordinator.RestorePending);
        Assert.False(coordinator.IsBusy);
        Assert.Equal(epoch, coordinator.Epoch);
        await coordinator.RunOperationAsync("next", _ => Task.CompletedTask);
    }
}
