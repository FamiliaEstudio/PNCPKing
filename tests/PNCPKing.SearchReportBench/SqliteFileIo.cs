using System.Runtime.InteropServices;

// Test process only. Counters use the public Win32 VFS system-call interface, shared by DB/WAL/SHM.
// Includes SQLite calls reaching ReadFile / WriteFile. Memory-mapped reads are reported separately by the pager.
internal static class SqliteFileIo
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Vfs
    {
        public int Version, FileSize, PathSize;
        public nint Next, Name, AppData, Open, Delete, Access, FullPath, DlOpen, DlError, DlSym, DlClose,
            Random, Sleep, Time, LastError, Time64, SetCall, GetCall, NextCall;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint Get(nint vfs, [MarshalAs(UnmanagedType.LPStr)] string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Set(nint vfs, [MarshalAs(UnmanagedType.LPStr)] string name, nint callback);
    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError=true)]
    private delegate int FileCall(nint handle,nint buffer,uint bytes,nint transferred,nint overlapped);
    [DllImport("e_sqlite3", CallingConvention=CallingConvention.Cdecl)] private static extern nint sqlite3_vfs_find(nint name);
    private static FileCall? _read, _write;
    private static readonly FileCall ReadCounter = (a,b,c,d,e) => Count(_read!,false,a,b,c,d,e);
    private static readonly FileCall WriteCounter = (a,b,c,d,e) => Count(_write!,true,a,b,c,d,e);
    private static long _reads, _writes, _readBytes, _writeBytes;
    private static int Count(FileCall call,bool write,nint h,nint b,uint n,nint done,nint ov)
    {
        var ok=call(h,b,n,done,ov);
        var error=Marshal.GetLastPInvokeError();
        var count=ok!=0 && done!=0 ? (uint)Marshal.ReadInt32(done) : 0;
        if (write) { Interlocked.Increment(ref _writes); Interlocked.Add(ref _writeBytes,count); }
        else { Interlocked.Increment(ref _reads); Interlocked.Add(ref _readBytes,count); }
        Marshal.SetLastPInvokeError(error);
        return ok;
    }
    public static void Install()
    {
        var v=sqlite3_vfs_find(0);
        var api=Marshal.PtrToStructure<Vfs>(v);
        if(api.Version<3 || api.SetCall==0 || api.GetCall==0) throw new InvalidOperationException("Contadores VFS indisponíveis.");
        var get=Marshal.GetDelegateForFunctionPointer<Get>(api.GetCall);
        var set=Marshal.GetDelegateForFunctionPointer<Set>(api.SetCall);
        _read=Marshal.GetDelegateForFunctionPointer<FileCall>(get(v,"ReadFile"));
        _write=Marshal.GetDelegateForFunctionPointer<FileCall>(get(v,"WriteFile"));
        if(set(v,"ReadFile",Marshal.GetFunctionPointerForDelegate(ReadCounter))!=0 ||
           set(v,"WriteFile",Marshal.GetFunctionPointerForDelegate(WriteCounter))!=0) throw new InvalidOperationException("Falha ao registrar contadores VFS.");
    }
    public static long[] Values() => [_reads,_writes,_readBytes,_writeBytes];
}
