using System.Runtime.InteropServices;

namespace MyDBMS.WinForms.Interop;

internal static class NativeMethods
{
    private const string LibraryName = "MyDBMS.Native.dll";

    [DllImport(LibraryName, EntryPoint = "mdb_create", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Create(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        out IntPtr database);

    [DllImport(LibraryName, EntryPoint = "mdb_open", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Open(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        out IntPtr database);

    [DllImport(LibraryName, EntryPoint = "mdb_close", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Close(IntPtr database);

    [DllImport(LibraryName, EntryPoint = "mdb_create_table", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int CreateTable(
        SafeDatabaseHandle database,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string schemaJson);

    [DllImport(LibraryName, EntryPoint = "mdb_list_tables", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ListTables(SafeDatabaseHandle database, IntPtr buffer, int capacityBytes, out int requiredBytes);

    [DllImport(LibraryName, EntryPoint = "mdb_get_table_schema", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int GetTableSchema(
        SafeDatabaseHandle database,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tableName,
        IntPtr buffer,
        int capacityBytes,
        out int requiredBytes);

    [DllImport(LibraryName, EntryPoint = "mdb_scan_table", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ScanTable(
        SafeDatabaseHandle database,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tableName,
        IntPtr buffer,
        int capacityBytes,
        out int requiredBytes);

    [DllImport(LibraryName, EntryPoint = "mdb_insert_record", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int InsertRecord(
        SafeDatabaseHandle database,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tableName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string recordJson);

    [DllImport(LibraryName, EntryPoint = "mdb_update_record", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int UpdateRecord(
        SafeDatabaseHandle database,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tableName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string recordId,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string valuesJson);

    [DllImport(LibraryName, EntryPoint = "mdb_delete_record", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int DeleteRecord(
        SafeDatabaseHandle database,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tableName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string recordId);

    [DllImport(LibraryName, EntryPoint = "mdb_begin", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Begin(SafeDatabaseHandle database, int isolationLevel);

    [DllImport(LibraryName, EntryPoint = "mdb_commit", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Commit(SafeDatabaseHandle database);

    [DllImport(LibraryName, EntryPoint = "mdb_rollback", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Rollback(SafeDatabaseHandle database);

    [DllImport(LibraryName, EntryPoint = "mdb_get_transaction_state", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int GetTransactionState(SafeDatabaseHandle database, IntPtr buffer, int capacityBytes, out int requiredBytes);

    [DllImport(LibraryName, EntryPoint = "mdb_create_index", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int CreateIndex(SafeDatabaseHandle database,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tableName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string columnName,
        int indexType, int uniqueIndex);

    [DllImport(LibraryName, EntryPoint = "mdb_index_lookup", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int IndexLookup(SafeDatabaseHandle database,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tableName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string columnName,
        int indexType,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string valueJson,
        IntPtr buffer, int capacityBytes, out int requiredBytes);

    [DllImport(LibraryName, EntryPoint = "mdb_list_indexes", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ListIndexes(SafeDatabaseHandle database, IntPtr buffer, int capacityBytes, out int requiredBytes);

    [DllImport(LibraryName, EntryPoint = "mdb_benchmark_indexes", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int BenchmarkIndexes(SafeDatabaseHandle database,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tableName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string columnName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string valueJson,
        int iterations, IntPtr buffer, int capacityBytes, out int requiredBytes);

    [DllImport(LibraryName, EntryPoint = "mdb_get_snapshot_id", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int GetSnapshotId(SafeDatabaseHandle database, out ulong snapshotId);

    [DllImport(LibraryName, EntryPoint = "mdb_scan_table_snapshot", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ScanTableSnapshot(SafeDatabaseHandle database,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tableName,
        ulong snapshotId, IntPtr buffer, int capacityBytes, out int requiredBytes);

    [DllImport(LibraryName, EntryPoint = "mdb_scheduler_submit", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int SchedulerSubmit(SafeDatabaseHandle database,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string taskId,
        long deadlineUnixMs, int priority, long estimatedExecutionMs);

    [DllImport(LibraryName, EntryPoint = "mdb_scheduler_dispatch_next", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int SchedulerDispatchNext(SafeDatabaseHandle database, IntPtr buffer, int capacityBytes, out int requiredBytes);

    [DllImport(LibraryName, EntryPoint = "mdb_scheduler_get_stats", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int SchedulerGetStats(SafeDatabaseHandle database, IntPtr buffer, int capacityBytes, out int requiredBytes);

    [DllImport(LibraryName, EntryPoint = "mdb_get_diagnostics", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int GetDiagnostics(SafeDatabaseHandle database, IntPtr buffer, int capacityBytes, out int requiredBytes);

    [DllImport(LibraryName, EntryPoint = "mdb_get_last_error", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int GetLastError(IntPtr database, IntPtr buffer, int capacityBytes, out int requiredBytes);
}
