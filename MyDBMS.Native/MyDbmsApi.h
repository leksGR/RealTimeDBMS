#pragma once

#ifdef _WIN32
  #ifdef MYDBMS_NATIVE_EXPORTS
    #define MYDBMS_API __declspec(dllexport)
  #else
    #define MYDBMS_API __declspec(dllimport)
  #endif
  #define MDB_CALL __cdecl
#else
  #define MYDBMS_API
  #define MDB_CALL
#endif

#include <cstdint>

extern "C" {
    using MDB_HANDLE = void*;

    enum MDB_STATUS : int {
        MDB_OK = 0,
        MDB_INVALID_ARGUMENT = 1,
        MDB_IO_ERROR = 2,
        MDB_INVALID_FILE = 3,
        MDB_NOT_FOUND = 4,
        MDB_BUFFER_TOO_SMALL = 5,
        MDB_ALREADY_EXISTS = 6,
        MDB_CORRUPT_FILE = 7,
        MDB_INTERNAL_ERROR = 8,
        MDB_VALIDATION_ERROR = 9,
        MDB_UNSUPPORTED = 10
    };

    // path is UTF-8. Existing MyDBMS file header/page layout is preserved.
    MYDBMS_API int MDB_CALL mdb_create(const char* path_utf8, MDB_HANDLE* out_database);
    MYDBMS_API int MDB_CALL mdb_open(const char* path_utf8, MDB_HANDLE* out_database);
    MYDBMS_API int MDB_CALL mdb_close(MDB_HANDLE database);

    // JSON arguments/results are UTF-8. Output functions use a two-call buffer pattern:
    // call with nullptr/0 to get required bytes (including the trailing zero).
    MYDBMS_API int MDB_CALL mdb_create_table(MDB_HANDLE database, const char* table_schema_json);
    MYDBMS_API int MDB_CALL mdb_list_tables(MDB_HANDLE database, char* buffer, int capacity_bytes, int* required_bytes);
    MYDBMS_API int MDB_CALL mdb_get_table_schema(MDB_HANDLE database, const char* table_name_utf8, char* buffer, int capacity_bytes, int* required_bytes);
    MYDBMS_API int MDB_CALL mdb_scan_table(MDB_HANDLE database, const char* table_name_utf8, char* buffer, int capacity_bytes, int* required_bytes);
    MYDBMS_API int MDB_CALL mdb_insert_record(MDB_HANDLE database, const char* table_name_utf8, const char* record_json);
    MYDBMS_API int MDB_CALL mdb_update_record(MDB_HANDLE database, const char* table_name_utf8, const char* record_id_utf8, const char* values_json);
    MYDBMS_API int MDB_CALL mdb_delete_record(MDB_HANDLE database, const char* table_name_utf8, const char* record_id_utf8);

    // Transaction API. Isolation: 0=READ UNCOMMITTED (reported only),
    // 1=READ COMMITTED, 2=REPEATABLE READ, 3=SERIALIZABLE.
    MYDBMS_API int MDB_CALL mdb_begin(MDB_HANDLE database, int isolation_level);
    MYDBMS_API int MDB_CALL mdb_commit(MDB_HANDLE database);
    MYDBMS_API int MDB_CALL mdb_rollback(MDB_HANDLE database);
    MYDBMS_API int MDB_CALL mdb_get_transaction_state(MDB_HANDLE database, char* buffer, int capacity_bytes, int* required_bytes);

    // Index API. type: 1=B-Tree, 2=T-Tree. value_json is one JSON scalar.
    MYDBMS_API int MDB_CALL mdb_create_index(MDB_HANDLE database, const char* table_name_utf8,
        const char* column_name_utf8, int index_type, int unique_index);
    MYDBMS_API int MDB_CALL mdb_index_lookup(MDB_HANDLE database, const char* table_name_utf8,
        const char* column_name_utf8, int index_type, const char* value_json, char* buffer, int capacity_bytes, int* required_bytes);
    MYDBMS_API int MDB_CALL mdb_list_indexes(MDB_HANDLE database, char* buffer, int capacity_bytes, int* required_bytes);
    // Diagnostic benchmark: builds temporary B-Tree and T-Tree instances from the same table column; does not modify database indexes.
    MYDBMS_API int MDB_CALL mdb_benchmark_indexes(MDB_HANDLE database, const char* table_name_utf8,
        const char* column_name_utf8, const char* value_json, int iterations,
        char* buffer, int capacity_bytes, int* required_bytes);

    // MVCC snapshot API. Snapshot IDs are valid for the lifetime of this open handle.
    MYDBMS_API int MDB_CALL mdb_get_snapshot_id(MDB_HANDLE database, std::uint64_t* snapshot_id);
    MYDBMS_API int MDB_CALL mdb_scan_table_snapshot(MDB_HANDLE database, const char* table_name_utf8,
        std::uint64_t snapshot_id, char* buffer, int capacity_bytes, int* required_bytes);

    // Non-preemptive EDF queue for real-time work items.
    MYDBMS_API int MDB_CALL mdb_scheduler_submit(MDB_HANDLE database, const char* task_id_utf8,
        std::int64_t deadline_unix_ms, int priority, std::int64_t estimated_execution_ms);
    MYDBMS_API int MDB_CALL mdb_scheduler_dispatch_next(MDB_HANDLE database,
        char* buffer, int capacity_bytes, int* required_bytes);
    MYDBMS_API int MDB_CALL mdb_scheduler_get_stats(MDB_HANDLE database,
        char* buffer, int capacity_bytes, int* required_bytes);

    MYDBMS_API int MDB_CALL mdb_get_diagnostics(MDB_HANDLE database, char* buffer, int capacity_bytes, int* required_bytes);
    MYDBMS_API int MDB_CALL mdb_get_last_error(MDB_HANDLE database, char* buffer, int capacity_bytes, int* required_bytes);
}
