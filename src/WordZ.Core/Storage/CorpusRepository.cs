using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace WordZ.Core.Storage;

/// <summary>
/// A single-library SQLite owner. Connections are unpooled so an app shutdown has no
/// hidden open handles. All operations run on a worker thread, because SQLite's ADO.NET
/// asynchronous methods do not provide asynchronous disk I/O.
/// </summary>
public sealed partial class CorpusRepository
{
    private const int SchemaVersion = 2;
    private const int ApplicationId = 0x575A3031;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string DatabasePath { get; }

    public CorpusRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default) => WithConnectionAsync(connection =>
    {
        var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
        var appId = Convert.ToInt32(Scalar(connection, "PRAGMA application_id;"), CultureInfo.InvariantCulture);
        if (version > SchemaVersion)
            throw new InvalidDataException(global::WordZ.Core.CoreText.Text("语料库由较新版本创建，请使用较新版本的 FluentCorpusAnalysis 打开。", "The corpus library was created by a newer version. Open it with a newer version of FluentCorpusAnalysis."));
        if (appId != 0 && appId != ApplicationId || version != 0 && appId != ApplicationId)
            throw new InvalidDataException(global::WordZ.Core.CoreText.Text("所选数据库不是 FluentCorpusAnalysis 语料库。", "The selected database is not a FluentCorpusAnalysis corpus library."));
        if (version == 0 && Convert.ToInt64(Scalar(connection,
                "SELECT count(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%';"),
                CultureInfo.InvariantCulture) != 0)
            throw new InvalidDataException(global::WordZ.Core.CoreText.Text("数据库没有可识别的 FluentCorpusAnalysis 版本标记，已保留原文件。", "The database has no recognized FluentCorpusAnalysis version marker. The original file was kept."));

        Execute(connection, "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;");
        using var transaction = connection.BeginTransaction();
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS folders(
                id INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                parent_id INTEGER NULL REFERENCES folders(id) ON DELETE RESTRICT);
            CREATE UNIQUE INDEX IF NOT EXISTS folders_unique_name
                ON folders(ifnull(parent_id,0), name COLLATE NOCASE);
            CREATE TABLE IF NOT EXISTS documents(
                id INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                text TEXT NOT NULL,
                source_path TEXT NULL,
                folder_id INTEGER NULL REFERENCES folders(id) ON DELETE SET NULL,
                character_count INTEGER NOT NULL CHECK(character_count >= 0),
                utf8_byte_count INTEGER NOT NULL CHECK(utf8_byte_count >= 0),
                imported_at TEXT NOT NULL,
                deleted_at TEXT NULL);
            CREATE INDEX IF NOT EXISTS documents_folder ON documents(folder_id, deleted_at);
            CREATE INDEX IF NOT EXISTS documents_active_size ON documents(character_count,utf8_byte_count)
                WHERE deleted_at IS NULL;
            CREATE INDEX IF NOT EXISTS documents_active_source ON documents(source_path COLLATE NOCASE)
                WHERE deleted_at IS NULL;
            CREATE TABLE IF NOT EXISTS corpus_sets(
                id INTEGER PRIMARY KEY,
                name TEXT NOT NULL COLLATE NOCASE UNIQUE);
            CREATE TABLE IF NOT EXISTS set_documents(
                set_id INTEGER NOT NULL REFERENCES corpus_sets(id) ON DELETE CASCADE,
                document_id INTEGER NOT NULL REFERENCES documents(id) ON DELETE CASCADE,
                PRIMARY KEY(set_id, document_id));
            CREATE INDEX IF NOT EXISTS memberships_document ON set_documents(document_id);
            """, transaction);
        CreateResearchSchema(connection, transaction);
        Execute(connection, $"PRAGMA application_id={ApplicationId}; PRAGMA user_version={SchemaVersion};", transaction);
        transaction.Commit();
        return true;
    }, cancellationToken);

    /// <param name="folderId">null selects all folders; 0 selects unfiled documents.</param>
    public Task<IReadOnlyList<CorpusDocumentInfo>> ListDocumentsAsync(
        long? folderId = null, long? setId = null, CancellationToken cancellationToken = default) =>
        WithConnectionAsync<IReadOnlyList<CorpusDocumentInfo>>(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT d.id,d.name,d.source_path,d.folder_id,d.character_count,d.utf8_byte_count,d.imported_at,d.deleted_at
                FROM documents d WHERE d.deleted_at IS NULL
                """;
            if (folderId.HasValue)
            {
                command.CommandText += folderId.Value == 0 ? " AND d.folder_id IS NULL" : " AND d.folder_id=$folder";
                if (folderId.Value != 0) command.Parameters.AddWithValue("$folder", folderId.Value);
            }
            if (setId.HasValue)
            {
                command.CommandText += " AND EXISTS(SELECT 1 FROM set_documents m WHERE m.document_id=d.id AND m.set_id=$set)";
                command.Parameters.AddWithValue("$set", setId.Value);
            }
            command.CommandText += " ORDER BY d.name COLLATE NOCASE,d.id;";
            return ReadInfos(command, cancellationToken);
        }, cancellationToken);

    public Task<IReadOnlyList<CorpusDocumentInfo>> ListDeletedDocumentsAsync(CancellationToken cancellationToken = default) =>
        WithConnectionAsync<IReadOnlyList<CorpusDocumentInfo>>(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT id,name,source_path,folder_id,character_count,utf8_byte_count,imported_at,deleted_at
                FROM documents WHERE deleted_at IS NOT NULL ORDER BY deleted_at DESC,id;
                """;
            return ReadInfos(command, cancellationToken);
        }, cancellationToken);

    public Task<CorpusDocument?> LoadDocumentAsync(long id, CancellationToken cancellationToken = default) =>
        WithConnectionAsync(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT id,name,text,source_path,folder_id,imported_at,deleted_at FROM documents WHERE id=$id;";
            command.Parameters.AddWithValue("$id", id);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            cancellationToken.ThrowIfCancellationRequested();
            return new CorpusDocument(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                NullableString(reader, 3), NullableInt64(reader, 4), ParseDate(reader.GetString(5)),
                reader.IsDBNull(6) ? null : ParseDate(reader.GetString(6)));
        }, cancellationToken);

    /// <summary>Loads one consistent snapshot using one connection. Duplicate IDs retain their first position; missing IDs are skipped.</summary>
    public Task<IReadOnlyList<CorpusDocument>> LoadDocumentsAsync(IReadOnlyList<long> documentIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(documentIds);
        var ids = documentIds.Distinct().ToArray();
        return WithConnectionAsync<IReadOnlyList<CorpusDocument>>(connection =>
        {
            using var transaction = connection.BeginTransaction(deferred: true);
            var found = new Dictionary<long, CorpusDocument>();
            foreach (var batch in ids.Chunk(400))
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var command = connection.CreateCommand(); command.Transaction = transaction;
                var names = batch.Select((_, index) => "$id" + index).ToArray();
                command.CommandText = "SELECT id,name,text,source_path,folder_id,imported_at,deleted_at FROM documents WHERE id IN (" + string.Join(',', names) + ");";
                for (var index = 0; index < batch.Length; index++) command.Parameters.AddWithValue(names[index], batch[index]);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var row = new CorpusDocument(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                        NullableString(reader, 3), NullableInt64(reader, 4), ParseDate(reader.GetString(5)),
                        reader.IsDBNull(6) ? null : ParseDate(reader.GetString(6)));
                    found.Add(row.Id, row);
                }
            }
            cancellationToken.ThrowIfCancellationRequested(); transaction.Commit();
            return ids.Where(found.ContainsKey).Select(id => found[id]).ToArray();
        }, cancellationToken);
    }

    public Task<CorpusDocumentInfo> ImportDocumentAsync(
        string name, string text, string? sourcePath = null, long? folderId = null,
        CancellationToken cancellationToken = default)
    {
        name = ValidName(name);
        ArgumentNullException.ThrowIfNull(text);
        if (folderId == 0) folderId = null;
        return WithConnectionAsync(connection =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var importedAt = DateTimeOffset.UtcNow;
            var byteCount = Encoding.UTF8.GetByteCount(text);
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO documents(name,text,source_path,folder_id,character_count,utf8_byte_count,imported_at)
                VALUES($name,$text,$source,$folder,$characters,$bytes,$time);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$text", text);
            command.Parameters.AddWithValue("$source", (object?)sourcePath ?? DBNull.Value);
            command.Parameters.AddWithValue("$folder", (object?)folderId ?? DBNull.Value);
            command.Parameters.AddWithValue("$characters", text.Length);
            command.Parameters.AddWithValue("$bytes", byteCount);
            command.Parameters.AddWithValue("$time", FormatDate(importedAt));
            var id = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            return new CorpusDocumentInfo(id, name, sourcePath, folderId, text.Length, byteCount, importedAt);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<CorpusFolder>> ListFoldersAsync(CancellationToken cancellationToken = default) =>
        WithConnectionAsync<IReadOnlyList<CorpusFolder>>(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT id,name,parent_id FROM folders ORDER BY name COLLATE NOCASE,id;";
            using var reader = command.ExecuteReader();
            var result = new List<CorpusFolder>();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Add(new CorpusFolder(reader.GetInt64(0), reader.GetString(1), NullableInt64(reader, 2)));
            }
            return result;
        }, cancellationToken);

    public Task<CorpusFolder> CreateFolderAsync(string name, long? parentId = null,
        CancellationToken cancellationToken = default)
    {
        name = ValidName(name);
        if (parentId == 0) parentId = null;
        return WithConnectionAsync(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO folders(name,parent_id) VALUES($name,$parent); SELECT last_insert_rowid();";
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
            return new CorpusFolder(Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture), name, parentId);
        }, cancellationToken);
    }

    public Task RenameFolderAsync(long id, string name, CancellationToken cancellationToken = default) =>
        RenameAsync("folders", id, name, cancellationToken);

    public Task RenameSetAsync(long id, string name, CancellationToken cancellationToken = default) =>
        RenameAsync("corpus_sets", id, name, cancellationToken);

    public Task<IReadOnlyList<CorpusSet>> ListSetsAsync(CancellationToken cancellationToken = default) =>
        WithConnectionAsync<IReadOnlyList<CorpusSet>>(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT s.id,s.name,count(d.id) FROM corpus_sets s
                LEFT JOIN set_documents m ON m.set_id=s.id
                LEFT JOIN documents d ON d.id=m.document_id AND d.deleted_at IS NULL
                GROUP BY s.id,s.name ORDER BY s.name COLLATE NOCASE,s.id;
                """;
            using var reader = command.ExecuteReader();
            var result = new List<CorpusSet>();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Add(new CorpusSet(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2)));
            }
            return result;
        }, cancellationToken);

    public Task<CorpusSet> CreateSetAsync(string name, CancellationToken cancellationToken = default)
    {
        name = ValidName(name);
        return WithConnectionAsync(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO corpus_sets(name) VALUES($name); SELECT last_insert_rowid();";
            command.Parameters.AddWithValue("$name", name);
            return new CorpusSet(Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture), name, 0);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<long>> ListSetMembershipAsync(long documentId, CancellationToken cancellationToken = default) =>
        WithConnectionAsync<IReadOnlyList<long>>(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT set_id FROM set_documents WHERE document_id=$id ORDER BY set_id;";
            command.Parameters.AddWithValue("$id", documentId);
            using var reader = command.ExecuteReader();
            var result = new List<long>();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Add(reader.GetInt64(0));
            }
            return result;
        }, cancellationToken);

    public Task SetDocumentMembershipAsync(long documentId, long setId, bool included,
        CancellationToken cancellationToken = default) => WithConnectionAsync(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = included
                ? "INSERT OR IGNORE INTO set_documents(set_id,document_id) VALUES($set,$document);"
                : "DELETE FROM set_documents WHERE set_id=$set AND document_id=$document;";
            command.Parameters.AddWithValue("$set", setId);
            command.Parameters.AddWithValue("$document", documentId);
            command.ExecuteNonQuery();
            return true;
        }, cancellationToken);

    public Task MoveDocumentAsync(long id, long? folderId, CancellationToken cancellationToken = default) =>
        UpdateDocumentAsync(id, "folder_id", folderId == 0 ? null : folderId, cancellationToken);

    /// <summary>Moves to the recycle bin; text and set memberships remain available for restore.</summary>
    public Task DeleteDocumentAsync(long id, CancellationToken cancellationToken = default) =>
        UpdateDocumentAsync(id, "deleted_at", FormatDate(DateTimeOffset.UtcNow), cancellationToken);

    public Task RestoreDocumentAsync(long id, CancellationToken cancellationToken = default) =>
        UpdateDocumentAsync(id, "deleted_at", null, cancellationToken);

    /// <summary>Creates a consistent standalone database snapshot, including committed WAL data.</summary>
    public Task BackupAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        var destination = FullDistinctPath(destinationPath);
        return WithConnectionAsync(connection =>
        {
            var temporary = TemporarySibling(destination);
            try
            {
                if (File.Exists(destination + "-wal") || File.Exists(destination + "-shm"))
                    throw new IOException(global::WordZ.Core.CoreText.Text("备份目标仍有 SQLite 日志文件，请改用新的文件名或先关闭使用它的应用。", "SQLite journal files still exist at the backup destination. Use a different file name or close the app using it."));
                using (var backup = OpenConnection(temporary, SqliteOpenMode.ReadWriteCreate, initializePragmas: false))
                    connection.BackupDatabase(backup);
                cancellationToken.ThrowIfCancellationRequested();
                using (var validation = OpenConnection(temporary, SqliteOpenMode.ReadOnly, initializePragmas: false))
                    ValidateDatabase(validation);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, destination, true);
                return true;
            }
            finally { DeleteTemporaryDatabase(temporary); }
        }, cancellationToken);
    }

    /// <summary>
    /// Validates before touching the live database, preserves a pre-restore snapshot, and
    /// uses SQLite's backup API so live WAL files are never mixed with a replaced main file.
    /// Returns the path of the pre-restore snapshot.
    /// </summary>
    public Task<string> RestoreAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        var source = FullDistinctPath(sourcePath);
        if (!File.Exists(source)) throw new FileNotFoundException(global::WordZ.Core.CoreText.Text("找不到备份文件。", "The backup file was not found."), source);
        return WithConnectionAsync(connection =>
        {
            using var restore = OpenConnection(source, SqliteOpenMode.ReadOnly, initializePragmas: false);
            ValidateDatabase(restore);
            cancellationToken.ThrowIfCancellationRequested();
            var rollbackPath = Path.Combine(Path.GetDirectoryName(DatabasePath)!,
                $"library.before-restore-{DateTimeOffset.UtcNow:yyyyMMddTHHmmssfff}-{Guid.NewGuid():N}.db");
            using (var rollback = OpenConnection(rollbackPath, SqliteOpenMode.ReadWriteCreate, initializePragmas: false))
                connection.BackupDatabase(rollback);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                restore.BackupDatabase(connection);
                ValidateDatabase(connection);
                using var migration = connection.BeginTransaction();
                CreateResearchSchema(connection, migration);
                Execute(connection, $"PRAGMA user_version={SchemaVersion};", migration);
                migration.Commit();
            }
            catch (Exception original)
            {
                try
                {
                    using var rollback = OpenConnection(rollbackPath, SqliteOpenMode.ReadOnly, initializePragmas: false);
                    rollback.BackupDatabase(connection);
                }
                catch (Exception rollbackFailure)
                {
                    throw new AggregateException(global::WordZ.Core.CoreText.Text("恢复中断，自动回滚失败。原数据快照保留在：{0}", "Restoration was interrupted and automatic rollback failed. The original data snapshot remains at: {0}", rollbackPath), original, rollbackFailure);
                }
                throw new IOException(global::WordZ.Core.CoreText.Text("恢复未完成，已回滚。原数据快照：{0}", "Restoration failed and was rolled back. Original data snapshot: {0}", rollbackPath), original);
            }
            return rollbackPath;
        }, cancellationToken);
    }

    private Task RenameAsync(string table, long id, string name, CancellationToken cancellationToken)
    {
        name = ValidName(name);
        return WithConnectionAsync(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"UPDATE {table} SET name=$name WHERE id=$id;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$name", name);
            if (command.ExecuteNonQuery() == 0) throw new KeyNotFoundException(global::WordZ.Core.CoreText.Text("该项目已不存在。", "The item no longer exists."));
            return true;
        }, cancellationToken);
    }

    private Task UpdateDocumentAsync(long id, string column, object? value, CancellationToken cancellationToken) =>
        WithConnectionAsync(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"UPDATE documents SET {column}=$value WHERE id=$id;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$value", value ?? DBNull.Value);
            if (command.ExecuteNonQuery() == 0) throw new KeyNotFoundException(global::WordZ.Core.CoreText.Text("该文本已不存在。", "The document no longer exists."));
            return true;
        }, cancellationToken);

    private async Task<T> WithConnectionAsync<T>(Func<SqliteConnection, T> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
                using var connection = OpenConnection(DatabasePath, SqliteOpenMode.ReadWriteCreate);
                return action(connection);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private static SqliteConnection OpenConnection(string path, SqliteOpenMode mode, bool initializePragmas = true)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 30
        };
        var connection = new SqliteConnection(builder.ToString());
        try
        {
            connection.Open();
            Execute(connection, "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=30000;");
            if (initializePragmas && mode != SqliteOpenMode.ReadOnly)
                Execute(connection, "PRAGMA synchronous=FULL;");
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static void ValidateDatabase(SqliteConnection connection)
    {
        var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
        if (Convert.ToInt32(Scalar(connection, "PRAGMA application_id;"), CultureInfo.InvariantCulture) != ApplicationId ||
            version is < 1 or > SchemaVersion)
            throw new InvalidDataException(global::WordZ.Core.CoreText.Text("备份不是当前版本支持的 FluentCorpusAnalysis 语料库，原数据未被替换。", "This backup is not a FluentCorpusAnalysis corpus library supported by the current version. The original data was not replaced."));
        if (!string.Equals(Convert.ToString(Scalar(connection, "PRAGMA quick_check;"), CultureInfo.InvariantCulture), "ok", StringComparison.Ordinal))
            throw new InvalidDataException(global::WordZ.Core.CoreText.Text("备份完整性检查未通过，原数据未被替换。", "The backup failed its integrity check. The original data was not replaced."));
        using (var schema = connection.CreateCommand())
        {
            schema.CommandText = """
                SELECT d.id,d.name,d.text,d.source_path,d.folder_id,d.character_count,d.utf8_byte_count,d.imported_at,d.deleted_at,
                       f.id,f.name,f.parent_id,s.id,s.name,m.set_id,m.document_id
                FROM documents d LEFT JOIN folders f ON f.id=d.folder_id
                LEFT JOIN set_documents m ON m.document_id=d.id LEFT JOIN corpus_sets s ON s.id=m.set_id LIMIT 0;
                """;
            using var schemaReader = schema.ExecuteReader();
        }
        if (version >= 2)
        {
            using var researchSchema = connection.CreateCommand();
            researchSchema.CommandText = "SELECT p.id,p.population,p.rows_json,m.document_id,m.field,m.value,s.id,s.filter_json FROM reference_profiles p LEFT JOIN document_metadata m ON 0 LEFT JOIN metadata_subcorpora s ON 0 LIMIT 0;";
            using var researchReader = researchSchema.ExecuteReader();
        }
        using var foreignKeys = connection.CreateCommand();
        foreignKeys.CommandText = "PRAGMA foreign_key_check;";
        using var reader = foreignKeys.ExecuteReader();
        if (reader.Read()) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("备份存在失效关联，原数据未被替换。", "The backup contains invalid relationships. The original data was not replaced."));
    }

    private string FullDistinctPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        if (string.Equals(full, DatabasePath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(global::WordZ.Core.CoreText.Text("备份文件必须与正在使用的数据库分开保存。", "Save the backup separately from the database currently in use."), nameof(path));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        return full;
    }

    private static string TemporarySibling(string path) => path + $".{Guid.NewGuid():N}.tmp";

    private static void DeleteTemporaryDatabase(string path)
    {
        foreach (var candidate in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
        {
            try { if (File.Exists(candidate)) File.Delete(candidate); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static IReadOnlyList<CorpusDocumentInfo> ReadInfos(SqliteCommand command, CancellationToken cancellationToken)
    {
        using var reader = command.ExecuteReader();
        var result = new List<CorpusDocumentInfo>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(new CorpusDocumentInfo(reader.GetInt64(0), reader.GetString(1), NullableString(reader, 2),
                NullableInt64(reader, 3), reader.GetInt64(4), reader.GetInt64(5), ParseDate(reader.GetString(6)),
                reader.IsDBNull(7) ? null : ParseDate(reader.GetString(7))));
        }
        return result;
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string ValidName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        name = name.Trim();
        if (name.Length > 512) throw new ArgumentException(global::WordZ.Core.CoreText.Text("名称不能超过 512 个字符。", "Names must not exceed 512 characters."), nameof(name));
        return name;
    }

    private static string? NullableString(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    private static long? NullableInt64(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);
    private static string FormatDate(DateTimeOffset date) => date.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset ParseDate(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
