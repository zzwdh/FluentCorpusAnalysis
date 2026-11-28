using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using WordZ.Core.Analysis;

namespace WordZ.Core.Storage;

internal sealed unsafe class SqliteFrequencyWriter : IDisposable
{
    private const int BatchSize = 256;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FrequencyRow(int Offset, int Bytes, long Frequency, long Sentences, int Include);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SqliteApi(nint Blob, nint Integer, nint Step, nint Reset);

    private static readonly Lazy<SqliteApi?> Api = new(() => SqliteWriterModule.ReadApi(module =>
        new SqliteApi(NativeLibrary.GetExport(module, "sqlite3_bind_blob"), NativeLibrary.GetExport(module, "sqlite3_bind_int64"),
            NativeLibrary.GetExport(module, "sqlite3_step"), NativeLibrary.GetExport(module, "sqlite3_reset"))));

    private static class Rust
    {
        internal static readonly delegate* unmanaged[Cdecl]<SqliteApi*, nint, FrequencyRow*, int, byte*, int, int> Merge =
            (delegate* unmanaged[Cdecl]<SqliteApi*, nint, FrequencyRow*, int, byte*, int, int>)NativeAnalysisEngine.Export("fca_merge_frequency_batch");
    }

    private readonly sqlite3 _db;
    private readonly sqlite3_stmt _statement;
    private readonly SqliteApi _api;
    private readonly FrequencyRow[] _rows = new FrequencyRow[BatchSize];
    private readonly ArrayBufferWriter<byte> _keys = new(8192);
    private int _count;

    private SqliteFrequencyWriter(sqlite3 db, sqlite3_stmt statement, SqliteApi api)
    {
        _db = db;
        _statement = statement;
        _api = api;
    }

    internal static SqliteFrequencyWriter? TryCreate(SqliteConnection connection, string sql)
    {
        if (Api.Value is not { } api) return null;
        var db = connection.Handle!;
        int rc = raw.sqlite3_prepare_v2(db, sql, out var statement);
        if (rc == raw.SQLITE_OK) return new(db, statement, api);
        statement?.Dispose();
        SqliteException.ThrowExceptionForRC(rc, db);
        throw new InvalidOperationException("Failed to prepare the frequency merge.");
    }

    internal void Append(string word, long frequency, long sentences, bool include, CancellationToken ct)
    {
        int length = checked(word.Length * sizeof(char));
        if (_keys.WrittenCount > Array.MaxLength - length) Flush(ct);
        Span<byte> target = _keys.GetSpan(length)[..length];
        var source = MemoryMarshal.Cast<char, ushort>(word.AsSpan());
        if (BitConverter.IsLittleEndian)
            BinaryPrimitives.ReverseEndianness(source, MemoryMarshal.Cast<byte, ushort>(target));
        else
            MemoryMarshal.AsBytes(source).CopyTo(target);
        _rows[_count++] = new(_keys.WrittenCount, length, frequency, sentences, include ? 1 : 0);
        _keys.Advance(length);
        if (_count == BatchSize) Flush(ct);
    }

    internal void Flush(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_count == 0) return;
        var api = _api;
        ReadOnlySpan<byte> bytes = _keys.WrittenCount == 0 ? "\0"u8 : _keys.WrittenSpan;
        int rc;
        fixed (FrequencyRow* rows = _rows)
        fixed (byte* keys = bytes)
            rc = Rust.Merge(&api, _statement.DangerousGetHandle(), rows, _count, keys, _keys.WrittenCount);
        GC.KeepAlive(_statement);
        ct.ThrowIfCancellationRequested();
        if (rc != raw.SQLITE_OK) SqliteException.ThrowExceptionForRC(rc, _db);
        _count = 0;
        _keys.ResetWrittenCount();
    }

    public void Dispose() => _statement.Dispose();
}
