using System.Collections;
using System.Globalization;
using Microsoft.Data.Sqlite;
using WordZ.Core.Storage;

namespace WordZ.Core.Analysis;

public enum FrequencyOrder { Rank, Word, Frequency, SentenceRange, DocumentRange }

public interface IDiskFrequencyRows : IReadOnlyList<CorpusFrequencyRow>
{
    IReadOnlyList<LexicalMember> Members(string group);
    int[] FindRanks(FrequencyOrder order, bool descending, CultureInfo culture, Func<CorpusFrequencyRow, bool>? include);
}

public sealed partial class TextAnalysisService
{
    // Bulk counting avoids filling the persistent postings cache as a side effect of one large frequency query.
    public CorpusProfile AnalyzeDiskCorpus(FileCorpusSnapshot sources, TokenizationOptions options, double scale, int segment,
        int minFrequency, int minRange, bool sentenceRange, CancellationToken ct = default)
    {
        if (!double.IsFinite(scale) || scale <= 0 || scale > 1e9) throw new ArgumentOutOfRangeException(nameof(scale));
        if (segment is < 1 or > 1_000_000) throw new ArgumentOutOfRangeException(nameof(segment));
        var prepared = PrepareTokenization(options with { UsePersistentIndex = false });
        var include = CandidateFilter(prepared);
        ct.ThrowIfCancellationRequested();
        var db = new SqliteConnection("Data Source=;Pooling=False");
        try
        {
            db.Open();
            using var interrupt = ct.Register(() => SQLitePCL.raw.sqlite3_interrupt(db.Handle!));
            using var setup = db.CreateCommand();
            setup.CommandText = "PRAGMA temp_store=FILE; PRAGMA cache_size=-4096; CREATE TABLE counts(w BLOB PRIMARY KEY,f INTEGER,s INTEGER,d INTEGER,inc INTEGER) WITHOUT ROWID;";
            bool details = prepared.Grouping != LexicalGrouping.Surface || prepared.LemmatizeEnglish || prepared.ReadPosTags || prepared.HeadwordMap is { Count: > 0 };
            if (details) setup.CommandText += "CREATE TABLE members(g BLOB,s BLOB,h BLOB,p TEXT,n INTEGER,f INTEGER,d INTEGER, UNIQUE(g,s,h,p,n));";
            setup.ExecuteNonQuery();
            long total = 0, sentences = 0, segments = 0, segmentTypes = 0;
            using (var tx = db.BeginTransaction())
            using (var write = db.CreateCommand())
            {
                write.Transaction = tx;
                write.CommandText = "INSERT INTO counts VALUES($w,$f,$s,1,$i) ON CONFLICT(w) DO UPDATE SET f=f+excluded.f,s=s+excluded.s,d=d+1";
                bool native = NativeAnalysisEngine.ShouldUse(ExecutionOptions.AnalysisBackend);
                using var bulk = native ? SqliteFrequencyWriter.TryCreate(db, write.CommandText) : null;
                var word = write.Parameters.Add("$w", SqliteType.Blob);
                var freq = write.Parameters.Add("$f", SqliteType.Integer);
                var range = write.Parameters.Add("$s", SqliteType.Integer);
                var kept = write.Parameters.Add("$i", SqliteType.Integer);
                if (bulk is null) write.Prepare();
                void Add(string key, long f, long s)
                {
                    ct.ThrowIfCancellationRequested();
                    bool keep = include(key);
                    if (bulk is not null) { bulk.Append(key, f, s, keep, ct); return; }
                    word.Value = DiskWordKey(key); freq.Value = f; range.Value = s; kept.Value = keep ? 1 : 0;
                    write.ExecuteNonQuery();
                }
                using var member = db.CreateCommand(); member.Transaction = tx;
                if (details)
                {
                    member.CommandText = "INSERT INTO members VALUES($g,$s,$h,$p,$n,$f,1) ON CONFLICT(g,s,h,p,n) DO UPDATE SET f=f+excluded.f,d=d+1";
                    foreach (var col in new[] {"$g","$s","$h"}) member.Parameters.Add(col, SqliteType.Blob);
                    member.Parameters.Add("$p", SqliteType.Text); member.Parameters.Add("$n", SqliteType.Integer); member.Parameters.Add("$f", SqliteType.Integer);
                    member.Prepare();
                }
                using var scope = ExecutionOptions.EnterWorkerScope?.Invoke();
                for (int index = 0; index < sources.Count; index++)
                {
                    ct.ThrowIfCancellationRequested();
                    var doc = sources.Read(index, ct);
                    if (details)
                    {
                        foreach (var row in LexicalMembers([doc], prepared, ct))
                        {
                            ct.ThrowIfCancellationRequested();
                            member.Parameters[0].Value = DiskWordKey(row.Group); member.Parameters[1].Value = DiskWordKey(row.Surface);
                            member.Parameters[2].Value = DiskWordKey(row.Headword); member.Parameters[3].Value = row.Pos ?? "";
                            member.Parameters[4].Value = row.Pos is null ? 1 : 0; member.Parameters[5].Value = row.Frequency;
                            member.ExecuteNonQuery();
                        }
                    }
                    if (native)
                    {
                        var part = CountNativeDocument(doc, prepared, segment, false, ct);
                        total += part.Tokens; sentences += part.Summary.Sentences;
                        segments += part.Summary.Segments; segmentTypes += part.Summary.SegmentTypeSum;
                        for (int i = 0; i < part.Words.Length; i++) Add(part.Words[i], part.Counts[i].Frequency, part.Counts[i].SentenceRange);
                    }
                    else
                    {
                        var part = AnalyzeDocumentProfile(doc, prepared, segment, ct);
                        total += part.Tokens; sentences += part.Sentences; segments += part.Segments; segmentTypes += part.SegmentTypes;
                        foreach (var (key, counts) in part.Words) Add(key, counts.Frequency, counts.SentenceRange);
                    }
                }
                bulk?.Flush(ct);
                ct.ThrowIfCancellationRequested(); tx.Commit();
            }
            setup.CommandText = "SELECT COUNT(*),COALESCE(SUM(inc),0),COALESCE(SUM(inc*f),0) FROM counts";
            int types, includedTypes; long includedTokens;
            using (var reader = setup.ExecuteReader())
            {
                reader.Read(); types = reader.GetInt32(0); includedTypes = reader.GetInt32(1); includedTokens = reader.GetInt64(2);
            }
            setup.CommandText = "CREATE TABLE ranked(w BLOB,f INTEGER,s INTEGER,d INTEGER); INSERT INTO ranked SELECT w,f,s,d FROM counts WHERE inc=1 AND f >= $freq AND " +
                (sentenceRange ? "s" : "d") + " >= $range ORDER BY f DESC, w ASC; DROP TABLE counts;";
            setup.Parameters.AddWithValue("$freq", minFrequency); setup.Parameters.AddWithValue("$range", minRange);
            setup.ExecuteNonQuery(); ct.ThrowIfCancellationRequested();
            setup.CommandText = "SELECT COUNT(*) FROM ranked";
            int count = Convert.ToInt32(setup.ExecuteScalar());
            var overview = new CorpusOverview(total, types, total == 0 ? 0 : (double)types / total,
                segments == 0 ? null : (double)segmentTypes / segments / segment, sentences, sources.Count, segment, segments, includedTokens, includedTypes);
            return new(new DiskProfileRows(db, count, scale, total, sentences, details), overview, scale);
        }
        catch { db.Dispose(); ct.ThrowIfCancellationRequested(); throw; }
    }

    // Big-endian UTF-16 gives SQLite BLOB comparison the exact StringComparer.Ordinal ordering.
    private static byte[] DiskWordKey(string word)
    {
        var bytes = new byte[checked(word.Length * 2)];
        for (int i = 0; i < word.Length; i++) { bytes[i * 2] = (byte)(word[i] >> 8); bytes[i * 2 + 1] = (byte)word[i]; }
        return bytes;
    }

    private sealed class DiskProfileRows(SqliteConnection database, int count, double scale, long tokens, long sentences, bool details)
        : IDiskFrequencyRows
    {
        private const int PageSize = 256;
        private int _start = -PageSize;
        private CorpusFrequencyRow[] _page = [];
        public IReadOnlyList<LexicalMember> Members(string group)
        {
            if (!details) return [];
            lock (database)
            {
                using var command = database.CreateCommand();
                command.CommandText = "SELECT s,h,p,n,f,d FROM members WHERE g=$g ORDER BY f DESC,s,rowid";
                command.Parameters.AddWithValue("$g", DiskWordKey(group));
                var rows = new List<LexicalMember>();
                using var reader = command.ExecuteReader();
                while (reader.Read()) rows.Add(new(group, DecodeWord((byte[])reader[0]), DecodeWord((byte[])reader[1]), reader.GetInt32(3) == 1 ? null : reader.GetString(2), reader.GetInt64(4), reader.GetInt32(5)));
                return rows;
            }
        }
        private static string DecodeWord(byte[] bytes) => string.Create(bytes.Length / 2, bytes, static (chars, b) =>
        {
            for (int i = 0; i < chars.Length; i++) chars[i] = (char)((b[2*i] << 8) | b[2*i+1]);
        });
        public int[] FindRanks(FrequencyOrder order, bool descending, CultureInfo culture, Func<CorpusFrequencyRow, bool>? include)
        {
            lock (database)
            {
                var field = order switch
                {
                    FrequencyOrder.Word => "display_word(w) COLLATE display_order",
                    FrequencyOrder.Frequency => "f",
                    FrequencyOrder.SentenceRange => "s",
                    FrequencyOrder.DocumentRange => "d",
                    _ => "rowid"
                };
                if (order == FrequencyOrder.Word)
                {
                    database.CreateFunction<byte[], string>("display_word", DecodeWord, isDeterministic: true);
                    database.CreateCollation("display_order", (a, b) => culture.CompareInfo.Compare(a, b, CompareOptions.IgnoreCase));
                }
                using var query = database.CreateCommand();
                query.CommandText = "SELECT " + (include is null ? "rowid" : "rowid,w,f,s,d") +
                    " FROM ranked ORDER BY " + field + (descending ? " DESC" : " ASC") + ",rowid ASC";
                var ranks = new List<int>(include is null ? count : Math.Min(count, 1024));
                using var reader = query.ExecuteReader();
                while (reader.Read())
                {
                    int rank = reader.GetInt32(0);
                    if (include is null || include(ReadProfile(reader))) ranks.Add(rank - 1);
                }
                return ranks.ToArray();
            }
        }

        private CorpusFrequencyRow ReadProfile(SqliteDataReader reader)
        {
            long frequency = reader.GetInt64(2), sentenceRange = reader.GetInt64(3);
            return new(reader.GetInt32(0), DecodeWord((byte[])reader[1]), frequency,
                tokens == 0 ? 0 : frequency / (double)tokens * scale, sentenceRange,
                sentences == 0 ? 0 : sentenceRange / (double)sentences * scale, reader.GetInt32(4));
        }

        public int Count => count;
        public CorpusFrequencyRow this[int index]
        {
            get
            {
                if ((uint)index >= (uint)count) throw new ArgumentOutOfRangeException(nameof(index));
                lock (database)
                {
                    int start = index / PageSize * PageSize;
                    if (start != _start)
                    {
                        using var query = database.CreateCommand();
                        query.CommandText = "SELECT rowid,w,f,s,d FROM ranked WHERE rowid BETWEEN $a AND $b ORDER BY rowid";
                        query.Parameters.AddWithValue("$a", (long)start + 1); query.Parameters.AddWithValue("$b", (long)start + PageSize);
                        using var reader = query.ExecuteReader();
                        var page = new CorpusFrequencyRow[Math.Min(PageSize, count - start)];
                        int j = 0;
                        while (reader.Read())
                            page[j++] = ReadProfile(reader);
                        _page = page; _start = start;
                    }
                    return _page[index - _start];
                }
            }
        }
        public IEnumerator<CorpusFrequencyRow> GetEnumerator() { for (int i = 0; i < count; i++) yield return this[i]; }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
