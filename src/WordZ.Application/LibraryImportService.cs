using WordZ.Core.IO;
using WordZ.Core.Storage;

namespace WordZ.Workflows;

public sealed record LibraryImportOptions(string? Root = null, long? DestinationFolderId = null,
    bool UpdateTrackedSource = false, int Concurrency = 1, long PrefetchBudget = 32L * 1024 * 1024);
public sealed record LibraryImportFailure(string Path, Exception Error, string Operation);
public sealed record LibraryImportResult(int Imported, int Skipped, IReadOnlyList<LibraryImportFailure> Failures);
public sealed record LibraryImportProgress(string Path, int Processed, int Total, bool Completed);

/// <summary>Bounded parallel extraction followed by ordered, single-writer folder/document persistence.</summary>
public sealed class LibraryImportService(CorpusRepository repository,
    Func<string, CancellationToken, Task<ImportedText>>? reader = null,
    Func<string, long, long>? memoryEstimate = null)
{
    public async Task<LibraryImportResult> ImportAsync(IEnumerable<string> paths, LibraryImportOptions options,
        CancellationToken cancellationToken = default,
        Func<LibraryImportProgress, CancellationToken, Task>? progress = null,
        Action<LibraryImportFailure>? failed = null)
    {
        var failures = new List<LibraryImportFailure>();
        var imported = 0; var skipped = 0; var processed = 0;
        var total = paths.TryGetNonEnumeratedCount(out var count) ? count : 0;
        var folderRows = await repository.ListFoldersAsync(cancellationToken);
        var folders = folderRows.GroupBy(folder => folder.ParentId ?? 0).ToDictionary(group => group.Key,
            group => group.ToDictionary(folder => folder.Name, folder => folder.Id, StringComparer.OrdinalIgnoreCase));
        var budget = Math.Max(1, options.PrefetchBudget);
        Func<string, CancellationToken, Task<ImportedText>> read = reader ?? ((path, token) => CorpusFileImporter.ReadAsync(path, token));
        Func<string, long, long> estimate = memoryEstimate ?? EstimateMemory;
        async Task<(ImportedText? Text, Exception? Error)> Prepare(string path, CancellationToken token)
        {
            try { return (await read(path, token).ConfigureAwait(false), null); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { return (null, ex); }
        }

        await foreach (var prepared in OrderedWorkPipeline.Run(paths, options.Concurrency, budget,
            path => estimate(path, budget), Prepare, cancellationToken))
        {
            var path = prepared.Input;
            cancellationToken.ThrowIfCancellationRequested();
            var operation = "import.prepare";
            try
            {
                if (progress is not null) await progress(new(path, processed, total, Completed: false), cancellationToken);
                var folderId = options.DestinationFolderId;
                if (options.Root is { } root)
                {
                    var relative = Path.GetRelativePath(root, Path.GetDirectoryName(path)!);
                    var rootName = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.IsNullOrEmpty(rootName)) rootName = Path.GetPathRoot(root)!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    var segments = new[] { rootName }.Concat(relative == "." ? [] : relative.Split(Path.DirectorySeparatorChar));
                    folderId = null;
                    foreach (var name in segments)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var parentKey = folderId ?? 0;
                        if (!folders.TryGetValue(parentKey, out var siblings)) folders[parentKey] = siblings = new(StringComparer.OrdinalIgnoreCase);
                        if (!siblings.TryGetValue(name, out var id))
                        {
                            var created = await repository.CreateFolderAsync(name, folderId, cancellationToken);
                            id = created.Id; siblings[name] = id;
                        }
                        folderId = id;
                    }
                }
                operation = "import.read";
                if (prepared.Result.Error is { } readError) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(readError).Throw();
                var text = prepared.Result.Text!;
                cancellationToken.ThrowIfCancellationRequested();
                operation = "import.persist";
                var result = await repository.ImportUniqueDocumentAsync(text.Name, text.Text, text.SourcePath,
                    folderId, options.UpdateTrackedSource, cancellationToken);
                if (result.Added || result.Updated) imported++; else skipped++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                var failure = new LibraryImportFailure(path, ex, operation);
                failures.Add(failure);
                failed?.Invoke(failure);
            }
            finally
            {
                processed++;
                if (progress is not null) await progress(new(path, processed, total, Completed: true), cancellationToken);
            }
        }
        return new(imported, skipped, failures);
    }

    private static long EstimateMemory(string path, long budget)
    {
        // Compressed formats may expand dramatically; only TXT extraction is prefetched in parallel.
        if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase)) return budget;
        try { return Math.Min(budget, Math.Max(1, new FileInfo(path).Length) * 6); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return budget; }
    }
}
