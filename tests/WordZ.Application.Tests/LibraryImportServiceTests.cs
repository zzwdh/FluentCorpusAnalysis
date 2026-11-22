using WordZ.Workflows;
using WordZ.Core.IO;
using WordZ.Core.Storage;

namespace WordZ.Workflows.Tests;

public sealed class LibraryImportServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "wordz-library-service-" + Guid.NewGuid().ToString("N"));
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private async Task<CorpusRepository> RepositoryAsync()
    {
        var repository = new CorpusRepository(Path.Combine(_directory, "library.db"));
        await repository.InitializeAsync();
        return repository;
    }

    [Fact]
    public async Task PrefetchCanFinishOutOfOrderWhilePersistenceAndFolderMappingStayOrdered()
    {
        var repository = await RepositoryAsync();
        var root = Path.Combine(_directory, "texts");
        var paths = new[] { Path.Combine(root, "news", "first.txt"), Path.Combine(root, "news", "second.txt") };
        var secondReady = Signal();
        var service = new LibraryImportService(repository, async (path, token) =>
        {
            if (path == paths[0]) await secondReady.Task.WaitAsync(token);
            else secondReady.SetResult();
            return new(Path.GetFileName(path), path, path, "utf-8");
        }, (_, _) => 1);
        var completed = new List<string>();
        var result = await service.ImportAsync(paths, new(root, Concurrency: 2), progress: (progress, _) =>
        {
            if (progress.Completed) completed.Add(progress.Path);
            return Task.CompletedTask;
        }).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, result.Imported);
        Assert.Empty(result.Failures);
        Assert.Equal(paths, completed);
        var documents = (await repository.ListDocumentsAsync()).OrderBy(document => document.Id).ToArray();
        Assert.Equal(new[] { "first.txt", "second.txt" }, documents.Select(document => document.Name));
        var folders = await repository.ListFoldersAsync();
        var rootFolder = Assert.Single(folders, folder => folder.ParentId is null);
        Assert.Equal("texts", rootFolder.Name);
        var news = Assert.Single(folders, folder => folder.ParentId == rootFolder.Id);
        Assert.Equal("news", news.Name);
        Assert.All(documents, document => Assert.Equal(news.Id, document.FolderId));
    }

    [Fact]
    public async Task CancellationWaitsForPrefetchedReadersToFinishCleanup()
    {
        var repository = await RepositoryAsync();
        var readerEntered = Signal(); var readerCleaning = Signal(); var allowCleanup = Signal();
        using var cancellation = new CancellationTokenSource();
        var service = new LibraryImportService(repository, async (path, token) =>
        {
            readerEntered.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { readerCleaning.TrySetResult(); await allowCleanup.Task; }
            return new(Path.GetFileName(path), path, path, "utf-8");
        }, (_, _) => 1);
        var import = service.ImportAsync(new[] { Path.Combine(_directory, "one.txt"), Path.Combine(_directory, "two.txt") },
            new(Concurrency: 2), cancellation.Token);
        await readerEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await readerCleaning.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(import.IsCompleted);
        allowCleanup.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => import);
        Assert.Empty(await repository.ListDocumentsAsync());
    }

    [Fact]
    public async Task ReadFailuresAreReportedAndDuplicateContentIsSkipped()
    {
        var repository = await RepositoryAsync();
        var paths = new[] { "first.txt", "bad.txt", "duplicate.txt" }.Select(name => Path.Combine(_directory, name)).ToArray();
        var expected = new IOException("Cannot read fixture");
        var service = new LibraryImportService(repository, (path, _) => path == paths[1]
            ? Task.FromException<ImportedText>(expected)
            : Task.FromResult(new ImportedText(Path.GetFileName(path), "same content", path, "utf-8")), (_, _) => 1);
        var failures = new List<LibraryImportFailure>();
        var result = await service.ImportAsync(paths, new(Concurrency: 3), failed: failures.Add);
        Assert.Equal(1, result.Imported);
        Assert.Equal(1, result.Skipped);
        var failure = Assert.Single(result.Failures);
        Assert.Same(expected, failure.Error);
        Assert.Equal("import.read", failure.Operation);
        Assert.Equal(paths[1], failure.Path);
        Assert.Same(failure, Assert.Single(failures));
        Assert.Single(await repository.ListDocumentsAsync());
    }

    [Fact]
    public async Task CancellingAfterAWriteKeepsCompletedDocumentAndPreventsLaterWrites()
    {
        var repository = await RepositoryAsync();
        var paths = new[] { "one.txt", "two.txt", "three.txt" }.Select(name => Path.Combine(_directory, name)).ToArray();
        foreach (var path in paths) await File.WriteAllTextAsync(path, Path.GetFileName(path) + " corpus text");
        using var cancellation = new CancellationTokenSource();
        var service = new LibraryImportService(repository);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ImportAsync(paths,
            new(Concurrency: 3), cancellation.Token, progress: (progress, _) =>
            {
                if (progress.Completed && progress.Processed == 1) cancellation.Cancel();
                return Task.CompletedTask;
            }));
        Assert.Equal("one.txt", Assert.Single(await repository.ListDocumentsAsync()).Name);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
