using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using WordZ.Core.IO;

namespace WordZ.Core.Storage;

public sealed partial class CorpusRepository
{
    public Task<IReadOnlyList<ReferenceFrequencyProfileSummary>> ListReferenceFrequencySummariesAsync(CancellationToken cancellationToken = default)
        => WithConnectionAsync<IReadOnlyList<ReferenceFrequencyProfileSummary>>(connection =>
        {
            using var command = connection.CreateCommand(); command.CommandText = "SELECT id,name,population,document_count,has_document_ranges FROM reference_profiles ORDER BY name COLLATE NOCASE,id;";
            using var reader = command.ExecuteReader(); var rows = new List<ReferenceFrequencyProfileSummary>();
            while (reader.Read()) { cancellationToken.ThrowIfCancellationRequested(); rows.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt32(3), reader.GetInt32(4) != 0)); }
            return rows;
        }, cancellationToken);
    private static void CreateResearchSchema(SqliteConnection connection, SqliteTransaction transaction) => Execute(connection, """
        CREATE TABLE IF NOT EXISTS reference_profiles(
            id INTEGER PRIMARY KEY, name TEXT NOT NULL COLLATE NOCASE UNIQUE,
            population INTEGER NOT NULL CHECK(population > 0), document_count INTEGER NOT NULL CHECK(document_count >= 0),
            has_document_ranges INTEGER NOT NULL, rows_json TEXT NOT NULL, imported_at TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS document_metadata(
            document_id INTEGER NOT NULL REFERENCES documents(id) ON DELETE CASCADE,
            field TEXT NOT NULL COLLATE NOCASE, value TEXT NOT NULL, numeric_value REAL NULL,
            PRIMARY KEY(document_id,field));
        CREATE INDEX IF NOT EXISTS document_metadata_lookup ON document_metadata(field,value,document_id);
        CREATE INDEX IF NOT EXISTS document_metadata_numeric ON document_metadata(field,numeric_value,document_id);
        CREATE TABLE IF NOT EXISTS metadata_subcorpora(
            id INTEGER PRIMARY KEY, name TEXT NOT NULL COLLATE NOCASE UNIQUE, filter_json TEXT NOT NULL);
        """, transaction);

    public Task<ReferenceFrequencyProfile> SaveReferenceFrequencyProfileAsync(string name, ReferenceFrequencyImport imported,
        CancellationToken cancellationToken = default)
    {
        name = ValidName(name); ArgumentNullException.ThrowIfNull(imported);
        // Validate the supplied object through the same rules as imports rather than trusting a public record.
        var json = JsonSerializer.Serialize(imported.Rows);
        ValidateReference(imported);
        return WithConnectionAsync(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO reference_profiles(name,population,document_count,has_document_ranges,rows_json,imported_at) VALUES($name,$population,$documents,$ranges,$rows,$time); SELECT last_insert_rowid();";
            var now = DateTimeOffset.UtcNow;
            command.Parameters.AddWithValue("$name", name); command.Parameters.AddWithValue("$population", imported.Population);
            command.Parameters.AddWithValue("$documents", imported.DocumentCount); command.Parameters.AddWithValue("$ranges", imported.HasDocumentRanges ? 1 : 0);
            command.Parameters.AddWithValue("$rows", json); command.Parameters.AddWithValue("$time", FormatDate(now));
            return new ReferenceFrequencyProfile(Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture), name, imported.Population,
                imported.DocumentCount, imported.HasDocumentRanges, imported.Rows.ToArray(), now);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<ReferenceFrequencyProfile>> ListReferenceFrequencyProfilesAsync(CancellationToken cancellationToken = default)
        => WithConnectionAsync<IReadOnlyList<ReferenceFrequencyProfile>>(connection =>
        {
            using var command = connection.CreateCommand(); command.CommandText = "SELECT id,name,population,document_count,has_document_ranges,rows_json,imported_at FROM reference_profiles ORDER BY name COLLATE NOCASE,id;";
            using var reader = command.ExecuteReader(); var rows = new List<ReferenceFrequencyProfile>();
            while (reader.Read()) { cancellationToken.ThrowIfCancellationRequested(); rows.Add(ReadReference(reader)); }
            return rows;
        }, cancellationToken);

    public Task<ReferenceFrequencyProfile?> LoadReferenceFrequencyProfileAsync(long id, CancellationToken cancellationToken = default)
        => WithConnectionAsync(connection =>
        {
            using var command = connection.CreateCommand(); command.CommandText = "SELECT id,name,population,document_count,has_document_ranges,rows_json,imported_at FROM reference_profiles WHERE id=$id;";
            command.Parameters.AddWithValue("$id", id); using var reader = command.ExecuteReader();
            return reader.Read() ? ReadReference(reader) : null;
        }, cancellationToken);

    public Task DeleteReferenceFrequencyProfileAsync(long id, CancellationToken cancellationToken = default) => WithConnectionAsync(connection =>
    { using var command = connection.CreateCommand(); command.CommandText = "DELETE FROM reference_profiles WHERE id=$id;"; command.Parameters.AddWithValue("$id", id); command.ExecuteNonQuery(); return true; }, cancellationToken);

    private static ReferenceFrequencyProfile ReadReference(SqliteDataReader reader)
    {
        var entries = JsonSerializer.Deserialize<ReferenceFrequencyEntry[]>(reader.GetString(5)) ?? throw new InvalidDataException(global::WordZ.Core.CoreText.Text("参照词频表数据损坏。", "The reference Frequency list data is damaged."));
        var imported = new ReferenceFrequencyImport(entries, reader.GetInt64(2), reader.GetInt32(3), reader.GetInt32(4) != 0);
        ValidateReference(imported);
        return new(reader.GetInt64(0), reader.GetString(1), imported.Population, imported.DocumentCount, imported.HasDocumentRanges, entries, ParseDate(reader.GetString(6)));
    }

    private static void ValidateReference(ReferenceFrequencyImport imported)
    {
        if (imported.Population <= 0 || imported.DocumentCount < 0 || imported.Rows.Count == 0) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("参照词频表总数无效。", "The reference Frequency list population is invalid."));
        long total = 0; var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in imported.Rows)
        {
            if (row is null || string.IsNullOrWhiteSpace(row.Item) || !seen.Add(row.Item) || row.Frequency < 0) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("参照词频表含空词、重复词或负频次。", "The reference Frequency list contains empty or duplicate items, or negative frequencies."));
            try { total = checked(total + row.Frequency); } catch (OverflowException) { throw new InvalidDataException(global::WordZ.Core.CoreText.Text("词频总和溢出。", "The frequency total exceeds the supported integer range.")); }
            if (row.DocumentRange.HasValue != imported.HasDocumentRanges || row.DocumentRange is { } range &&
                (range < 0 || range > imported.DocumentCount || range > row.Frequency || row.Frequency > 0 && range == 0)) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("参照词频表文件 Range 无效。", "The reference Frequency list has invalid document Range values."));
        }
        if (total > imported.Population) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("已列词频超过语料总词数。", "The listed frequencies exceed the corpus token population."));
    }

    public Task<IReadOnlyDictionary<string, string>> GetDocumentMetadataAsync(long documentId, CancellationToken cancellationToken = default)
        => WithConnectionAsync<IReadOnlyDictionary<string, string>>(connection =>
        {
            using var command = connection.CreateCommand(); command.CommandText = "SELECT field,value FROM document_metadata WHERE document_id=$id ORDER BY field;";
            command.Parameters.AddWithValue("$id", documentId); using var reader = command.ExecuteReader(); var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read()) { cancellationToken.ThrowIfCancellationRequested(); values.Add(reader.GetString(0), reader.GetString(1)); } return values;
        }, cancellationToken);

    public Task SetDocumentMetadataAsync(IReadOnlyList<long> documentIds, IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(documentIds); ArgumentNullException.ThrowIfNull(values);
        var ids = documentIds.Distinct().ToArray(); if (ids.Any(id => id <= 0)) throw new ArgumentOutOfRangeException(nameof(documentIds));
        var validated = values.Select(pair => new KeyValuePair<string, string?>(ValidMetadataField(pair.Key), ValidMetadataValue(pair.Value))).ToArray();
        return WithConnectionAsync(connection =>
        {
            using var transaction = connection.BeginTransaction();
            foreach (var id in ids) foreach (var pair in validated)
            { cancellationToken.ThrowIfCancellationRequested(); SetMetadata(connection, transaction, id, pair.Key, pair.Value); }
            transaction.Commit(); return true;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<CorpusMetadataRow>> ListMetadataRowsAsync(CancellationToken cancellationToken = default)
        => WithConnectionAsync<IReadOnlyList<CorpusMetadataRow>>(connection =>
        {
            using var command = connection.CreateCommand(); command.CommandText = "SELECT m.document_id,d.name,m.field,m.value FROM document_metadata m JOIN documents d ON d.id=m.document_id WHERE d.deleted_at IS NULL ORDER BY d.id,m.field;";
            using var reader = command.ExecuteReader(); var rows = new List<CorpusMetadataRow>();
            while (reader.Read()) { cancellationToken.ThrowIfCancellationRequested(); rows.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3))); } return rows;
        }, cancellationToken);

    public Task<int> ImportMetadataCsvAsync(string text, CancellationToken cancellationToken = default)
    {
        var rows = DelimitedText.Read(text); if (rows.Count < 2) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("元数据 CSV 需要表头和数据。", "Metadata CSV requires a header and data rows."));
        var header = rows[0].Select(v => v.Trim().ToLowerInvariant()).ToArray();
        var idColumn = Array.FindIndex(header, value => value is "documentid" or "id" or "文档id");
        var nameColumn = Array.FindIndex(header, value => value is "documentname" or "name" or "文件名");
        var fieldColumn = Array.FindIndex(header, value => value is "field" or "字段");
        var valueColumn = Array.FindIndex(header, value => value is "value" or "值");
        var formatColumn = Array.FindIndex(header, value => value == MetadataCsvFormat.Column.ToLowerInvariant());
        if (formatColumn >= 0 && (header.Count(value => value == header[formatColumn]) != 1 || fieldColumn < 0 || valueColumn < 0))
            throw new InvalidDataException(global::WordZ.Core.CoreText.Text("带版本标记的元数据 CSV 必须包含唯一的格式列及 Field、Value 列。", "Versioned metadata CSV requires a unique format column and Field and Value columns."));
        if (idColumn < 0 && nameColumn < 0) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("元数据 CSV 需要 DocumentId 或 DocumentName 列。", "Metadata CSV requires a DocumentId or DocumentName column."));
        if ((fieldColumn < 0) != (valueColumn < 0)) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("Field 与 Value 必须同时提供。", "Provide both Field and Value columns."));
        return WithConnectionAsync(connection =>
        {
            using var transaction = connection.BeginTransaction(); var changes = 0;
            foreach (var sourceRow in rows.Skip(1))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (sourceRow.Length != header.Length) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("元数据列数与表头不一致。", "A metadata row has a different number of columns from the header."));
                var row = sourceRow;
                if (formatColumn >= 0)
                {
                    if (!string.Equals(row[formatColumn], MetadataCsvFormat.Version, StringComparison.Ordinal))
                        throw new InvalidDataException(global::WordZ.Core.CoreText.Text("元数据 CSV 的格式版本不受支持。", "The metadata CSV format version is not supported."));
                    row = (string[])sourceRow.Clone();
                    if (nameColumn >= 0) row[nameColumn] = MetadataCsvFormat.Decode(row[nameColumn]);
                    row[fieldColumn] = MetadataCsvFormat.Decode(row[fieldColumn]);
                    row[valueColumn] = MetadataCsvFormat.Decode(row[valueColumn]);
                }
                long id;
                using var find = connection.CreateCommand(); find.Transaction = transaction;
                if (idColumn >= 0 && !string.IsNullOrWhiteSpace(row[idColumn]))
                {
                    if (!long.TryParse(row[idColumn], out id) || id <= 0) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("DocumentId 必须是正整数。", "DocumentId must be a positive integer."));
                    find.CommandText = "SELECT id FROM documents WHERE id=$id AND deleted_at IS NULL;"; find.Parameters.AddWithValue("$id", id);
                }
                else if (nameColumn >= 0)
                {
                    find.CommandText = "SELECT id FROM documents WHERE name=$name AND deleted_at IS NULL;"; find.Parameters.AddWithValue("$name", row[nameColumn]);
                }
                else throw new InvalidDataException(global::WordZ.Core.CoreText.Text("元数据行缺少文档标识。", "A metadata row has no document identifier."));
                using (var reader = find.ExecuteReader())
                {
                    if (!reader.Read()) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("元数据行对应的文本不存在。", "The document referenced by a metadata row does not exist."));
                    id = reader.GetInt64(0); if (reader.Read()) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("文件名不唯一，请使用 DocumentId。", "The file name is not unique. Use DocumentId instead."));
                }
                if (fieldColumn >= 0)
                { SetMetadata(connection, transaction, id, ValidMetadataField(row[fieldColumn]), ValidMetadataValue(row[valueColumn])); changes++; }
                else for (var column = 0; column < header.Length; column++)
                {
                    if (column == idColumn || column == nameColumn) continue;
                    SetMetadata(connection, transaction, id, ValidMetadataField(header[column]), ValidMetadataValue(row[column])); changes++;
                }
            }
            transaction.Commit(); return changes;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<CorpusDocumentInfo>> QueryDocumentsAsync(CorpusMetadataFilter filter,
        long? folderId = null, long? setId = null, CancellationToken cancellationToken = default)
        => WithConnectionAsync<IReadOnlyList<CorpusDocumentInfo>>(connection => QueryMetadata(connection, filter, folderId, setId, cancellationToken), cancellationToken);

    private static IReadOnlyList<CorpusDocumentInfo> QueryMetadata(SqliteConnection connection, CorpusMetadataFilter filter, long? folderId, long? setId, CancellationToken cancellationToken)
    {
        using var command = CreateMetadataCommand(connection, filter, folderId, setId, countOnly: false);
        return ReadInfos(command, cancellationToken);
    }

    private static long CountMetadata(SqliteConnection connection, CorpusMetadataFilter filter, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var command = CreateMetadataCommand(connection, filter, null, null, countOnly: true);
        var count = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        cancellationToken.ThrowIfCancellationRequested();
        return count;
    }

    private static SqliteCommand CreateMetadataCommand(SqliteConnection connection, CorpusMetadataFilter filter, long? folderId, long? setId, bool countOnly)
    {
        ValidateMetadataFilter(filter);
        var command = connection.CreateCommand();
        try
        {
            command.CommandText = countOnly ? "SELECT count(*) FROM documents d WHERE d.deleted_at IS NULL"
                : "SELECT d.id,d.name,d.source_path,d.folder_id,d.character_count,d.utf8_byte_count,d.imported_at,d.deleted_at FROM documents d WHERE d.deleted_at IS NULL";
            if (folderId.HasValue) { command.CommandText += folderId == 0 ? " AND d.folder_id IS NULL" : " AND d.folder_id=$folder"; if (folderId != 0) command.Parameters.AddWithValue("$folder", folderId.Value); }
            if (setId.HasValue) { command.CommandText += " AND EXISTS(SELECT 1 FROM set_documents s WHERE s.document_id=d.id AND s.set_id=$set)"; command.Parameters.AddWithValue("$set", setId.Value); }
            var predicates = new List<string>();
            for (var index = 0; index < filter.Conditions.Count; index++)
            {
                var condition = filter.Conditions[index]; var field = "$field" + index; var value = "$value" + index;
                command.Parameters.AddWithValue(field, ValidMetadataField(condition.Field));
                var start = $"SELECT 1 FROM document_metadata m WHERE m.document_id=d.id AND m.field={field}";
                switch (condition.Operator)
                {
                    case MetadataOperator.Exists: predicates.Add("EXISTS(" + start + ")"); break;
                    case MetadataOperator.Missing: predicates.Add("NOT EXISTS(" + start + ")"); break;
                    case MetadataOperator.Equals: case MetadataOperator.NotEquals:
                        command.Parameters.AddWithValue(value, condition.Value);
                        predicates.Add((condition.Operator == MetadataOperator.NotEquals ? "NOT " : "") + "EXISTS(" + start + $" AND m.value={value} COLLATE NOCASE)"); break;
                    case MetadataOperator.Contains: case MetadataOperator.StartsWith:
                        command.Parameters.AddWithValue(value, condition.Value);
                        predicates.Add("EXISTS(" + start + (condition.Operator == MetadataOperator.Contains ? $" AND instr(lower(m.value),lower({value}))>0)" : $" AND substr(lower(m.value),1,length({value}))=lower({value}))")); break;
                    case MetadataOperator.GreaterOrEqual: case MetadataOperator.LessOrEqual:
                        var number = double.Parse(condition.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                        command.Parameters.AddWithValue(value, number);
                        // Materialize the indexed range once. A correlated EXISTS can
                        // otherwise repeat the entire numeric range for every document.
                        predicates.Add("d.id IN (SELECT m.document_id FROM document_metadata m WHERE m.field=" + field
                            + " AND m.numeric_value " + (condition.Operator == MetadataOperator.GreaterOrEqual ? ">=" : "<=") + value + ")"); break;
                }
            }
            if (predicates.Count > 0) command.CommandText += " AND (" + string.Join(filter.MatchAll ? " AND " : " OR ", predicates) + ")";
            command.CommandText += countOnly ? ";" : " ORDER BY d.name COLLATE NOCASE,d.id;";
            return command;
        }
        catch { command.Dispose(); throw; }
    }

    public Task<CorpusMetadataSubcorpus> SaveMetadataSubcorpusAsync(string name, CorpusMetadataFilter filter, CancellationToken cancellationToken = default)
    {
        name = ValidName(name); ValidateMetadataFilter(filter); var json = JsonSerializer.Serialize(filter);
        return WithConnectionAsync(connection =>
        {
            using var command = connection.CreateCommand(); command.CommandText = "INSERT INTO metadata_subcorpora(name,filter_json) VALUES($name,$filter); SELECT last_insert_rowid();";
            command.Parameters.AddWithValue("$name", name); command.Parameters.AddWithValue("$filter", json);
            var id = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            return new CorpusMetadataSubcorpus(id, name, filter, CountMetadata(connection, filter, cancellationToken));
        }, cancellationToken);
    }

    public Task<IReadOnlyList<CorpusMetadataSubcorpus>> ListMetadataSubcorporaAsync(CancellationToken cancellationToken = default)
        => WithConnectionAsync<IReadOnlyList<CorpusMetadataSubcorpus>>(connection =>
        {
            using var command = connection.CreateCommand(); command.CommandText = "SELECT id,name,filter_json FROM metadata_subcorpora ORDER BY name COLLATE NOCASE,id;";
            var rows = new List<(long Id, string Name, CorpusMetadataFilter Filter)>();
            using (var reader = command.ExecuteReader()) while (reader.Read()) { cancellationToken.ThrowIfCancellationRequested(); rows.Add((reader.GetInt64(0), reader.GetString(1), JsonSerializer.Deserialize<CorpusMetadataFilter>(reader.GetString(2)) ?? throw new InvalidDataException(global::WordZ.Core.CoreText.Text("元数据子语料条件损坏。", "The metadata subcorpus filter is damaged.")))); }
            return rows.Select(row => new CorpusMetadataSubcorpus(row.Id, row.Name, row.Filter, CountMetadata(connection, row.Filter, cancellationToken))).ToArray();
        }, cancellationToken);

    public Task<CorpusMetadataSubcorpus?> LoadMetadataSubcorpusAsync(long id, CancellationToken cancellationToken = default)
        => WithConnectionAsync(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT name,filter_json FROM metadata_subcorpora WHERE id=$id;";
            command.Parameters.AddWithValue("$id", id);
            string name; CorpusMetadataFilter filter;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read()) return null;
                cancellationToken.ThrowIfCancellationRequested();
                name = reader.GetString(0);
                filter = JsonSerializer.Deserialize<CorpusMetadataFilter>(reader.GetString(1))
                    ?? throw new InvalidDataException(global::WordZ.Core.CoreText.Text("元数据子语料条件损坏。", "The metadata subcorpus filter is damaged."));
            }
            return new CorpusMetadataSubcorpus(id, name, filter, CountMetadata(connection, filter, cancellationToken));
        }, cancellationToken);

    public Task DeleteMetadataSubcorpusAsync(long id, CancellationToken cancellationToken = default) => WithConnectionAsync(connection =>
    { using var command = connection.CreateCommand(); command.CommandText = "DELETE FROM metadata_subcorpora WHERE id=$id;"; command.Parameters.AddWithValue("$id", id); command.ExecuteNonQuery(); return true; }, cancellationToken);

    public static void ValidateMetadataFilter(CorpusMetadataFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter); ArgumentNullException.ThrowIfNull(filter.Conditions);
        if (filter.Conditions.Count > 64) throw new ArgumentException(global::WordZ.Core.CoreText.Text("最多组合 64 条元数据条件。", "A metadata filter supports up to 64 conditions."));
        foreach (var condition in filter.Conditions)
        {
            if (condition is null || !Enum.IsDefined(condition.Operator)) throw new ArgumentException(global::WordZ.Core.CoreText.Text("元数据条件无效。", "The metadata condition is invalid."));
            ValidMetadataField(condition.Field); ValidMetadataValue(condition.Value);
            if (condition.Operator is MetadataOperator.GreaterOrEqual or MetadataOperator.LessOrEqual &&
                (!double.TryParse(condition.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)))
                throw new ArgumentException(global::WordZ.Core.CoreText.Text("年代/数值比较需要有限数字。", "Year and numeric comparisons require finite numbers."));
        }
    }
    private static string ValidMetadataField(string field)
    { ArgumentException.ThrowIfNullOrWhiteSpace(field); field = field.Trim().ToLowerInvariant(); if (field.Length > 128 || field.Contains('\0')) throw new ArgumentException(global::WordZ.Core.CoreText.Text("元数据字段过长或含无效字符。", "The metadata field is too long or contains invalid characters.")); return field; }
    private static string? ValidMetadataValue(string? value)
    { if (value?.Length > 16_384 || value?.Contains('\0') == true) throw new ArgumentException(global::WordZ.Core.CoreText.Text("元数据值过长或含无效字符。", "The metadata value is too long or contains invalid characters.")); return value; }
    private static void SetMetadata(SqliteConnection connection, SqliteTransaction transaction, long id, string field, string? value)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = value is null ? "DELETE FROM document_metadata WHERE document_id=$id AND field=$field;" : "INSERT INTO document_metadata(document_id,field,value,numeric_value) VALUES($id,$field,$value,$number) ON CONFLICT(document_id,field) DO UPDATE SET value=excluded.value,numeric_value=excluded.numeric_value;";
        command.Parameters.AddWithValue("$id", id); command.Parameters.AddWithValue("$field", field);
        if (value is not null)
        {
            command.Parameters.AddWithValue("$value", value);
            command.Parameters.AddWithValue("$number", double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : DBNull.Value);
        }
        command.ExecuteNonQuery();
    }
}
