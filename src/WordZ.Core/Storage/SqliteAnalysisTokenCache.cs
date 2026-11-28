using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using WordZ.Core.Analysis;

namespace WordZ.Core.Storage;

/// <summary>Derived, persistent token and positional posting index. A source hash and complete profile fingerprint gate every read.</summary>
public sealed class SqliteAnalysisTokenCache : IAnalysisTokenCache
{
    private readonly object _gate = new();
    private long _hits, _misses;
    private long _memoryHits, _hotCacheBytes, _hotCacheBudgetBytes;
    private readonly Dictionary<string, LinkedListNode<HotEntry>> _hot = new(StringComparer.Ordinal);
    private readonly LinkedList<HotEntry> _recency = new();
    private bool _schemaReady;
    public string DatabasePath { get; }
    public string? RecoveryPath { get; }
    public long HotCacheBytes { get { lock (_gate) return _hotCacheBytes; } }
    public long MemoryHits => Interlocked.Read(ref _memoryHits);
    public long HotCacheBudgetBytes
    {
        get { lock (_gate) return _hotCacheBudgetBytes; }
        set
        {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            lock (_gate) { _hotCacheBudgetBytes = value; TrimHotCache(); }
        }
    }

    public SqliteAnalysisTokenCache(string databasePath, long hotCacheBudgetBytes = 64L * 1024 * 1024)
    {
        if (hotCacheBudgetBytes < 0) throw new ArgumentOutOfRangeException(nameof(hotCacheBudgetBytes));
        _hotCacheBudgetBytes = hotCacheBudgetBytes;
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath); DatabasePath = Path.GetFullPath(databasePath);
        lock (_gate)
        {
            try { using var connection = Open(); }
            catch (SqliteException exception) when (exception.SqliteErrorCode is 11 or 26)
            {
                var backup = DatabasePath + ".invalid-" + Guid.NewGuid().ToString("N");
                foreach (var suffix in new[] { "", "-wal", "-shm" })
                    if (File.Exists(DatabasePath + suffix)) File.Move(DatabasePath + suffix, backup + suffix);
                RecoveryPath = backup;
                using var connection = Open();
            }
        }
    }

    public IReadOnlyList<AnalysisToken>? TryRead(TextDocument document, string fingerprint, CancellationToken cancellationToken = default)
    {
        ValidateIdentity(document, fingerprint); cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (TryReadHot(document, fingerprint) is { } hot) { Interlocked.Increment(ref _hits); return hot; }
            var hash = SourceHash(document.Text);
            using var connection = Open(); using var command = connection.CreateCommand();
            command.CommandText = "SELECT token_count FROM indexed_documents WHERE document_id=$id AND fingerprint=$fingerprint AND source_hash=$hash;";
            AddIdentity(command, document.Id, fingerprint, hash); var count = command.ExecuteScalar();
            if (count is null) { Interlocked.Increment(ref _misses); return null; }
            try
            {
                using var read = connection.CreateCommand(); read.CommandText = "SELECT term,start,length,sentence_index,headword,pos,annotation_end FROM token_postings WHERE document_id=$id ORDER BY token_index;";
                read.Parameters.AddWithValue("$id", document.Id); using var reader = read.ExecuteReader();
                var tokens = new List<AnalysisToken>();
                while (reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var normalized = reader.GetString(0); var start = reader.GetInt32(1); var length = reader.GetInt32(2);
                    if (start < 0 || length <= 0 || start > document.Text.Length - length) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("索引词位不符合原文边界。", "Indexed token positions do not match the source text boundaries."));
                    var raw = document.Text.AsSpan(start, length); var surface = raw.SequenceEqual(normalized) ? normalized : raw.ToString();
                    var headword = reader.IsDBNull(4) ? null : reader.GetString(4); if (headword == normalized) headword = normalized;
                    tokens.Add(new(surface, normalized, start, length, reader.GetInt32(3)) { Headword = headword, Pos = reader.IsDBNull(5) ? null : reader.GetString(5), AnnotationEnd = reader.IsDBNull(6) ? null : reader.GetInt32(6) });
                }
                if (tokens.Count != Convert.ToInt32(count, CultureInfo.InvariantCulture)) { Interlocked.Increment(ref _misses); return null; }
                ValidateTokens(document, tokens, cancellationToken);
                var snapshot = new OwnedTokenSnapshot(tokens);
                Remember(document, fingerprint, hash, snapshot);
                Interlocked.Increment(ref _hits); return snapshot;
            }
            catch (Exception exception) when (exception is InvalidDataException)
            { Interlocked.Increment(ref _misses); return null; }
        }
    }

    public void Write(TextDocument document, string fingerprint, IReadOnlyList<AnalysisToken> tokens, CancellationToken cancellationToken = default)
        => Write(document, fingerprint, tokens, AnalysisBackend.Auto, cancellationToken);

    public void Write(TextDocument document, string fingerprint, IReadOnlyList<AnalysisToken> tokens, AnalysisBackend backend, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(backend)) throw new ArgumentOutOfRangeException(nameof(backend));
        ValidateIdentity(document, fingerprint); ArgumentNullException.ThrowIfNull(tokens);
        var copy = new AnalysisToken[tokens.Count];
        for (var index = 0; index < copy.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            copy[index] = tokens[index];
        }
        cancellationToken.ThrowIfCancellationRequested();
        tokens = new OwnedTokenSnapshot(copy);
        ValidateTokens(document, tokens, cancellationToken);
        var hash = SourceHash(document.Text);
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested(); using var connection = Open(); using var transaction = connection.BeginTransaction();
            using (var clear = connection.CreateCommand())
            {
                clear.Transaction = transaction; clear.CommandText = "DELETE FROM indexed_documents WHERE document_id=$id;"; clear.Parameters.AddWithValue("$id", document.Id); clear.ExecuteNonQuery();
            }
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO indexed_documents(document_id,source_hash,fingerprint,token_count,token_json) VALUES($id,$hash,$fingerprint,$count,$json);";
                AddIdentity(insert, document.Id, fingerprint, hash); insert.Parameters.AddWithValue("$count", tokens.Count); insert.Parameters.AddWithValue("$json", ""); insert.ExecuteNonQuery();
            }
            SqlitePostingWriter.Insert(connection, document.Id, tokens, backend, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested(); transaction.Commit();
            Remember(document, fingerprint, hash, tokens);
        }
    }

    public IReadOnlyList<TextMatch>? TrySearchLiteral(TextDocument document, string fingerprint, string normalizedQuery,
        int maxMatches, CancellationToken cancellationToken = default)
        => TrySearchLiteral(document, fingerprint, normalizedQuery, maxMatches, AnalysisBackend.Auto, cancellationToken);

    internal IReadOnlyList<TextMatch>? TrySearchLiteral(TextDocument document, string fingerprint, string normalizedQuery,
        int maxMatches, AnalysisBackend backend, CancellationToken cancellationToken)
    {
        ValidateIdentity(document, fingerprint); ArgumentNullException.ThrowIfNull(normalizedQuery);
        if (maxMatches < 1) throw new ArgumentOutOfRangeException(nameof(maxMatches));
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (TryReadHot(document, fingerprint) is { } hot)
            {
                var entry = _hot[document.Id].Value;
                if (hot is OwnedTokenSnapshot owned && hot.Count >= 1024 && backend != AnalysisBackend.Managed)
                {
                    // The first query scans; repeated searches justify building the extra vocabulary and position arrays.
                    if (entry.FirstSearchSeen && entry.Positions is null && NativeAnalysisEngine.ShouldUse(backend)
                        && entry.Bytes + NativePostingIndex.Budget(hot.Count, 0) <= _hotCacheBudgetBytes)
                    {
                        var buffer = owned.Encode(cancellationToken);
                        long extra = NativePostingIndex.Budget(hot.Count, buffer.Words.Length);
                        if (entry.Bytes + extra <= _hotCacheBudgetBytes)
                        {
                            entry.Positions = new NativePostingIndex(buffer, cancellationToken);
                            entry.PositionBytes = extra;
                            _hotCacheBytes += extra;
                            TrimHotCache();
                        }
                    }
                    entry.FirstSearchSeen = true;
                    if (entry.Positions is { } positions)
                    {
                        var indexed = positions.Search(document, hot, normalizedQuery, maxMatches, cancellationToken);
                        Interlocked.Increment(ref _hits);
                        return indexed;
                    }
                }
                var result = new List<TextMatch>();
                for (var index = 0; index < hot.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var token = hot[index];
                    if (!string.Equals(token.Normalized, normalizedQuery, StringComparison.Ordinal)) continue;
                    if (result.Count >= maxMatches) throw new InvalidOperationException(global::WordZ.Core.CoreText.Text("命中超过 {0:N0} 条，请缩小检索范围。", "More than {0:N0} matches. Narrow the search scope.", maxMatches));
                    result.Add(new(document.Id, document.Name, token.Start, token.Length, index, 1));
                }
                Interlocked.Increment(ref _hits); return result;
            }
            var hash = SourceHash(document.Text);
            using var connection = Open(); using var exists = connection.CreateCommand();
            exists.CommandText = "SELECT 1 FROM indexed_documents WHERE document_id=$id AND fingerprint=$fingerprint AND source_hash=$hash;";
            AddIdentity(exists, document.Id, fingerprint, hash);
            if (exists.ExecuteScalar() is null) { Interlocked.Increment(ref _misses); return null; }
            using var command = connection.CreateCommand(); command.CommandText = "SELECT token_index,start,length FROM token_postings WHERE term=$term AND document_id=$id ORDER BY token_index LIMIT $limit;";
            command.Parameters.AddWithValue("$term", normalizedQuery); command.Parameters.AddWithValue("$id", document.Id); command.Parameters.AddWithValue("$limit", (long)maxMatches + 1);
            using var reader = command.ExecuteReader(); var matches = new List<TextMatch>();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (matches.Count >= maxMatches) throw new InvalidOperationException(global::WordZ.Core.CoreText.Text("命中超过 {0:N0} 条，请缩小检索范围。", "More than {0:N0} matches. Narrow the search scope.", maxMatches));
                matches.Add(new(document.Id, document.Name, reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(0), 1));
            }
            Interlocked.Increment(ref _hits); return matches;
        }
    }

    public AnalysisIndexStatus GetStatus()
    {
        lock (_gate)
        {
            using var connection = Open(); using var command = connection.CreateCommand();
            command.CommandText = "SELECT count(*),coalesce(sum(token_count),0) FROM indexed_documents;"; using var reader = command.ExecuteReader(); reader.Read();
            var bytes = new[] { DatabasePath, DatabasePath + "-wal", DatabasePath + "-shm" }.Where(File.Exists).Sum(path => new FileInfo(path).Length);
            return new(reader.GetInt64(0), reader.GetInt64(1), bytes, Interlocked.Read(ref _hits), Interlocked.Read(ref _misses));
        }
    }
    public void Clear(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested(); using var connection = Open();
            using var command = connection.CreateCommand(); command.CommandText = "DELETE FROM indexed_documents;"; command.ExecuteNonQuery();
            ClearMemoryCache();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); VACUUM;"; command.ExecuteNonQuery();
        }
    }
    public void RemoveDocuments(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            using var connection = Open(); using var transaction = connection.BeginTransaction();
            foreach (var id in ids)
            {
                cancellationToken.ThrowIfCancellationRequested(); using var command = connection.CreateCommand(); command.Transaction = transaction;
                command.CommandText = "DELETE FROM indexed_documents WHERE document_id=$id;"; command.Parameters.AddWithValue("$id", id); command.ExecuteNonQuery();
            }
            transaction.Commit();
            foreach (var id in ids) RemoveHot(id);
        }
    }
    public void PruneDocuments(IReadOnlySet<string> activeDocumentIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(activeDocumentIds);
        lock (_gate)
        {
            using var connection = Open(); using var select = connection.CreateCommand();
            select.CommandText = "SELECT document_id FROM indexed_documents;";
            var stale = new List<string>();
            using (var reader = select.ExecuteReader()) while (reader.Read())
            { cancellationToken.ThrowIfCancellationRequested(); var id = reader.GetString(0); if (!activeDocumentIds.Contains(id)) stale.Add(id); }
            if (stale.Count == 0) return;
            using var transaction = connection.BeginTransaction(); using var remove = connection.CreateCommand(); remove.Transaction = transaction;
            remove.CommandText = "DELETE FROM indexed_documents WHERE document_id=$id;"; remove.Parameters.Add("$id", SqliteType.Text);
            foreach (var id in stale) { cancellationToken.ThrowIfCancellationRequested(); remove.Parameters["$id"].Value = id; remove.ExecuteNonQuery(); }
            transaction.Commit();
            foreach (var id in stale) RemoveHot(id);
        }
    }

    public void ClearMemoryCache()
    {
        lock (_gate) { _hot.Clear(); _recency.Clear(); _hotCacheBytes = 0; }
    }

    private IReadOnlyList<AnalysisToken>? TryReadHot(TextDocument document, string fingerprint)
    {
        if (!_hot.TryGetValue(document.Id, out var node)) return null;
        var entry = node.Value;
        if (entry.Fingerprint != fingerprint || (!ReferenceEquals(entry.Source, document.Text) && entry.Hash != SourceHash(document.Text)))
        { RemoveHot(document.Id); return null; }
        _recency.Remove(node); _recency.AddFirst(node);
        Interlocked.Increment(ref _memoryHits);
        return entry.Tokens;
    }

    private void Remember(TextDocument document, string fingerprint, string hash, IReadOnlyList<AnalysisToken> tokens)
    {
        RemoveHot(document.Id);
        // Reserve space for token IDs, sentence IDs, word references and the optional 4-byte frequency rank per word.
        long bytes = 384L + 20L * tokens.Count + 2L * (document.Id.Length + document.Text.Length + fingerprint.Length + hash.Length);
        foreach (var token in tokens)
            bytes += 128L + 2L * (token.Surface.Length + token.Normalized.Length + (token.Headword?.Length ?? 0) + (token.Pos?.Length ?? 0));
        if (bytes > _hotCacheBudgetBytes) return;
        var node = _recency.AddFirst(new HotEntry(document.Id, document.Text, fingerprint, hash, tokens, bytes));
        _hot[document.Id] = node; _hotCacheBytes += bytes;
        TrimHotCache();
    }

    private void TrimHotCache()
    {
        while (_hotCacheBytes > _hotCacheBudgetBytes && _recency.Last is { } tail) RemoveHot(tail.Value.Id);
    }

    private void RemoveHot(string id)
    {
        if (!_hot.Remove(id, out var node)) return;
        _recency.Remove(node); _hotCacheBytes -= node.Value.Bytes + node.Value.PositionBytes;
    }

    private sealed record HotEntry(string Id, string Source, string Fingerprint, string Hash,
        IReadOnlyList<AnalysisToken> Tokens, long Bytes)
    {
        internal bool FirstSearchSeen;
        internal NativePostingIndex? Positions;
        internal long PositionBytes;
    }
    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false, DefaultTimeout = 30 }.ToString());
        try
        {
            connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=30000;"; command.ExecuteNonQuery();
            if (_schemaReady) return connection;
            command.CommandText = """
                PRAGMA foreign_keys=ON; PRAGMA busy_timeout=30000; PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;
                CREATE TABLE IF NOT EXISTS indexed_documents(document_id TEXT PRIMARY KEY,source_hash TEXT NOT NULL,fingerprint TEXT NOT NULL,token_count INTEGER NOT NULL,token_json TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS token_postings(document_id TEXT NOT NULL REFERENCES indexed_documents(document_id) ON DELETE CASCADE,
                    term TEXT NOT NULL,token_index INTEGER NOT NULL,start INTEGER NOT NULL,length INTEGER NOT NULL,sentence_index INTEGER NOT NULL,
                    headword TEXT NULL,pos TEXT NULL,annotation_end INTEGER NULL,
                    PRIMARY KEY(document_id,token_index));
                CREATE INDEX IF NOT EXISTS token_postings_term ON token_postings(term,document_id,token_index);
                """; command.ExecuteNonQuery();
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase); command.CommandText = "PRAGMA table_info(token_postings);";
            using (var reader = command.ExecuteReader()) while (reader.Read()) columns.Add(reader.GetString(1));
            foreach (var (name, type) in new[] { ("headword", "TEXT"), ("pos", "TEXT"), ("annotation_end", "INTEGER") })
                if (!columns.Contains(name)) { command.CommandText = $"ALTER TABLE token_postings ADD COLUMN {name} {type} NULL;"; command.ExecuteNonQuery(); }
            _schemaReady = true; return connection;
        }
        catch { connection.Dispose(); throw; }
    }
    private static string SourceHash(string text) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));
    private static void AddIdentity(SqliteCommand command, string id, string fingerprint, string hash)
    { command.Parameters.AddWithValue("$id", id); command.Parameters.AddWithValue("$fingerprint", fingerprint); command.Parameters.AddWithValue("$hash", hash); }
    private static void ValidateIdentity(TextDocument document, string fingerprint)
    { ArgumentNullException.ThrowIfNull(document); ArgumentNullException.ThrowIfNull(document.Text); ArgumentException.ThrowIfNullOrWhiteSpace(document.Id); ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint); }
    private static void ValidateTokens(TextDocument document, IReadOnlyList<AnalysisToken> tokens, CancellationToken cancellationToken)
    {
        var end = 0;
        foreach (var token in tokens)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (token is null || token.Start < end || token.Length <= 0 || token.Start > document.Text.Length - token.Length || token.Normalized is null || token.SentenceIndex < 0)
                throw new InvalidDataException(global::WordZ.Core.CoreText.Text("索引词位不符合原文边界。", "Indexed token positions do not match the source text boundaries."));
            end = token.End;
        }
    }
}
