using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using WordZ.Core.Analysis;

namespace WordZ.Core.Storage;

internal static unsafe class SqlitePostingWriter
{
    private const int BatchSize = 128;
    private const string InsertSql = "INSERT INTO token_postings(document_id,term,token_index,start,length,sentence_index,headword,pos,annotation_end) VALUES(?,?,?,?,?,?,?,?,?)";

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct TextRange(int Start, int Length);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Posting(TextRange Term, TextRange Head, TextRange Pos, int Index, int Start,
        int Length, int Sentence, int Annotation, int HasAnnotation);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SqliteApi(nint Integer, nint Text, nint Null, nint Step, nint Reset);

    private static readonly Lazy<SqliteApi?> Api = new(() => SqliteWriterModule.ReadApi(module =>
        new SqliteApi(NativeLibrary.GetExport(module, "sqlite3_bind_int"),
            NativeLibrary.GetExport(module, "sqlite3_bind_text"), NativeLibrary.GetExport(module, "sqlite3_bind_null"),
            NativeLibrary.GetExport(module, "sqlite3_step"), NativeLibrary.GetExport(module, "sqlite3_reset"))));

    private static class Rust
    {
        internal static readonly delegate* unmanaged[Cdecl]<SqliteApi*, nint, Posting*, int, byte*, int, int> Insert =
            (delegate* unmanaged[Cdecl]<SqliteApi*, nint, Posting*, int, byte*, int, int>)NativeAnalysisEngine.Export("fca_insert_postings");
    }

    internal static void Insert(SqliteConnection connection, string id, IReadOnlyList<AnalysisToken> tokens,
        AnalysisBackend backend, CancellationToken ct)
    {
        if (tokens.Count == 0) return;
        var db = connection.Handle!;
        var api = NativeAnalysisEngine.ShouldUse(backend) ? Api.Value : null;
        if (backend == AnalysisBackend.Rust && api is null)
            throw new PlatformNotSupportedException("The Rust posting writer requires the bundled SQLite provider.");
        var bytes = new ArrayBufferWriter<byte>(4096);
        Span<Posting> rows = stackalloc Posting[BatchSize];
        sqlite3_stmt? statement = null;
        try
        {
            Check(raw.sqlite3_prepare_v2(db, InsertSql, out statement));
            Check(raw.sqlite3_bind_text(statement, 1, Encoding.UTF8.GetBytes(id).AsSpan()));
            for (int first = 0; first < tokens.Count;)
            {
                ct.ThrowIfCancellationRequested();
                int count = Math.Min(tokens.Count - first, BatchSize);
                bytes.ResetWrittenCount();
                for (int i = 0; i < count; i++)
                {
                    var token = tokens[first + i];
                    var term = Encode(token.Normalized, bytes);
                    rows[i] = new(term, ReferenceEquals(token.Normalized, token.Headword) ? term : Encode(token.Headword, bytes),
                        Encode(token.Pos, bytes), first + i, token.Start, token.Length, token.SentenceIndex, token.AnnotationEnd.GetValueOrDefault(), token.AnnotationEnd.HasValue ? 1 : 0);
                }
                if (api is { } native)
                {
                    ReadOnlySpan<byte> payload = bytes.WrittenCount == 0 ? "\0"u8 : bytes.WrittenSpan;
                    fixed (Posting* p = rows)
                    fixed (byte* data = payload)
                        Check(Rust.Insert(&native, statement!.DangerousGetHandle(), p, count, data, bytes.WrittenCount));
                    GC.KeepAlive(statement);
                }
                else
                {
                    for (int i = 0; i < count; i++)
                    {
                        var row = rows[i];
                        const int col = 2;
                        Bind(col, row.Term);
                        Check(raw.sqlite3_bind_int(statement!, col + 1, row.Index));
                        Check(raw.sqlite3_bind_int(statement!, col + 2, row.Start));
                        Check(raw.sqlite3_bind_int(statement!, col + 3, row.Length));
                        Check(raw.sqlite3_bind_int(statement!, col + 4, row.Sentence));
                        Bind(col + 5, row.Head);
                        Bind(col + 6, row.Pos);
                        Check(row.HasAnnotation == 0 ? raw.sqlite3_bind_null(statement!, col + 7) : raw.sqlite3_bind_int(statement!, col + 7, row.Annotation));
                        Check(raw.sqlite3_step(statement!));
                        Check(raw.sqlite3_reset(statement!));
                    }
                }
                first += count;
            }
        }
        finally { statement?.Dispose(); }

        void Bind(int col, TextRange value)
        {
            if (value.Length == 0) Check(raw.sqlite3_bind_text(statement!, col, ""));
            else Check(value.Length < 0 ? raw.sqlite3_bind_null(statement!, col) :
                raw.sqlite3_bind_text(statement!, col, bytes.WrittenSpan.Slice(value.Start, value.Length)));
        }
        void Check(int rc)
        {
            if (rc != raw.SQLITE_OK && rc != raw.SQLITE_DONE) SqliteException.ThrowExceptionForRC(rc, db);
        }
    }

    private static TextRange Encode(string? text, ArrayBufferWriter<byte> bytes)
    {
        if (text is null) return new(0, -1);
        int start = bytes.WrittenCount;
        int length = Encoding.UTF8.GetBytes(text, bytes.GetSpan(Encoding.UTF8.GetMaxByteCount(text.Length)));
        bytes.Advance(length);
        return new(start, length);
    }
}
