using System.Text.Json;
using Microsoft.Data.Sqlite;
using WordZ.Core.Storage;

namespace WordZ.Core.Tests;

public sealed class MetadataSubcorpusTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "wordz-metadata-count-" + Guid.NewGuid().ToString("N"));
    public MetadataSubcorpusTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public async Task SqlCountsMatchDocumentQueriesForAllOperatorsAndLiveLibraryChanges()
    {
        var repository = new CorpusRepository(Path.Combine(_directory, "library.db"));
        await repository.InitializeAsync();
        var a = await repository.ImportDocumentAsync("a", "alpha");
        var b = await repository.ImportDocumentAsync("b", "beta");
        var c = await repository.ImportDocumentAsync("c", "gamma");
        await repository.ImportDocumentAsync("d", "delta");
        var deleted = await repository.ImportDocumentAsync("deleted", "epsilon");
        await repository.SetDocumentMetadataAsync([a.Id, deleted.Id], new Dictionary<string, string?> { ["author"] = "Alpha", ["year"] = "2026", ["genre"] = "news" });
        await repository.SetDocumentMetadataAsync([b.Id], new Dictionary<string, string?> { ["author"] = "Beta", ["year"] = "2019", ["genre"] = "book" });
        await repository.SetDocumentMetadataAsync([c.Id], new Dictionary<string, string?> { ["author"] = "alphabet", ["year"] = "unknown" });
        await repository.DeleteDocumentAsync(deleted.Id);
        (CorpusMetadataFilter Filter, long Count)[] cases =
        [
            (new([]), 4),
            (new([new("author", MetadataOperator.Equals, "alpha")]), 1),
            (new([new("author", MetadataOperator.NotEquals, "alpha")]), 3),
            (new([new("author", MetadataOperator.Contains, "alp")]), 2),
            (new([new("author", MetadataOperator.StartsWith, "Al")]), 2),
            (new([new("year", MetadataOperator.GreaterOrEqual, "2020")]), 1),
            (new([new("year", MetadataOperator.LessOrEqual, "2020")]), 1),
            (new([new("genre", MetadataOperator.Exists)]), 2),
            (new([new("genre", MetadataOperator.Missing)]), 2),
            (new([new("author", MetadataOperator.Contains, "alp"), new("genre", MetadataOperator.Missing)]), 1),
            (new([new("genre", MetadataOperator.Equals, "book"), new("author", MetadataOperator.Missing)], MatchAll: false), 2)
        ];
        for (var index = 0; index < cases.Length; index++)
        {
            var (filter, expected) = cases[index];
            Assert.Equal(expected, (await repository.QueryDocumentsAsync(filter)).Count);
            var saved = await repository.SaveMetadataSubcorpusAsync("filter" + index, filter);
            Assert.Equal(expected, saved.DocumentCount);
            Assert.Equal(expected, (await repository.LoadMetadataSubcorpusAsync(saved.Id))!.DocumentCount);
        }
        var listed = await repository.ListMetadataSubcorporaAsync();
        foreach (var subcorpus in listed)
            Assert.Equal((await repository.QueryDocumentsAsync(subcorpus.Filter)).Count, subcorpus.DocumentCount);
        await repository.RestoreDocumentAsync(deleted.Id);
        await repository.SetDocumentMetadataAsync([c.Id], new Dictionary<string, string?> { ["genre"] = "news", ["year"] = "2030" });
        foreach (var subcorpus in await repository.ListMetadataSubcorporaAsync())
            Assert.Equal((await repository.QueryDocumentsAsync(subcorpus.Filter)).Count, subcorpus.DocumentCount);
    }

    [Fact]
    public async Task LoadingOneSubcorpusDoesNotDeserializeOrCountUnrelatedSubcorpora()
    {
        var repository = new CorpusRepository(Path.Combine(_directory, "library.db"));
        await repository.InitializeAsync();
        await repository.ImportDocumentAsync("document", "corpus text");
        var saved = await repository.SaveMetadataSubcorpusAsync("valid", new([]));
        using (var connection = new SqliteConnection($"Data Source={repository.DatabasePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO metadata_subcorpora(name,filter_json) VALUES('unrelated damaged filter','{');";
            command.ExecuteNonQuery();
        }
        Assert.Equal(1, (await repository.LoadMetadataSubcorpusAsync(saved.Id))!.DocumentCount);
        Assert.Null(await repository.LoadMetadataSubcorpusAsync(long.MaxValue));
        await Assert.ThrowsAsync<JsonException>(() => repository.ListMetadataSubcorporaAsync());
    }

    [Fact]
    public async Task PrecancelledSubcorpusCountsDoNotRun()
    {
        var repository = new CorpusRepository(Path.Combine(_directory, "library.db"));
        await repository.InitializeAsync();
        var saved = await repository.SaveMetadataSubcorpusAsync("all", new([]));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.ListMetadataSubcorporaAsync(cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.LoadMetadataSubcorpusAsync(saved.Id, cancellation.Token));
    }

    public void Dispose() { try { Directory.Delete(_directory, true); } catch (IOException) { } }
}
