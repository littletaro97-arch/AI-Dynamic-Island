using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace YoyoClawCompanion.Services;

// Open existing databases READONLY; no schema, journal or persistent connection changes.
internal sealed class ReadOnlySqlite : IDisposable
{
    private nint db;
    internal (uint Volume, ulong Index) Identity { get; }
    internal ReadOnlySqlite(string path)
    {
        using (var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (!GetFileInformationByHandle(file, out var information)) throw new IOException("Cannot identify readonly database", Marshal.GetLastWin32Error());
            Identity = (information.Volume, ((ulong)information.IndexHigh << 32) | information.IndexLow);
        }
        var error = sqlite3_open_v2(path, out db, 1 | 0x40, 0);
        if (error != 0) { Dispose(); throw new InvalidOperationException("SQLite readonly open failed: " + error); }
        sqlite3_busy_timeout(db, 100);
    }
    internal List<string?[]> Query(string sql, params object?[] parameters)
    {
        var rows = new List<string?[]>();
        ReadRows(sql, row =>
        {
            var values = new string?[row.Count];
            for (var i = 0; i < values.Length; i++) values[i] = row.String(i);
            rows.Add(values);
        }, parameters);
        return rows;
    }
    // Row values are only valid during the callback. Unchanged large JSON columns
    // can stay in SQLite rather than being copied into fresh .NET strings.
    internal void ReadRows(string sql, Action<Row> visit, params object?[] parameters)
    {
        var error = sqlite3_prepare_v2(db, sql, -1, out var statement, 0);
        if (error != 0)
        {
            if (statement != 0) sqlite3_finalize(statement);
            throw new InvalidOperationException("SQLite readonly query incompatible: " + error);
        }
        try
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                var bind = parameters[i] switch
                {
                    null => sqlite3_bind_null(statement, i + 1),
                    string text => sqlite3_bind_text(statement, i + 1, text, -1, -1),
                    long value => sqlite3_bind_int64(statement, i + 1, value),
                    int value => sqlite3_bind_int64(statement, i + 1, value),
                    _ => throw new ArgumentException("Unsupported readonly SQLite parameter")
                };
                if (bind != 0) throw new InvalidOperationException("SQLite readonly bind failed: " + bind);
            }
            int code;
            while ((code = sqlite3_step(statement)) == 100) visit(new Row(statement));
            if (code != 101) throw new InvalidOperationException("SQLite readonly query unavailable: " + code);
        }
        finally { sqlite3_finalize(statement); }
    }
    internal readonly struct Row(nint statement)
    {
        internal int Count => sqlite3_column_count(statement);
        internal string? String(int column) => Marshal.PtrToStringUTF8(sqlite3_column_text(statement, column));
        internal long Integer(int column) => sqlite3_column_int64(statement, column);
    }
    public void Dispose() { if (db != 0) { sqlite3_close(db); db = 0; } }
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(nint db);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_busy_timeout(nint db, int ms);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out nint statement, nint tail);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_int64(nint statement, int index, long value);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_text(nint statement, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int bytes, nint destructor);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_null(nint statement, int index);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(nint statement);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(nint statement);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_count(nint statement);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern nint sqlite3_column_text(nint statement, int column);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern long sqlite3_column_int64(nint statement, int column);
    [StructLayout(LayoutKind.Sequential)] private struct FileInformation
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}
