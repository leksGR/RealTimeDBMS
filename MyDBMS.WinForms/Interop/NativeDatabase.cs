using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyDBMS.WinForms.Interop;

internal enum ColumnType : int
{
    Int32 = 1,
    Int64 = 2,
    Double = 3,
    Boolean = 4,
    String = 5,
    DateTime = 6,
    Guid = 7
}

internal sealed class ColumnSchemaDto
{
    public string Name { get; set; } = string.Empty;
    public ColumnType Type { get; set; }
    public bool IsNullable { get; set; }
    public bool IsPrimaryKey { get; set; }
    public int MaxLength { get; set; }
}

internal sealed class IndexDefinitionDto
{
    public string Name { get; set; } = string.Empty;
    public string ColumnName { get; set; } = string.Empty;
    public int Type { get; set; }
    public bool IsUnique { get; set; }
    public bool IsPrimaryKey { get; set; }
}

internal sealed class TableSchemaDto
{
    public int TableId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int FirstDataPageId { get; set; } = -1;
    public long RowCount { get; set; }
    public List<ColumnSchemaDto> Columns { get; set; } = new();
    public List<IndexDefinitionDto> Indexes { get; set; } = new();
}

internal sealed class TableSummaryDto
{
    public int TableId { get; set; }
    public string Name { get; set; } = string.Empty;
    public long RowCount { get; set; }
    public int FirstDataPageId { get; set; } = -1;
    public int ColumnCount { get; set; }

    public override string ToString() => $"{Name}    ({RowCount:N0})";
}

internal sealed class DbRowDto
{
    public Guid Id { get; set; }
    public Dictionary<string, JsonElement> Values { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public object? GetDisplayValue(ColumnSchemaDto column)
    {
        if (!Values.TryGetValue(column.Name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;

        return column.Type switch
        {
            ColumnType.Int32 => value.GetInt32(),
            ColumnType.Int64 => value.GetInt64(),
            ColumnType.Double => value.GetDouble(),
            ColumnType.Boolean => value.GetBoolean(),
            ColumnType.String => value.GetString(),
            ColumnType.DateTime => new DateTime(value.GetInt64(), DateTimeKind.Utc).ToLocalTime(),
            ColumnType.Guid => value.GetString(),
            _ => value.ToString()
        };
    }

    public Dictionary<string, object?> ToEditableValues(TableSchemaDto schema)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in schema.Columns)
        {
            if (!Values.TryGetValue(column.Name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                result[column.Name] = null;
                continue;
            }
            result[column.Name] = column.Type switch
            {
                ColumnType.Int32 => value.GetInt32(),
                ColumnType.Int64 => value.GetInt64(),
                ColumnType.Double => value.GetDouble(),
                ColumnType.Boolean => value.GetBoolean(),
                ColumnType.String => value.GetString(),
                ColumnType.DateTime => new DateTime(value.GetInt64(), DateTimeKind.Utc).ToLocalTime(),
                ColumnType.Guid => Guid.Parse(value.GetString()!),
                _ => value.ToString()
            };
        }
        return result;
    }
}

internal sealed class DatabaseDiagnosticsDto
{
    public long PageCount { get; set; }
    public long TableCount { get; set; }
    public long RowCount { get; set; }
    public long DataPageCount { get; set; }
    public long DatabaseBytes { get; set; }
    public int FormatVersion { get; set; }
    public int PageSize { get; set; }
    public long LastTransactionId { get; set; }
    public bool TransactionActive { get; set; }
    public bool TransactionExplicit { get; set; }
    public bool TransactionFailed { get; set; }
    public long ActiveTransactionId { get; set; }
    public int IsolationLevel { get; set; }
    public long IndexCount { get; set; }
    public long MvccVersionCount { get; set; }
    public long SnapshotId { get; set; }
    public long SchedulerQueueCount { get; set; }
    public long SchedulerSubmitted { get; set; }
    public long SchedulerCompleted { get; set; }
    public long SchedulerDeadlineMisses { get; set; }
    public long SchedulerMaxLatenessMs { get; set; }
    public string LastRecoveryAction { get; set; } = "none";

    public string FileSizeText => DatabaseBytes < 1024 * 1024
        ? $"{DatabaseBytes / 1024.0:N1} КБ"
        : $"{DatabaseBytes / (1024.0 * 1024.0):N2} МБ";
}

internal sealed class TransactionStateDto
{
    public bool Active { get; set; }
    public bool Explicit { get; set; }
    public bool Failed { get; set; }
    public long TransactionId { get; set; }
    public long LastCommittedTransactionId { get; set; }
    public int IsolationLevel { get; set; }
    public string IsolationName { get; set; } = "INACTIVE";
}

internal sealed class IndexDto
{
    public string TableName { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ColumnName { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public bool IsUnique { get; set; }
    public long KeyCount { get; set; }
}

internal sealed class SchedulerDispatchDto
{
    public string TaskId { get; set; } = string.Empty;
    public long DeadlineUnixMs { get; set; }
    public int Priority { get; set; }
    public long EstimatedExecutionMs { get; set; }
    public long StartedUnixMs { get; set; }
    public long FinishedUnixMs { get; set; }
    public long LatenessMs { get; set; }
    public bool DeadlineMet { get; set; }
}

internal sealed class SchedulerStatsDto
{
    public long QueueSize { get; set; }
    public long Submitted { get; set; }
    public long Completed { get; set; }
    public long DeadlineMisses { get; set; }
    public long MaximumLatenessMs { get; set; }
    public double AverageLatenessMs { get; set; }
}

internal sealed class IndexBenchmarkResultDto
{
    public string TableName { get; set; } = string.Empty;
    public string ColumnName { get; set; } = string.Empty;
    public int Iterations { get; set; }
    public int RecordCount { get; set; }
    public int IndexedRowCount { get; set; }
    public int DistinctKeyCount { get; set; }
    public List<Guid> BTreeRecordIds { get; set; } = new();
    public List<Guid> TTreeRecordIds { get; set; } = new();
    public IndexBenchmarkTimingDto BTree { get; set; } = new();
    public IndexBenchmarkTimingDto TTree { get; set; } = new();
}

internal sealed class IndexBenchmarkTimingDto
{
    public int Iterations { get; set; }
    public double AverageNs { get; set; }
    public long MinNs { get; set; }
    public long MaxNs { get; set; }
    public double FoundPerRun { get; set; }
}

internal sealed class NativeDatabase : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    private readonly SafeDatabaseHandle _handle;
    private bool _disposed;

    private NativeDatabase(IntPtr handle) => _handle = new SafeDatabaseHandle(handle);

    public static NativeDatabase Create(string path)
    {
        int status = NativeMethods.Create(Path.GetFullPath(path), out var handle);
        CheckStaticStatus(status, handle);
        return new NativeDatabase(handle);
    }

    public static NativeDatabase Open(string path)
    {
        int status = NativeMethods.Open(Path.GetFullPath(path), out var handle);
        CheckStaticStatus(status, handle);
        return new NativeDatabase(handle);
    }

    public List<TableSummaryDto> ListTables()
    {
        string json = ReadOutput((IntPtr buffer, int capacity, out int required) =>
            NativeMethods.ListTables(_handle, buffer, capacity, out required));
        return JsonSerializer.Deserialize<List<TableSummaryDto>>(json, JsonOptions) ?? new List<TableSummaryDto>();
    }

    public TableSchemaDto GetSchema(string tableName)
    {
        string json = ReadOutput((IntPtr buffer, int capacity, out int required) =>
            NativeMethods.GetTableSchema(_handle, tableName, buffer, capacity, out required));
        return JsonSerializer.Deserialize<TableSchemaDto>(json, JsonOptions)
            ?? throw new InvalidDataException("Ядро вернуло пустую схему таблицы.");
    }

    public List<DbRowDto> Scan(string tableName)
    {
        string json = ReadOutput((IntPtr buffer, int capacity, out int required) =>
            NativeMethods.ScanTable(_handle, tableName, buffer, capacity, out required));
        return JsonSerializer.Deserialize<List<DbRowDto>>(json, JsonOptions) ?? new List<DbRowDto>();
    }

    public void CreateTable(string name, IReadOnlyList<ColumnSchemaDto> columns)
    {
        var payload = new
        {
            Name = name,
            Columns = columns.Select(c => new
            {
                c.Name,
                Type = (int)c.Type,
                c.IsNullable,
                c.IsPrimaryKey,
                c.MaxLength
            }).ToArray()
        };
        string json = JsonSerializer.Serialize(payload, JsonOptions);
        CheckStatus(NativeMethods.CreateTable(_handle, json));
    }

    public Guid Insert(string tableName, Dictionary<string, object?> values)
    {
        var id = Guid.NewGuid();
        string json = JsonSerializer.Serialize(new { Id = id, Values = PrepareValues(values) });
        CheckStatus(NativeMethods.InsertRecord(_handle, tableName, json));
        return id;
    }

    public void Update(string tableName, Guid id, Dictionary<string, object?> values)
    {
        string json = JsonSerializer.Serialize(PrepareValues(values));
        CheckStatus(NativeMethods.UpdateRecord(_handle, tableName, id.ToString(), json));
    }

    public void Delete(string tableName, Guid id)
    {
        CheckStatus(NativeMethods.DeleteRecord(_handle, tableName, id.ToString()));
    }

    public void Begin(int isolationLevel = 1) => CheckStatus(NativeMethods.Begin(_handle, isolationLevel));
    public void Commit() => CheckStatus(NativeMethods.Commit(_handle));
    public void Rollback() => CheckStatus(NativeMethods.Rollback(_handle));

    public TransactionStateDto GetTransactionState()
    {
        string json = ReadOutput((IntPtr buffer, int capacity, out int required) =>
            NativeMethods.GetTransactionState(_handle, buffer, capacity, out required));
        return JsonSerializer.Deserialize<TransactionStateDto>(json, JsonOptions) ?? new TransactionStateDto();
    }

    public void CreateIndex(string tableName, string columnName, int indexType, bool unique)
    {
        CheckStatus(NativeMethods.CreateIndex(_handle, tableName, columnName, indexType, unique ? 1 : 0));
    }

    public List<IndexDto> ListIndexes()
    {
        string json = ReadOutput((IntPtr buffer, int capacity, out int required) =>
            NativeMethods.ListIndexes(_handle, buffer, capacity, out required));
        return JsonSerializer.Deserialize<List<IndexDto>>(json, JsonOptions) ?? new List<IndexDto>();
    }

    public List<DbRowDto> IndexLookup(string tableName, string columnName, int indexType, object? value)
    {
        string valueJson = JsonSerializer.Serialize(value);
        string json = ReadOutput((IntPtr buffer, int capacity, out int required) =>
            NativeMethods.IndexLookup(_handle, tableName, columnName, indexType, valueJson, buffer, capacity, out required));
        return JsonSerializer.Deserialize<List<DbRowDto>>(json, JsonOptions) ?? new List<DbRowDto>();
    }

    public IndexBenchmarkResultDto BenchmarkIndexes(string tableName, string columnName, object value, int iterations)
    {
        string valueJson = JsonSerializer.Serialize(value);
        string json = ReadOutput((IntPtr buffer, int capacity, out int required) =>
            NativeMethods.BenchmarkIndexes(_handle, tableName, columnName, valueJson, iterations, buffer, capacity, out required));
        return JsonSerializer.Deserialize<IndexBenchmarkResultDto>(json, JsonOptions)
            ?? throw new InvalidOperationException("Ядро не вернуло результат сравнения индексов.");
    }

    public ulong GetSnapshotId()
    {
        CheckStatus(NativeMethods.GetSnapshotId(_handle, out ulong snapshotId));
        return snapshotId;
    }

    public List<DbRowDto> ScanAtSnapshot(string tableName, ulong snapshotId)
    {
        string json = ReadOutput((IntPtr buffer, int capacity, out int required) =>
            NativeMethods.ScanTableSnapshot(_handle, tableName, snapshotId, buffer, capacity, out required));
        return JsonSerializer.Deserialize<List<DbRowDto>>(json, JsonOptions) ?? new List<DbRowDto>();
    }

    public void SchedulerSubmit(string taskId, int deadlineInMs, int priority, int estimatedExecutionMs)
    {
        long deadline = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + deadlineInMs;
        CheckStatus(NativeMethods.SchedulerSubmit(_handle, taskId, deadline, priority, estimatedExecutionMs));
    }

    public SchedulerDispatchDto SchedulerDispatchNext()
    {
        string json = ReadOutput((IntPtr buffer, int capacity, out int required) =>
            NativeMethods.SchedulerDispatchNext(_handle, buffer, capacity, out required));
        return JsonSerializer.Deserialize<SchedulerDispatchDto>(json, JsonOptions)
            ?? throw new InvalidDataException("Планировщик вернул пустой результат.");
    }

    public SchedulerStatsDto SchedulerGetStats()
    {
        string json = ReadOutput((IntPtr buffer, int capacity, out int required) =>
            NativeMethods.SchedulerGetStats(_handle, buffer, capacity, out required));
        return JsonSerializer.Deserialize<SchedulerStatsDto>(json, JsonOptions) ?? new SchedulerStatsDto();
    }

    public DatabaseDiagnosticsDto GetDiagnostics()
    {
        string json = ReadOutput((IntPtr buffer, int capacity, out int required) =>
            NativeMethods.GetDiagnostics(_handle, buffer, capacity, out required));
        return JsonSerializer.Deserialize<DatabaseDiagnosticsDto>(json, JsonOptions)
            ?? new DatabaseDiagnosticsDto();
    }

    private static Dictionary<string, object?> PrepareValues(Dictionary<string, object?> values)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in values)
        {
            result[pair.Key] = pair.Value switch
            {
                DateTime dateTime => dateTime.ToUniversalTime().Ticks,
                Guid guid => guid.ToString(),
                _ => pair.Value
            };
        }
        return result;
    }

    private delegate int OutputReader(IntPtr buffer, int capacity, out int required);

    private string ReadOutput(OutputReader reader)
    {
        EnsureNotDisposed();
        const int bufferTooSmall = 5; // MDB_BUFFER_TOO_SMALL
        int status = reader(IntPtr.Zero, 0, out int required);
        if (status != bufferTooSmall && status != 0)
            CheckStatus(status);

        // RT tables can grow between a size query and the subsequent read.
        // Retry with the newly reported size instead of surfacing code 5 as a
        // database/index error. The benchmark API also caches its measured JSON
        // between the two calls, so retries do not rerun the timed experiment.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (required < 1 || required > 128 * 1024 * 1024)
                throw new InvalidDataException("Ядро вернуло некорректный размер результата.");

            IntPtr pointer = Marshal.AllocHGlobal(required);
            try
            {
                status = reader(pointer, required, out int actualRequired);
                if (status == bufferTooSmall && actualRequired > required)
                {
                    required = actualRequired;
                    continue;
                }

                CheckStatus(status);
                if (actualRequired < 1 || actualRequired > required)
                    throw new InvalidDataException("Ядро вернуло некорректный размер результата.");
                var bytes = new byte[actualRequired - 1];
                if (bytes.Length > 0) Marshal.Copy(pointer, bytes, 0, bytes.Length);
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                Marshal.FreeHGlobal(pointer);
            }
        }

        throw new InvalidDataException("Таблица продолжает изменяться: не удалось получить стабильный размер результата.");
    }

    private void CheckStatus(int status)
    {
        if (status == 0) return;
        throw new NativeDatabaseException(status, ReadLastError(_handle.DangerousGetHandle()));
    }

    private static void CheckStaticStatus(int status, IntPtr handle)
    {
        if (status == 0) return;
        throw new NativeDatabaseException(status, ReadLastError(handle));
    }

    private static string ReadLastError(IntPtr handle)
    {
        int status = NativeMethods.GetLastError(handle, IntPtr.Zero, 0, out int required);
        if (status != 5 || required < 1 || required > 1024 * 1024)
            return "Не удалось получить описание ошибки C++ ядра.";

        IntPtr pointer = Marshal.AllocHGlobal(required);
        try
        {
            status = NativeMethods.GetLastError(handle, pointer, required, out int actual);
            if (status != 0 || actual < 1) return "Не удалось получить описание ошибки C++ ядра.";
            var bytes = new byte[actual - 1];
            if (bytes.Length > 0) Marshal.Copy(pointer, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    private void EnsureNotDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(NativeDatabase));
    }

    public void Close()
    {
        if (_disposed) return;
        _disposed = true;

        // mdb_close releases the native handle even when final flushing fails.
        int status = NativeMethods.Close(_handle.DangerousGetHandle());
        _handle.SetHandleAsInvalid();
        _handle.Dispose();
        if (status != 0)
            throw new NativeDatabaseException(status, ReadLastError(IntPtr.Zero));
    }

    public void Dispose() => Close();
}

internal sealed class NativeDatabaseException : Exception
{
    public int NativeCode { get; }

    public NativeDatabaseException(int nativeCode, string message)
        : base($"Ошибка C++ ядра (код {nativeCode}): {message}") => NativeCode = nativeCode;
}
