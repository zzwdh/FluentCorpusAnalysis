using System.Runtime.InteropServices;
using SQLitePCL;

namespace WordZ.Core.Storage;

internal static unsafe class SqliteWriterModule
{
    // SQLite statements may only be passed to the module that allocated them.
    internal static T? ReadApi<T>(Func<nint, T> read) where T : struct
    {
        if (raw.GetNativeLibraryName() != "e_sqlite3" ||
            !NativeLibrary.TryLoad("e_sqlite3", typeof(SQLite3Provider_e_sqlite3).Assembly, null, out var module)) return null;
        try
        {
            var version = (delegate* unmanaged[Cdecl]<byte*>)NativeLibrary.GetExport(module, "sqlite3_libversion");
            fixed (byte* provider = raw.sqlite3_libversion())
                if (version() != provider) return null;
            return read(module);
        }
        finally { NativeLibrary.Free(module); } // SQLitePCL retains its own module reference.
    }
}
