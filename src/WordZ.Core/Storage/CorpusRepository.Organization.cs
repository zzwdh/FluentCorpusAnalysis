using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using WordZ.Core.IO;

namespace WordZ.Core.Storage;

public sealed record CorpusImportResult(CorpusDocumentInfo Document, bool Added, bool Updated = false);
public sealed record CorpusLibrarySummary(long Documents, long DeletedDocuments, long Characters,
    long Utf8Bytes, long Folders, long Sets);

public sealed partial class CorpusRepository
{
    /// <summary>Imports exact text once, independent of the source's filename or path.
    /// A tracked source can instead update its existing row, preserving its memberships.</summary>
    public Task<CorpusImportResult> ImportUniqueDocumentAsync(string name, string text, string? sourcePath = null,
        long? folderId = null, bool updateTrackedSource = false, CancellationToken cancellationToken = default)
        => ImportUniqueCore(name, text, sourcePath, folderId, updateTrackedSource, null, cancellationToken);

    public Task<CorpusImportResult> ImportUniqueDocumentAsync(ImportedText imported, long? folderId = null,
        bool updateTrackedSource = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(imported);
        var facts = imported.Facts;
        return ImportUniqueCore(imported.Name, imported.Text, imported.SourcePath, folderId, updateTrackedSource,
            ReferenceEquals(facts?.Source, imported.Text) ? facts : null, cancellationToken);
    }

    private Task<CorpusImportResult> ImportUniqueCore(string name, string text, string? sourcePath, long? folderId,
        bool updateTrackedSource, ImportFacts? facts, CancellationToken cancellationToken)
    {
        name = ValidName(name);
        ArgumentNullException.ThrowIfNull(text);
        if (folderId == 0) folderId = null;
        var bytes = facts?.Bytes ?? Encoding.UTF8.GetByteCount(text);
        return WithConnectionAsync(connection =>
        {
            using var transaction = connection.BeginTransaction();
            if (facts is not null && !_importFingerprintSchemaReady) CreateImportFingerprintSchema(connection, transaction);
            CorpusDocumentInfo? tracked = null;
            if (updateTrackedSource && !string.IsNullOrEmpty(sourcePath))
            {
                using var source = connection.CreateCommand();
                source.Transaction = transaction;
                source.CommandText = """
                    SELECT id,name,source_path,folder_id,character_count,utf8_byte_count,imported_at,deleted_at
                    FROM documents WHERE deleted_at IS NULL AND source_path=$source COLLATE NOCASE ORDER BY id LIMIT 1;
                    """;
                source.Parameters.AddWithValue("$source", sourcePath);
                tracked = ReadInfos(source, cancellationToken).FirstOrDefault();
            }
            using var find = connection.CreateCommand();
            find.Transaction = transaction;
            find.CommandText = """
                SELECT id,name,source_path,folder_id,character_count,utf8_byte_count,imported_at,deleted_at
                FROM documents WHERE deleted_at IS NULL AND character_count=$characters
                  AND utf8_byte_count=$bytes AND text=$text ORDER BY id LIMIT 1;
                """;
            find.Parameters.AddWithValue("$characters", text.Length);
            find.Parameters.AddWithValue("$bytes", bytes);
            CorpusDocumentInfo? existing = null;
            if (facts is null || HasFingerprintCandidate(connection, transaction, text.Length, bytes, facts.Fingerprint))
            {
                find.Parameters.AddWithValue("$text", text);
                existing = ReadInfos(find, cancellationToken).FirstOrDefault();
            }
            if (existing is not null && (tracked is null || tracked.Id == existing.Id))
            {
                // Exact body equality decides duplicate identity even on a hash collision.
                if (facts is not null) RememberFingerprint(connection, transaction, existing.Id, facts.Fingerprint);
                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit();
                if (facts is not null) _importFingerprintSchemaReady = true;
                return new CorpusImportResult(existing, false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var time = DateTimeOffset.UtcNow;
            using var write = connection.CreateCommand();
            write.Transaction = transaction;
            write.CommandText = tracked is null ? """
                INSERT INTO documents(name,text,source_path,folder_id,character_count,utf8_byte_count,imported_at)
                VALUES($name,$text,$source,$folder,$characters,$bytes,$time); SELECT last_insert_rowid();
                """ : """
                UPDATE documents SET name=$name,text=$text,character_count=$characters,utf8_byte_count=$bytes
                WHERE id=$id; SELECT $id;
                """;
            write.Parameters.AddWithValue("$name", name);
            write.Parameters.AddWithValue("$text", text);
            write.Parameters.AddWithValue("$source", (object?)sourcePath ?? DBNull.Value);
            write.Parameters.AddWithValue("$folder", (object?)folderId ?? DBNull.Value);
            write.Parameters.AddWithValue("$characters", text.Length);
            write.Parameters.AddWithValue("$bytes", bytes);
            write.Parameters.AddWithValue("$time", FormatDate(time));
            if (tracked is not null) write.Parameters.AddWithValue("$id", tracked.Id);
            var id = Convert.ToInt64(write.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (facts is not null) RememberFingerprint(connection, transaction, id, facts.Fingerprint);
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            if (facts is not null) _importFingerprintSchemaReady = true;
            return new CorpusImportResult(new CorpusDocumentInfo(id, name, sourcePath,
                tracked is null ? folderId : tracked.FolderId, text.Length, bytes, tracked?.ImportedAt ?? time), tracked is null, tracked is not null);
        }, cancellationToken);
    }

    private static void CreateImportFingerprintSchema(SqliteConnection connection, SqliteTransaction transaction)
        => Execute(connection, """
            CREATE TABLE IF NOT EXISTS import_fingerprints(document_id INTEGER PRIMARY KEY REFERENCES documents(id) ON DELETE CASCADE, fingerprint INTEGER NOT NULL);
            CREATE TRIGGER IF NOT EXISTS invalidate_import_fingerprint AFTER UPDATE OF text ON documents
                BEGIN DELETE FROM import_fingerprints WHERE document_id=NEW.id; END;
            """, transaction);

    private static bool HasFingerprintCandidate(SqliteConnection connection, SqliteTransaction transaction, int characters, long bytes, long fingerprint)
    {
        using var probe = connection.CreateCommand();
        probe.Transaction = transaction;
        probe.CommandText = """
            SELECT 1 FROM documents d LEFT JOIN import_fingerprints f ON f.document_id=d.id
            WHERE d.deleted_at IS NULL AND d.character_count=$characters AND d.utf8_byte_count=$bytes
                AND (f.fingerprint IS NULL OR f.fingerprint=$signature) LIMIT 1
            """;
        probe.Parameters.AddWithValue("$characters", characters);
        probe.Parameters.AddWithValue("$bytes", bytes);
        probe.Parameters.AddWithValue("$signature", fingerprint);
        return probe.ExecuteScalar() is not null;
    }

    private static void RememberFingerprint(SqliteConnection connection, SqliteTransaction transaction, long id, long fingerprint)
    {
        using var save = connection.CreateCommand();
        save.Transaction = transaction;
        save.CommandText = "INSERT OR IGNORE INTO import_fingerprints(document_id,fingerprint) VALUES($id,$signature)";
        save.Parameters.AddWithValue("$id", id);
        save.Parameters.AddWithValue("$signature", fingerprint);
        save.ExecuteNonQuery();
    }

    public Task<CorpusLibrarySummary> GetLibrarySummaryAsync(CancellationToken cancellationToken = default) =>
        WithConnectionAsync(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT (SELECT count(*) FROM documents WHERE deleted_at IS NULL),
                    (SELECT count(*) FROM documents WHERE deleted_at IS NOT NULL),
                    (SELECT coalesce(sum(character_count),0) FROM documents WHERE deleted_at IS NULL),
                    (SELECT coalesce(sum(utf8_byte_count),0) FROM documents WHERE deleted_at IS NULL),
                    (SELECT count(*) FROM folders),(SELECT count(*) FROM corpus_sets);
                """;
            using var reader = command.ExecuteReader();
            reader.Read();
            return new CorpusLibrarySummary(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2),
                reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5));
        }, cancellationToken);

    /// <summary>Verifies the live library and updates planner statistics without deleting records.</summary>
    public Task OptimizeAsync(CancellationToken cancellationToken = default) => WithConnectionAsync(connection =>
    {
        ValidateDatabase(connection);
        cancellationToken.ThrowIfCancellationRequested();
        Execute(connection, "PRAGMA optimize; PRAGMA wal_checkpoint(PASSIVE);");
        return true;
    }, cancellationToken);
}
