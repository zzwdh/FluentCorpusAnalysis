using WordZ.Core.Storage;

namespace WordZ.Core.Tests;

public sealed class CorpusOrganizationTests
{
    [Fact]
    public async Task RenamedAndCopiedSourcesImportExactTextOnlyOnce()
    {
        await using var workspace = new Workspace();
        var repository = await workspace.CreateRepositoryAsync();
        var first = await repository.ImportUniqueDocumentAsync("first.txt", "A 中文 😀", "C:/first.txt");
        var copy = await repository.ImportUniqueDocumentAsync("renamed.txt", "A 中文 😀", "C:/other/renamed.txt");
        Assert.True(first.Added);
        Assert.False(copy.Added);
        Assert.False(copy.Updated);
        Assert.Equal(first.Document.Id, copy.Document.Id);
        Assert.Equal("first.txt", Assert.Single(await repository.ListDocumentsAsync()).Name);
        var different = await repository.ImportUniqueDocumentAsync("different.txt", "B 中文 😀");
        Assert.True(different.Added); // Same lengths do not imply equal content.
    }

    [Fact]
    public async Task SimultaneousDuplicateRequestsKeepOneRow()
    {
        await using var workspace = new Workspace();
        var repository = await workspace.CreateRepositoryAsync();
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(i => repository.ImportUniqueDocumentAsync($"copy-{i}.txt", "shared text")));
        Assert.Single(outcomes.Where(o => o.Added));
        Assert.Single(await repository.ListDocumentsAsync());
    }

    [Fact]
    public async Task WatchedSourceUpdatesWithoutLosingClassificationOrMembership()
    {
        await using var workspace = new Workspace();
        var repository = await workspace.CreateRepositoryAsync();
        var folder = await repository.CreateFolderAsync("classified");
        var set = await repository.CreateSetAsync("collection");
        var original = await repository.ImportUniqueDocumentAsync("source.txt", "old text", "C:/Source.txt", folder.Id);
        await repository.SetDocumentMembershipAsync(original.Document.Id, set.Id, true);
        var unchanged = await repository.ImportUniqueDocumentAsync("source.txt", "old text", "c:/source.TXT", updateTrackedSource: true);
        Assert.False(unchanged.Added);
        Assert.False(unchanged.Updated);
        var updated = await repository.ImportUniqueDocumentAsync("source.txt", "new text with more words", "c:/source.TXT", updateTrackedSource: true);
        Assert.True(updated.Updated);
        Assert.False(updated.Added);
        Assert.Equal(original.Document.Id, updated.Document.Id);
        Assert.Equal(folder.Id, updated.Document.FolderId);
        Assert.Equal("new text with more words", (await repository.LoadDocumentAsync(updated.Document.Id))!.Text);
        Assert.Equal(set.Id, Assert.Single(await repository.ListSetMembershipAsync(updated.Document.Id)));
        Assert.Equal(original.Document.ImportedAt, updated.Document.ImportedAt);
    }

    [Fact]
    public async Task NewImportDoesNotResurrectDeletedText()
    {
        await using var workspace = new Workspace();
        var repository = await workspace.CreateRepositoryAsync();
        var original = await repository.ImportUniqueDocumentAsync("old.txt", "text");
        await repository.DeleteDocumentAsync(original.Document.Id);
        var imported = await repository.ImportUniqueDocumentAsync("new.txt", "text");
        Assert.True(imported.Added);
        Assert.NotEqual(original.Document.Id, imported.Document.Id);
        Assert.Single(await repository.ListDeletedDocumentsAsync());
        Assert.Single(await repository.ListDocumentsAsync());
    }

    [Fact]
    public async Task SummaryAndOptimizationPreserveLibraryAndRecycleBin()
    {
        await using var workspace = new Workspace();
        var repository = await workspace.CreateRepositoryAsync();
        await repository.ImportUniqueDocumentAsync("first.txt", "中文A");
        var deleted = await repository.ImportUniqueDocumentAsync("deleted.txt", "deleted");
        await repository.DeleteDocumentAsync(deleted.Document.Id);
        await repository.CreateFolderAsync("folder");
        await repository.CreateSetAsync("set");
        await repository.OptimizeAsync();
        var summary = await repository.GetLibrarySummaryAsync();
        Assert.Equal(1, summary.Documents);
        Assert.Equal(1, summary.DeletedDocuments);
        Assert.Equal(3, summary.Characters);
        Assert.Equal(7, summary.Utf8Bytes);
        Assert.Equal(1, summary.Folders);
        Assert.Equal(1, summary.Sets);
        await repository.InitializeAsync();
        Assert.Equal(summary, await repository.GetLibrarySummaryAsync());
    }

    [Fact]
    public async Task CancelledUniqueImportLeavesNoNewRow()
    {
        await using var workspace = new Workspace();
        var repository = await workspace.CreateRepositoryAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.ImportUniqueDocumentAsync(
            "cancelled.txt", "text", cancellationToken: cancellation.Token));
        Assert.Empty(await repository.ListDocumentsAsync());
    }

    private sealed class Workspace : IAsyncDisposable
    {
        private readonly string _parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "WordZ.Core.Tests", "Organization"));
        private readonly string _root;
        public Workspace()
        {
            _root = Path.Combine(_parent, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }
        public async Task<CorpusRepository> CreateRepositoryAsync()
        {
            var repository = new CorpusRepository(Path.Combine(_root, "library.db"));
            await repository.InitializeAsync();
            return repository;
        }
        public ValueTask DisposeAsync()
        {
            var target = Path.GetFullPath(_root);
            if (!target.StartsWith(_parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(Path.GetFileName(target), "N", out _))
                throw new InvalidOperationException("Refusing to clean outside the test workspace.");
            if (Directory.Exists(target)) Directory.Delete(target, true);
            return ValueTask.CompletedTask;
        }
    }
}
