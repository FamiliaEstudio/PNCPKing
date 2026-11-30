using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.IO;

internal static class Measurements
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Init(nint db, nint error, nint api);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Trace(uint mask, nint context, nint statement, nint details);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_auto_extension(Init init);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_trace_v2(nint db, uint mask, Trace callback, nint context);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_stmt_readonly(nint statement);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern nint sqlite3_db_filename(nint db, [MarshalAs(UnmanagedType.LPStr)] string schema);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_db_status(nint db, int op, out int current, out int high, int reset);
    [StructLayout(LayoutKind.Sequential)]
    internal struct Io { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
    [DllImport("kernel32", SetLastError = true)] private static extern bool GetProcessIoCounters(nint handle, out Io io);
    private static readonly Init Initialize = Open;
    private static readonly Trace Callback = Statement;
    private static string _main = "";
    private static readonly ConcurrentDictionary<nint, bool> Connections = new();
    private static long _reads, _writes, _hits, _misses, _pageWrites, _other;
    public static void Install(string main)
    {
        _main = Path.GetFullPath(main);
        if (sqlite3_auto_extension(Initialize) != 0) throw new InvalidOperationException("SQLite trace registration failed");
    }
    private static int Open(nint db, nint error, nint api)
    {
        var path = Marshal.PtrToStringUTF8(sqlite3_db_filename(db, "main"));
        Connections[db] = !string.IsNullOrEmpty(path) && string.Equals(Path.GetFullPath(path), _main, StringComparison.OrdinalIgnoreCase);
        return sqlite3_trace_v2(db, 1 | 2 | 8, Callback, db);
    }
    private static int Statement(uint mask, nint db, nint stmt, nint details)
    {
        if (Connections.TryGetValue(db, out var main) && main)
        {
            if (mask == 1)
            {
                if (sqlite3_stmt_readonly(stmt) != 0) Interlocked.Increment(ref _reads);
                else Interlocked.Increment(ref _writes);
            }
            if (mask == 2 || mask == 8)
            {
                sqlite3_db_status(db, 7, out var hits, out _, 1);
                sqlite3_db_status(db, 8, out var misses, out _, 1);
                sqlite3_db_status(db, 9, out var writes, out _, 1);
                Interlocked.Add(ref _hits, hits); Interlocked.Add(ref _misses, misses); Interlocked.Add(ref _pageWrites, writes);
            }
        }
        else if (mask == 1) Interlocked.Increment(ref _other);
        if (mask == 8) Connections.TryRemove(db, out _);
        return 0;
    }
    public static long[] Sql() => [_reads, _writes, _hits, _misses, _pageWrites, _other];
    public static long[] Delta(long[] after, long[] before) => after.Zip(before, (a,b) => a - b).ToArray();
    public static long[] ProcessIo(Process p)
    {
        if (!GetProcessIoCounters(p.Handle, out var io)) throw new System.ComponentModel.Win32Exception();
        return [(long)io.ReadOps, (long)io.WriteOps, (long)io.ReadBytes, (long)io.WriteBytes];
    }
}
