using Microsoft.Data.Sqlite;

namespace WordZ.Core.Storage;

public sealed partial class CorpusRepository
{
    /// <summary>Opens a WAL read snapshot. Dispose promptly after the last source lookup.</summary>
    public ReadSnapshot OpenReadSnapshot(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var connection = OpenConnection(DatabasePath, SqliteOpenMode.ReadOnly);
        try { return new ReadSnapshot(connection, cancellationToken); }
        catch { connection.Dispose(); throw; }
    }

    public sealed class ReadSnapshot : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly SqliteTransaction _transaction;
        private readonly SqliteCommand _get;
        private readonly object _sync = new();
        private bool _disposed;

        internal ReadSnapshot(SqliteConnection connection, CancellationToken ct)
        {
            _connection = connection;
            _transaction = connection.BeginTransaction(deferred: true);
            // BEGIN DEFERRED alone does not pin a WAL snapshot until a read actually executes.
            using var pin = connection.CreateCommand();
            pin.Transaction = _transaction;
            pin.CommandText = "SELECT id FROM documents LIMIT 1";
            pin.ExecuteScalar();
            ct.ThrowIfCancellationRequested();
            _get = connection.CreateCommand();
            _get.Transaction = _transaction;
            _get.CommandText = "SELECT id,name,text,source_path,folder_id,imported_at FROM documents WHERE id=$id AND deleted_at IS NULL";
            _get.Parameters.Add("$id", SqliteType.Integer);
            _get.Prepare();
        }

        public CorpusDocument? Get(long id, CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                cancellationToken.ThrowIfCancellationRequested();
                _get.Parameters[0].Value = id;
                using var reader = _get.ExecuteReader();
                if (!reader.Read()) return null;
                var document = new CorpusDocument(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                    NullableString(reader, 3), NullableInt64(reader, 4), ParseDate(reader.GetString(5)));
                cancellationToken.ThrowIfCancellationRequested();
                return document;
            }
        }

        public IEnumerable<CorpusDocument> ReadInOrder(IReadOnlyList<long> ids, CancellationToken cancellationToken = default)
        {
            foreach (var id in ids.Distinct())
                if (Get(id, cancellationToken) is { } document) yield return document;
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                try { _get.Dispose(); _transaction.Dispose(); }
                finally { _connection.Dispose(); }
            }
        }
    }
}
