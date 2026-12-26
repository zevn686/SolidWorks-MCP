using System.Runtime.InteropServices;
using static SolidWorksMcp.SolidWorksSession;

namespace SolidWorksMcp;

// SOLIDWORKS 2024 stores its Toolbox catalog in SQLite. Use the Windows
// provider in read-only mode. No SQL, file paths or identifiers from the caller.
internal sealed class ToolboxDatabase : IDisposable
{
    internal sealed class Row() : Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        public bool Enabled => !TryGetValue("enabled", out var value) || value == "1";
    }

    private const string Lib = "winsqlite3.dll";
    [DllImport(Lib)] private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
    [DllImport(Lib)] private static extern int sqlite3_close(nint db);
    [DllImport(Lib)] private static extern nint sqlite3_errmsg(nint db);
    [DllImport(Lib)] private static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out nint statement, nint tail);
    [DllImport(Lib)] private static extern int sqlite3_step(nint statement);
    [DllImport(Lib)] private static extern int sqlite3_column_count(nint statement);
    [DllImport(Lib)] private static extern nint sqlite3_column_name(nint statement, int index);
    [DllImport(Lib)] private static extern nint sqlite3_column_text(nint statement, int index);
    [DllImport(Lib)] private static extern int sqlite3_finalize(nint statement);

    private nint db;
    private InvalidOperationException Error() =>
        new("Cannot read the SOLIDWORKS Toolbox catalog: " + Marshal.PtrToStringUTF8(sqlite3_errmsg(db)));

    internal ToolboxDatabase(string path)
    {
        const int readOnly = 1;
        if (sqlite3_open_v2(path, out db, readOnly, 0) != 0)
        {
            var error = Error();
            Dispose();
            throw error;
        }
    }

    internal IEnumerable<Row> Rows(string table)
    {
        RequireDesign(table.Length > 0 && table.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'),
            "Invalid Toolbox catalog table: " + table);
        if (sqlite3_prepare_v2(db, $"SELECT * FROM [{table}]", -1, out var query, 0) != 0) throw Error();
        try
        {
            var fields = Enumerable.Range(0, sqlite3_column_count(query))
                .Select(i => Marshal.PtrToStringUTF8(sqlite3_column_name(query, i))!).ToArray();
            int status;
            while ((status = sqlite3_step(query)) == 100) // SQLITE_ROW
            {
                var row = new Row();
                for (int i = 0; i < fields.Length; i++)
                    row[fields[i]] = Marshal.PtrToStringUTF8(sqlite3_column_text(query, i)) ?? "";
                if (row.Enabled) yield return row;
            }
            if (status != 101) throw Error(); // SQLITE_DONE
        }
        finally { sqlite3_finalize(query); }
    }

    public void Dispose()
    {
        if (db != 0) sqlite3_close(db);
        db = 0;
    }
}
