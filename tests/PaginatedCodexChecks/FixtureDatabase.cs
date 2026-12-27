using System.Runtime.InteropServices;

// Only creates synthetic databases under the caller's fixture directory.
internal sealed class FixtureDatabase : IDisposable
{
    private nint db;
    internal FixtureDatabase(string path)
    {
        if (sqlite3_open_v2(path, out db, 2 | 4, 0) != 0) throw new Exception("Fixture open failed");
    }
    internal void Execute(string sql, params object[] values)
    {
        if (sqlite3_prepare_v2(db, sql, -1, out var statement, 0) != 0) throw new Exception("Fixture prepare failed: " + sql);
        try
        {
            for (int i = 0; i < values.Length; i++)
            {
                int error = values[i] is string text ? sqlite3_bind_text(statement, i + 1, text, -1, -1)
                    : sqlite3_bind_int64(statement, i + 1, Convert.ToInt64(values[i]));
                if (error != 0) throw new Exception("Fixture bind failed");
            }
            var code = sqlite3_step(statement);
            while (code == 100) code = sqlite3_step(statement);
            if (code != 101) throw new Exception("Fixture write failed: " + code);
        }
        finally { sqlite3_finalize(statement); }
    }
    public void Dispose() { if (db != 0) sqlite3_close(db); db = 0; }
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(nint db);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out nint statement, nint tail);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_text(nint statement, int column, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int bytes, nint destructor);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_int64(nint statement, int column, long value);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(nint statement);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(nint statement);
}
