using WordZ.Core.Storage;
using WordZ.Workflows;

namespace WordZ.Workflows.Tests;

public sealed class LibraryPreparedWriteTests
{
    [Fact]
    public async Task PausedMetadataReadCannotWriteToRestoredDocumentsWithReusedIds()
    {
        using var data = new TestDirectory();
        var live = new CorpusRepository(Path.Combine(data.Path, "live.db"));
        var backup = new CorpusRepository(Path.Combine(data.Path, "backup.db"));
        await live.InitializeAsync(); await backup.InitializeAsync();
        var original = await live.ImportDocumentAsync("old.txt", "old corpus");
        var replacement = await backup.ImportDocumentAsync("replacement.txt", "replacement corpus");
        Assert.Equal(original.Id, replacement.Id);
        var coordinator = new LibraryOperationCoordinator();
        var epoch = coordinator.Epoch;
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishRead = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task ImportAfterReading()
        {
            reading.SetResult();
            var csv = await finishRead.Task;
            await coordinator.RunOperationAsync("metadata", async token => { await live.ImportMetadataCsvAsync(csv, token); }, expectedEpoch: epoch);
        }
        var import = ImportAfterReading();
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await coordinator.RunRestoreAsync("restore", async token =>
        {
            await live.RestoreAsync(backup.DatabasePath, token);
            coordinator.CompleteReplacement();
        });
        finishRead.SetResult($"DocumentId,Field,Value\n{original.Id},author,old author");
        var stale = await Assert.ThrowsAsync<LibraryOperationException>(() => import);
        Assert.Equal(LibraryOperationFailure.PickerExpired, stale.Failure);
        Assert.Equal("replacement.txt", (await live.LoadDocumentAsync(replacement.Id))!.Name);
        Assert.Empty(await live.GetDocumentMetadataAsync(replacement.Id));
        await coordinator.RunOperationAsync("fresh metadata", async token =>
        {
            await live.SetDocumentMetadataAsync([replacement.Id], new Dictionary<string, string?> { ["author"] = "new author" }, token);
        }, expectedEpoch: coordinator.Epoch);
        Assert.Equal("new author", (await live.GetDocumentMetadataAsync(replacement.Id))["author"]);
    }

    [Fact]
    public async Task ClosingAfterPreparationRejectsTheCommitAndReleasesTheGate()
    {
        var coordinator = new LibraryOperationCoordinator();
        var epoch = coordinator.Epoch;
        coordinator.Close();
        var called = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.RunOperationAsync("metadata", _ =>
        {
            called = true; return Task.CompletedTask;
        }, expectedEpoch: epoch));
        Assert.False(called);
        Assert.False(coordinator.IsBusy);
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wordz-prepared-write-" + Guid.NewGuid().ToString("N"));
        public TestDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
