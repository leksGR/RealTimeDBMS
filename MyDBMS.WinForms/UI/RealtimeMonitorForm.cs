using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MyDBMS.WinForms.Interop;
using MyDBMS.WinForms.Realtime;

namespace MyDBMS.WinForms.UI;

/// <summary>
/// Integrated real-time data pipeline:
/// source -> EDF scheduling -> processing -> transaction -> indexes -> MVCC snapshot ->
/// operational storage -> outbox -> separate archive database.
/// </summary>
internal sealed class RealtimeMonitorForm : Form
{
    private const string RawTableName = "RT_SystemMetrics";
    private const string OutboxTableName = "RT_ArchiveOutbox";
    private const string ArchiveTableName = "RT_SystemMetricsArchive";
    private const int SampleIntervalMs = 100;
    private static readonly TimeSpan ArchiveInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ArchiveRetention = TimeSpan.FromMinutes(3);

    private readonly NativeDatabase _operationalDatabase;
    private readonly string _operationalDatabasePath;
    private readonly string _archiveDatabasePath;
    private readonly System.Windows.Forms.Timer _sampleTimer;
    private readonly System.Windows.Forms.Timer _maintenanceTimer;
    private readonly SystemMetricCollector _collector;
    private readonly List<SystemMetricSample> _currentBucket = new();
    private readonly HashSet<string> _archivedKeys = new(StringComparer.Ordinal);

    private NativeDatabase? _archiveDatabase;
    private DateTime? _currentBucketStartUtc;
    private bool _operationalTransactionActive;
    private bool _running;
    private bool _closing;
    private long _sampleNumber;
    private int _archiveCountCached;
    private int _outboxCountCached;
    private bool _archiveTransferPaused;
    private long _pipelineTaskSequence;
    private long _lastMvccSnapshotId;
    private string _lastIndexRoute = "—";
    private string _lastSchedulerTask = "—";
    private long _rtCommitCount;
    private long _rtRollbackCount;
    private long _rtDeadlineMisses;

    private readonly Button _startButton = new();
    private readonly Button _stopButton = new();
    private readonly Button _openArchiveFolderButton = new();
    private readonly Button _archiveTransferButton = new();
    private readonly Label _sourceStateValue = new();
    private readonly Label _archivePathValue = new();
    private readonly DataGridView _liveGrid = new();
    private readonly DataGridView _archiveGrid = new();
    private readonly TextBox _logBox = new();
    private readonly ToolTip _toolTip = new();

    public RealtimeMonitorForm(NativeDatabase operationalDatabase, string operationalDatabasePath)
    {
        _operationalDatabase = operationalDatabase ?? throw new ArgumentNullException(nameof(operationalDatabase));
        _operationalDatabasePath = Path.GetFullPath(operationalDatabasePath);
        _archiveDatabasePath = BuildArchivePath(_operationalDatabasePath);
        _collector = new SystemMetricCollector();

        Text = "MyDBMS — центр данных реального времени";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(850, 600);
        Size = new Size(1180, 820);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9F);
        BackColor = SystemColors.Control;

        BuildLayout();
        ConfigureGrids();

        _sampleTimer = new System.Windows.Forms.Timer { Interval = SampleIntervalMs };
        _sampleTimer.Tick += OnSampleTimerTick;
        _maintenanceTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _maintenanceTimer.Tick += OnMaintenanceTimerTick;

        try
        {
            InitializeStorage();
        }
        catch
        {
            _archiveDatabase?.Dispose();
            _archiveDatabase = null;
            _sampleTimer.Dispose();
            _maintenanceTimer.Dispose();
            throw;
        }

        _maintenanceTimer.Start();
        FormClosing += OnFormClosing;
        UpdateUiState();
        Log("RT-центр готов. Источник: Windows API; позже источник можно заменить на Modbus без изменения конвейера.");
    }

    private static string BuildArchivePath(string operationalPath)
    {
        string? directory = Path.GetDirectoryName(operationalPath);
        string fileName = Path.GetFileNameWithoutExtension(operationalPath) + ".archive.db";
        return Path.Combine(string.IsNullOrWhiteSpace(directory) ? Environment.CurrentDirectory : directory, fileName);
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(8),
            Margin = Padding.Empty
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 118));
        Controls.Add(root);

        var title = new Label
        {
            Text = "Центр данных реального времени → получение → EDF → транзакция → индекс → хранилище → архив",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI Semibold", 13F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Margin = new Padding(0, 0, 0, 4)
        };
        root.Controls.Add(title, 0, 0);

        var controlPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 2,
            Padding = new Padding(6),
            BackColor = SystemColors.Window,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 0, 0, 6)
        };
        controlPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 125));
        controlPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 125));
        controlPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155));
        controlPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        controlPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        controlPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        ConfigureActionButton(_startButton, "Запустить", StartSimulation);
        ConfigureActionButton(_stopButton, "Остановить", StopSimulation);
        ConfigureActionButton(_openArchiveFolderButton, "Папка архива", OpenArchiveFolder);
        ConfigureActionButton(_archiveTransferButton, "Пауза передачи", ToggleArchiveTransfer);
        _toolTip.SetToolTip(_archiveTransferButton,
            "Приостанавливает только передачу готовых точек в архив. Сбор и обработка измерений продолжаются, записи накапливаются в RT_ArchiveOutbox.");
        controlPanel.Controls.Add(_startButton, 0, 0);
        controlPanel.Controls.Add(_stopButton, 1, 0);
        controlPanel.Controls.Add(_openArchiveFolderButton, 2, 0);
        controlPanel.Controls.Add(_archiveTransferButton, 3, 0);

        _sourceStateValue.Text = "Источник: Windows API | шаг: 100 мс | EDF: активен | MVCC: активен | B-Tree/T-Tree: активны";
        _sourceStateValue.Dock = DockStyle.Fill;
        _sourceStateValue.TextAlign = ContentAlignment.MiddleLeft;
        _sourceStateValue.AutoEllipsis = true;
        controlPanel.Controls.Add(_sourceStateValue, 0, 1);
        controlPanel.SetColumnSpan(_sourceStateValue, 4);
        root.Controls.Add(controlPanel, 0, 1);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 6,
            Margin = new Padding(0, 0, 0, 6)
        };
        split.Panel1.Controls.Add(BuildLivePanel());
        split.Panel2.Controls.Add(BuildArchivePanel());
        root.Controls.Add(split, 0, 2);
        Shown += (_, _) =>
        {
            int availableHeight = Math.Max(1, split.Height - split.SplitterWidth);
            split.Panel1MinSize = Math.Min(140, Math.Max(1, availableHeight / 3));
            split.Panel2MinSize = Math.Min(130, Math.Max(1, availableHeight / 3));
            int preferred = Math.Min(270, availableHeight - split.Panel2MinSize);
            if (preferred >= split.Panel1MinSize)
                split.SplitterDistance = preferred;
        };

        root.Controls.Add(BuildLogPanel(), 0, 3);
    }

    private Control BuildLivePanel()
    {
        var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6), BackColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            Text = "Оперативные данные — RT_SystemMetrics (100 мс)",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);
        layout.Controls.Add(_liveGrid, 0, 1);
        panel.Controls.Add(layout);
        return panel;
    }

    private Control BuildArchivePanel()
    {
        var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6), BackColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            Text = "Архив — отдельная БД, агрегация по 1 секунде, хранение 3 минуты",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true
        }, 0, 0);
        layout.Controls.Add(_archiveGrid, 0, 1);
        panel.Controls.Add(layout);
        return panel;
    }

    private Control BuildLogPanel()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(new Label
        {
            Text = "RT-конвейер: Scheduler → Transaction → MVCC → Index → Storage → Archive",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);
        _logBox.Dock = DockStyle.Fill;
        _logBox.Multiline = true;
        _logBox.ReadOnly = true;
        _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.Font = new Font("Consolas", 8F);
        _logBox.BorderStyle = BorderStyle.FixedSingle;
        _logBox.BackColor = SystemColors.Window;
        panel.Controls.Add(_logBox, 0, 1);
        return panel;
    }

    private void ConfigureActionButton(Button button, string text, Action action)
    {
        button.Text = text;
        button.Dock = DockStyle.Fill;
        button.Margin = new Padding(2);
        button.FlatStyle = FlatStyle.Standard;
        button.UseVisualStyleBackColor = true;
        button.Click += (_, _) => action();
    }

    private void ConfigureGrids()
    {
        ConfigureGridBase(_liveGrid);
        AddGridColumn(_liveGrid, "Время", "Timestamp", 165);
        AddGridColumn(_liveGrid, "CPU %", "Cpu", 85);
        AddGridColumn(_liveGrid, "RAM занято, МБ", "RamUsed", 125);
        AddGridColumn(_liveGrid, "RAM свободно, МБ", "RamFree", 125);
        AddGridColumn(_liveGrid, "Качество", "Quality", 100);

        ConfigureGridBase(_archiveGrid);
        AddGridColumn(_archiveGrid, "Интервал", "Bucket", 190);
        AddGridColumn(_archiveGrid, "CPU среднее %", "CpuAvg", 115);
        AddGridColumn(_archiveGrid, "CPU min/max", "CpuRange", 120);
        AddGridColumn(_archiveGrid, "RAM среднее, МБ", "RamAvg", 135);
        AddGridColumn(_archiveGrid, "Качество", "Quality", 100);
    }

    private void ConfigureGridBase(DataGridView grid)
    {
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.MultiSelect = false;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.BackgroundColor = SystemColors.Window;
        grid.BorderStyle = BorderStyle.FixedSingle;
        grid.ScrollBars = ScrollBars.Both;
        grid.RowTemplate.Height = 24;
        grid.ColumnHeadersHeight = 32;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.EnableHeadersVisualStyles = true;
    }

    private static void AddGridColumn(DataGridView grid, string header, string name, float minimumWidth)
    {
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = header,
            Name = name,
            MinimumWidth = (int)minimumWidth,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
    }

    private void InitializeStorage()
    {
        EnsureTable(_operationalDatabase, RawTableName, RawMetricColumns());
        EnsureAutomaticIndexes(_operationalDatabase, RawTableName);
        _sampleNumber = _operationalDatabase.Scan(RawTableName)
            .Select(row => ReadInt64(row, "SampleNumber"))
            .DefaultIfEmpty(0)
            .Max();
        EnsureTable(_operationalDatabase, OutboxTableName, ArchiveColumns());
        EnsureUniqueIndex(_operationalDatabase, OutboxTableName, "BucketKey");

        _archiveDatabase = File.Exists(_archiveDatabasePath)
            ? NativeDatabase.Open(_archiveDatabasePath)
            : NativeDatabase.Create(_archiveDatabasePath);
        EnsureTable(_archiveDatabase, ArchiveTableName, ArchiveColumns());
        EnsureUniqueIndex(_archiveDatabase, ArchiveTableName, "BucketKey");

        PruneArchive();
        RefreshArchiveView();
        RefreshOutboxCount();
        FlushArchiveOutbox();
        _archivePathValue.Text = "Архив: " + _archiveDatabasePath;
        _toolTip.SetToolTip(_archivePathValue, _archiveDatabasePath);
        Log($"Оперативная таблица: {RawTableName}.");
        Log($"Таблица очереди архивации: {OutboxTableName}.");
        Log($"Отдельный файл архива: {_archiveDatabasePath}.");
        UpdateArchiveTransferStatusLine();
    }

    private static void EnsureTable(NativeDatabase database, string tableName, IReadOnlyList<ColumnSchemaDto> columns)
    {
        if (!database.ListTables().Any(table => table.Name.Equals(tableName, StringComparison.OrdinalIgnoreCase)))
        {
            database.CreateTable(tableName, columns);
            return;
        }

        TableSchemaDto existing = database.GetSchema(tableName);
        foreach (ColumnSchemaDto expected in columns)
        {
            ColumnSchemaDto? actual = existing.Columns.FirstOrDefault(column =>
                column.Name.Equals(expected.Name, StringComparison.OrdinalIgnoreCase));
            if (actual is null || actual.Type != expected.Type)
            {
                throw new InvalidDataException(
                    $"Таблица '{tableName}' уже существует, но её схема несовместима. " +
                    $"Не найден столбец '{expected.Name}' типа {expected.Type}. Используйте новую тестовую БД или переименуйте старую таблицу.");
            }
        }
    }

    private static void EnsureUniqueIndex(NativeDatabase database, string tableName, string columnName)
    {
        bool exists = database.ListIndexes().Any(index =>
            index.TableName.Equals(tableName, StringComparison.OrdinalIgnoreCase) &&
            index.ColumnName.Equals(columnName, StringComparison.OrdinalIgnoreCase) &&
            index.IsUnique);
        if (!exists) database.CreateIndex(tableName, columnName, indexType: 1, unique: true);
    }

    private static void EnsureAutomaticIndexes(NativeDatabase database, string tableName)
    {
        var indexes = database.ListIndexes();
        bool hasBTreeTimestamp = indexes.Any(index =>
            index.TableName.Equals(tableName, StringComparison.OrdinalIgnoreCase) &&
            index.ColumnName.Equals("TimestampUtc", StringComparison.OrdinalIgnoreCase) &&
            index.Type.Equals("B-Tree", StringComparison.OrdinalIgnoreCase));
        if (!hasBTreeTimestamp)
            database.CreateIndex(tableName, "TimestampUtc", indexType: 1, unique: false);

        indexes = database.ListIndexes();
        bool hasTTreeSample = indexes.Any(index =>
            index.TableName.Equals(tableName, StringComparison.OrdinalIgnoreCase) &&
            index.ColumnName.Equals("SampleNumber", StringComparison.OrdinalIgnoreCase) &&
            index.Type.Equals("T-Tree", StringComparison.OrdinalIgnoreCase));
        if (!hasTTreeSample)
            database.CreateIndex(tableName, "SampleNumber", indexType: 2, unique: true);
    }


    private static IReadOnlyList<ColumnSchemaDto> RawMetricColumns() => new[]
    {
        Column("TimestampUtc", ColumnType.DateTime),
        Column("SampleNumber", ColumnType.Int64),
        Column("CpuLoadPercent", ColumnType.Double),
        Column("RamTotalMb", ColumnType.Double),
        Column("RamUsedMb", ColumnType.Double),
        Column("RamFreeMb", ColumnType.Double),
        Column("RamUsagePercent", ColumnType.Double),
        Column("ProcessMemoryMb", ColumnType.Double),
        Column("ThreadCount", ColumnType.Int32),
        Column("Quality", ColumnType.String, maxLength: 16)
    };

    private static IReadOnlyList<ColumnSchemaDto> ArchiveColumns() => new[]
    {
        Column("BucketKey", ColumnType.String, maxLength: 32),
        Column("BucketStartUtc", ColumnType.DateTime),
        Column("BucketEndUtc", ColumnType.DateTime),
        Column("DurationMs", ColumnType.Int32),
        Column("CpuAvgPercent", ColumnType.Double),
        Column("CpuMinPercent", ColumnType.Double),
        Column("CpuMaxPercent", ColumnType.Double),
        Column("RamUsedAvgMb", ColumnType.Double),
        Column("RamFreeAvgMb", ColumnType.Double),
        Column("RamUsageAvgPercent", ColumnType.Double),
        Column("ProcessMemoryAvgMb", ColumnType.Double),
        Column("ThreadCountAvg", ColumnType.Double),
        Column("SampleCount", ColumnType.Int32),
        Column("WarningCount", ColumnType.Int32),
        Column("Quality", ColumnType.String, maxLength: 16)
    };

    private static ColumnSchemaDto Column(string name, ColumnType type, int maxLength = 0) => new()
    {
        Name = name,
        Type = type,
        IsNullable = false,
        IsPrimaryKey = false,
        MaxLength = maxLength
    };

    private void StartSimulation()
    {
        if (_running) return;

        try
        {
            TransactionStateDto state = _operationalDatabase.GetTransactionState();
            if (state.Active || state.Failed)
            {
                MessageBox.Show(this,
                    "Перед запуском мониторинга завершите текущую транзакцию основной БД через COMMIT или ROLLBACK.",
                    "MyDBMS — RT Monitor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _currentBucket.Clear();
            _currentBucketStartUtc = null;
            _running = true;
            _sampleTimer.Start();
            Log("Сбор запущен: одно измерение каждые 100 мс.");
            UpdateUiState();
        }
        catch (Exception ex)
        {
            ShowProcessingError("Запуск сбора", ex);
        }
    }

    private void StopSimulation()
    {
        if (!_running && _currentBucket.Count == 0) return;

        _sampleTimer.Stop();
        _running = false;
        try
        {
            if (_currentBucket.Count > 0)
            {
                DateTime end = _currentBucket[^1].TimestampUtc.AddMilliseconds(SampleIntervalMs);
                FinalizeCurrentBucket(end, partial: true);
            }
            else if (_operationalTransactionActive)
            {
                _operationalDatabase.Commit();
                _operationalTransactionActive = false;
            }

            if (!_archiveTransferPaused)
                FlushArchiveOutbox();
            else
                Log($"Сбор остановлен. Передача в архив на паузе; в очереди сохранено точек: {_outboxCountCached}.");
            Log("Сбор остановлен. Незавершённый временной интервал сохранён как частичная архивная точка (если он был).");
        }
        catch (Exception ex)
        {
            RecoverOperationalTransaction();
            Log("ОШИБКА при остановке: " + ex.Message);
        }
        UpdateUiState();
        UpdateArchiveTransferStatusLine();
    }

    private void OnSampleTimerTick(object? sender, EventArgs e)
    {
        if (!_running || _closing) return;

        try
        {
            DateTime now = DateTime.UtcNow;
            if (_currentBucket.Count > 0 && _currentBucketStartUtc.HasValue &&
                now >= _currentBucketStartUtc.Value.Add(ArchiveInterval))
            {
                FinalizeCurrentBucket(_currentBucketStartUtc.Value.Add(ArchiveInterval), partial: false);
            }

            // Source acquisition is outside the scheduler because the source itself
            // (Windows API now, Modbus later) controls when a new measurement arrives.
            SystemMetricSample acquired = _collector.Read(++_sampleNumber);
            SystemMetricSample processed = ScheduleSamplePipeline(acquired);

            if (!_currentBucketStartUtc.HasValue)
                _currentBucketStartUtc = processed.TimestampUtc;
            _currentBucket.Add(processed);
            AddLiveSampleToGrid(processed);
            UpdateArchiveTransferStatusLine();
        }
        catch (Exception ex)
        {
            _sampleTimer.Stop();
            _running = false;
            RecoverOperationalTransaction();
            Log("Сбор остановлен из-за ошибки: " + ex.Message);
            UpdateUiState();
            MessageBox.Show(this, ex.Message, "Ошибка RT-конвейера", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private SystemMetricSample ScheduleSamplePipeline(SystemMetricSample acquired)
    {
        long sequence = ++_pipelineTaskSequence;
        string prefix = $"RT{sequence:D6}";
        SystemMetricSample? processed = null;

        var actions = new Dictionary<string, Action>(StringComparer.Ordinal)
        {
            [$"{prefix}-PROCESS"] = () => processed = ProcessSample(acquired),
            [$"{prefix}-STORE"] = () => StoreOperationalSample(processed ?? acquired),
            [$"{prefix}-INDEX"] = () => RunAutomaticIndexQueries(processed ?? acquired),
        };

        SubmitScheduledTask($"{prefix}-PROCESS", deadlineMs: 40, priority: 10, estimatedExecutionMs: 1);
        SubmitScheduledTask($"{prefix}-STORE", deadlineMs: 70, priority: 9, estimatedExecutionMs: 2);
        SubmitScheduledTask($"{prefix}-INDEX", deadlineMs: 90, priority: 7, estimatedExecutionMs: 1);

        while (true)
        {
            SchedulerDispatchDto dispatch = _operationalDatabase.SchedulerDispatchNext();
            if (string.IsNullOrWhiteSpace(dispatch.TaskId)) break;
            if (actions.TryGetValue(dispatch.TaskId, out Action? action))
                action();
            LogSchedulerDispatch(dispatch);

            if (_operationalDatabase.SchedulerGetStats().QueueSize == 0)
                break;
        }

        return processed ?? acquired;
    }

    private SystemMetricSample ProcessSample(SystemMetricSample sample)
    {
        // Processing stage: normalize values and re-evaluate data quality.
        double cpu = Math.Clamp(sample.CpuLoadPercent, 0.0, 100.0);
        double ramUsage = Math.Clamp(sample.RamUsagePercent, 0.0, 100.0);
        string quality = cpu >= 85.0 || ramUsage >= 90.0 ? "WARNING" : "GOOD";
        if (double.IsNaN(cpu) || double.IsNaN(ramUsage)) quality = "BAD";

        return sample with
        {
            CpuLoadPercent = cpu,
            RamUsagePercent = ramUsage,
            Quality = quality
        };
    }

    private void StoreOperationalSample(SystemMetricSample sample)
    {
        // Every RT measurement is an automatic short transaction.
        _operationalDatabase.Begin(isolationLevel: 1);
        _operationalTransactionActive = true;
        try
        {
            _operationalDatabase.Insert(RawTableName, sample.ToDatabaseValues());
            _operationalDatabase.Commit();
            _operationalTransactionActive = false;
            _rtCommitCount++;
            if (_rtCommitCount % 10 == 0)
                Log($"COMMIT: обработано RT-транзакций: {_rtCommitCount}.");
        }
        catch
        {
            RecoverOperationalTransaction();
            throw;
        }
    }

    private void RunAutomaticIndexQueries(SystemMetricSample sample)
    {
        // Both tree structures participate automatically: B-Tree by timestamp and
        // T-Tree by unique sample number. The lookup is the internal read-back stage.
        var btreeRows = _operationalDatabase.IndexLookup(
            RawTableName, "TimestampUtc", indexType: 1, sample.TimestampUtc.Ticks);
        var ttreeRows = _operationalDatabase.IndexLookup(
            RawTableName, "SampleNumber", indexType: 2, sample.SampleNumber);
        _lastIndexRoute = $"B:{btreeRows.Count} T:{ttreeRows.Count}";
        if (_rtCommitCount % 10 == 0)
            Log($"INDEX QUERY: B-Tree Timestamp={btreeRows.Count}; T-Tree Sample={ttreeRows.Count}.");
    }

    private void SubmitScheduledTask(string taskId, int deadlineMs, int priority, int estimatedExecutionMs)
    {
        _operationalDatabase.SchedulerSubmit(taskId, deadlineMs, priority, estimatedExecutionMs);
    }

    private void LogSchedulerDispatch(SchedulerDispatchDto dispatch)
    {
        _lastSchedulerTask = dispatch.TaskId;
        if (!dispatch.DeadlineMet)
            _rtDeadlineMisses++;

        bool importantTask = dispatch.TaskId.Contains("-MVCC", StringComparison.Ordinal)
            || dispatch.TaskId.Contains("-ARCHIVE", StringComparison.Ordinal)
            || dispatch.TaskId.Contains("-DELIVERY", StringComparison.Ordinal)
            || dispatch.TaskId.Contains("-CLEANUP", StringComparison.Ordinal)
            || !dispatch.DeadlineMet;

        if (importantTask)
        {
            string state = dispatch.DeadlineMet ? "ON TIME" : $"MISSED +{dispatch.LatenessMs} ms";
            Log($"EDF: {dispatch.TaskId} | p={dispatch.Priority} | {state}.");
        }
    }

    private void FinalizeCurrentBucket(DateTime bucketEndUtc, bool partial)
    {
        if (_currentBucket.Count == 0 || !_currentBucketStartUtc.HasValue) return;

        var sourceSamples = _currentBucket.ToList();
        DateTime bucketStartUtc = _currentBucketStartUtc.Value;
        ArchiveAggregate? aggregate = null;
        List<SystemMetricSample> snapshotSamples = new();

        long sequence = ++_pipelineTaskSequence;
        string prefix = $"ARC{sequence:D6}";
        var actions = new Dictionary<string, Action>(StringComparer.Ordinal)
        {
            [$"{prefix}-MVCC"] = () =>
            {
                _lastMvccSnapshotId = (long)_operationalDatabase.GetSnapshotId();
                List<DbRowDto> visible = _operationalDatabase.ScanAtSnapshot(RawTableName, (ulong)_lastMvccSnapshotId);
                long minSample = sourceSamples.Min(sample => sample.SampleNumber);
                long maxSample = sourceSamples.Max(sample => sample.SampleNumber);
                snapshotSamples = visible
                    .Where(row => ReadInt64(row, "SampleNumber") >= minSample && ReadInt64(row, "SampleNumber") <= maxSample)
                    .OrderBy(row => ReadInt64(row, "SampleNumber"))
                    .Select(ToSystemMetricSample)
                    .ToList();
                if (snapshotSamples.Count == 0)
                    throw new InvalidDataException("MVCC snapshot не содержит подтверждённых измерений для архива.");
                Log($"MVCC: snapshot #{_lastMvccSnapshotId}, подтверждено измерений: {snapshotSamples.Count}.");
            },
            [$"{prefix}-ARCHIVE"] = () =>
            {
                aggregate = ArchiveAggregate.FromSamples(
                    snapshotSamples.Count > 0 ? snapshotSamples : sourceSamples,
                    bucketStartUtc,
                    bucketEndUtc,
                    partial);
                _operationalDatabase.Begin(isolationLevel: 1);
                _operationalTransactionActive = true;
                try
                {
                    _operationalDatabase.Insert(OutboxTableName, aggregate.ToDatabaseValues());
                    _operationalDatabase.Commit();
                    _operationalTransactionActive = false;
                    Log($"COMMIT: архивная точка подготовлена через Outbox ({aggregate.SampleCount} измерений).");
                }
                catch
                {
                    RecoverOperationalTransaction();
                    throw;
                }
            },
            [$"{prefix}-DELIVERY"] = () =>
            {
                RefreshOutboxCount();
                if (_archiveTransferPaused)
                {
                    Log($"OUTBOX: передача на паузе, накоплено {_outboxCountCached} точек.");
                    return;
                }
                try
                {
                    FlushArchiveOutbox();
                }
                catch (Exception ex)
                {
                    Log("АРХИВ ОЖИДАЕТ ПОВТОРА: " + ex.Message);
                }
            }
        };

        SubmitScheduledTask($"{prefix}-MVCC", deadlineMs: partial ? 300 : 500, priority: 8, estimatedExecutionMs: 2);
        SubmitScheduledTask($"{prefix}-ARCHIVE", deadlineMs: partial ? 450 : 700, priority: 7, estimatedExecutionMs: 3);
        SubmitScheduledTask($"{prefix}-DELIVERY", deadlineMs: partial ? 500 : 900, priority: 6, estimatedExecutionMs: 2);

        while (true)
        {
            SchedulerDispatchDto dispatch = _operationalDatabase.SchedulerDispatchNext();
            if (string.IsNullOrWhiteSpace(dispatch.TaskId)) break;
            if (actions.TryGetValue(dispatch.TaskId, out Action? action))
                action();
            LogSchedulerDispatch(dispatch);
            if (_operationalDatabase.SchedulerGetStats().QueueSize == 0)
                break;
        }

        if (aggregate is not null)
            Log($"Архивный интервал завершён: {aggregate.BucketKey}; индекс: {_lastIndexRoute}; MVCC: #{_lastMvccSnapshotId}.");

        _currentBucket.Clear();
        _currentBucketStartUtc = null;
        RefreshOutboxCount();
        RefreshArchiveView();
    }

    private void FlushArchiveOutbox()
    {
        // Pausing affects delivery only: data collection, aggregation and outbox commits keep running.
        if (_archiveDatabase is null || _archiveTransferPaused || _operationalTransactionActive)
        {
            // Do not start an archive transfer while the operational database
            // has an unfinished transaction.
            UpdateArchiveTransferStatusLine();
            return;
        }

        TableSchemaDto outboxSchema = _operationalDatabase.GetSchema(OutboxTableName);
        List<DbRowDto> pending = _operationalDatabase.Scan(OutboxTableName)
            .OrderBy(row => ReadDateTimeUtc(row, "BucketStartUtc"))
            .ToList();

        foreach (DbRowDto outboxRow in pending)
        {
            Dictionary<string, object?> values = outboxRow.ToEditableValues(outboxSchema);
            string key = Convert.ToString(values["BucketKey"], CultureInfo.InvariantCulture)
                ?? throw new InvalidDataException("В outbox отсутствует BucketKey.");

            _archiveDatabase.Begin(isolationLevel: 1);
            try
            {
                bool alreadyArchived = _archivedKeys.Contains(key) || _archiveDatabase.Scan(ArchiveTableName).Any(row =>
                    row.Values.TryGetValue("BucketKey", out JsonElement value) &&
                    value.ValueKind == JsonValueKind.String &&
                    string.Equals(value.GetString(), key, StringComparison.Ordinal));

                if (!alreadyArchived)
                    _archiveDatabase.Insert(ArchiveTableName, values);

                DeleteExpiredArchiveRows(DateTime.UtcNow - ArchiveRetention);
                _archiveDatabase.Commit();
                if (!alreadyArchived)
                {
                    _archivedKeys.Add(key);
                    int archivedSampleCount = Convert.ToInt32(values["SampleCount"], CultureInfo.InvariantCulture);
                    Log($"ARCHIVE COMMIT: записана точка {key}, агрегировано {archivedSampleCount} измерений.");
                }
                else
                {
                    _archivedKeys.Add(key);
                    Log($"ARCHIVE: точка {key} уже существует; повторная вставка пропущена.");
                }
            }
            catch
            {
                TryRollback(_archiveDatabase);
                throw;
            }

            // Delete the outbox row only after the separate archive DB has committed.
            // If this delete fails, the unique BucketKey makes the next retry idempotent.
            _operationalDatabase.Begin(isolationLevel: 1);
            try
            {
                _operationalDatabase.Delete(OutboxTableName, outboxRow.Id);
                _operationalDatabase.Commit();
            }
            catch
            {
                RecoverOperationalTransaction();
                throw;
            }
        }

        RefreshOutboxCount();
        RefreshArchiveView();
        UpdateArchiveTransferStatusLine();
    }

    private void PruneArchive()
    {
        if (_archiveDatabase is null) return;
        DateTime cutoff = DateTime.UtcNow - ArchiveRetention;
        List<DbRowDto> expired = _archiveDatabase.Scan(ArchiveTableName)
            .Where(row => ReadDateTimeUtc(row, "BucketEndUtc") < cutoff)
            .ToList();
        if (expired.Count == 0) return;

        _archiveDatabase.Begin(isolationLevel: 1);
        try
        {
            foreach (DbRowDto row in expired)
                _archiveDatabase.Delete(ArchiveTableName, row.Id);
            _archiveDatabase.Commit();
            Log($"ARCHIVE CLEANUP: удалено устаревших точек: {expired.Count} (старше 3 минут).");
            RefreshArchiveView();
            UpdateArchiveTransferStatusLine();
        }
        catch
        {
            TryRollback(_archiveDatabase);
            throw;
        }
    }

    private void OnMaintenanceTimerTick(object? sender, EventArgs e)
    {
        try
        {
            long sequence = ++_pipelineTaskSequence;
            string taskId = $"MAINT{sequence:D6}-CLEANUP";
            SubmitScheduledTask(taskId, deadlineMs: 950, priority: 3, estimatedExecutionMs: 1);
            SchedulerDispatchDto dispatch = _operationalDatabase.SchedulerDispatchNext();
            if (dispatch.TaskId == taskId)
                PruneArchive();
            LogSchedulerDispatch(dispatch);

            // Delivery retry is still automatic, but it does not block collection.
            if (!_archiveTransferPaused && !_operationalTransactionActive)
            {
                long deliverySequence = ++_pipelineTaskSequence;
                string deliveryId = $"MAINT{deliverySequence:D6}-DELIVERY";
                SubmitScheduledTask(deliveryId, deadlineMs: 990, priority: 4, estimatedExecutionMs: 1);
                dispatch = _operationalDatabase.SchedulerDispatchNext();
                if (dispatch.TaskId == deliveryId)
                {
                    try { FlushArchiveOutbox(); }
                    catch (Exception ex) { Log("Повтор архивации отложен: " + ex.Message); }
                }
                LogSchedulerDispatch(dispatch);
            }
            else if (_archiveTransferPaused && !_operationalTransactionActive)
            {
                RefreshOutboxCount();
            }
        }
        catch (Exception ex)
        {
            Log("Ошибка обслуживания RT-конвейера: " + ex.Message);
        }
    }

    private void DeleteExpiredArchiveRows(DateTime cutoffUtc)
    {
        if (_archiveDatabase is null) return;
        foreach (DbRowDto row in _archiveDatabase.Scan(ArchiveTableName))
        {
            DateTime bucketEnd = ReadDateTimeUtc(row, "BucketEndUtc");
            if (bucketEnd < cutoffUtc)
                _archiveDatabase.Delete(ArchiveTableName, row.Id);
        }
    }

    private void RefreshArchiveView()
    {
        if (_archiveDatabase is null) return;

        List<DbRowDto> rows = _archiveDatabase.Scan(ArchiveTableName)
            .OrderByDescending(row => ReadDateTimeUtc(row, "BucketStartUtc"))
            .ToList();
        _archivedKeys.Clear();
        foreach (DbRowDto row in rows)
        {
            if (row.Values.TryGetValue("BucketKey", out JsonElement key) && key.ValueKind == JsonValueKind.String && key.GetString() is string text)
                _archivedKeys.Add(text);
        }

        _archiveGrid.Rows.Clear();
        foreach (DbRowDto row in rows.Take(30))
        {
            DateTime start = ReadDateTimeUtc(row, "BucketStartUtc").ToLocalTime();
            DateTime end = ReadDateTimeUtc(row, "BucketEndUtc").ToLocalTime();
            _archiveGrid.Rows.Add(
                $"{start:HH:mm:ss.fff} – {end:HH:mm:ss.fff}",
                ReadDouble(row, "CpuAvgPercent").ToString("N1", CultureInfo.CurrentCulture),
                $"{ReadDouble(row, "CpuMinPercent"):N1} / {ReadDouble(row, "CpuMaxPercent"):N1}",
                ReadDouble(row, "RamUsedAvgMb").ToString("N0", CultureInfo.CurrentCulture),
                ReadString(row, "Quality"));
        }

        _archiveCountCached = rows.Count;
        UpdateArchiveTransferStatusLine();
    }

    private void AddLiveSampleToGrid(SystemMetricSample sample)
    {
        _liveGrid.Rows.Insert(0,
            sample.TimestampUtc.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture),
            sample.CpuLoadPercent.ToString("N0", CultureInfo.CurrentCulture),
            Math.Round(sample.RamUsedMb, 0).ToString("N0", CultureInfo.CurrentCulture),
            sample.RamFreeMb.ToString("N0", CultureInfo.CurrentCulture),
            sample.Quality);

        while (_liveGrid.Rows.Count > 35)
            _liveGrid.Rows.RemoveAt(_liveGrid.Rows.Count - 1);
    }

    private void UpdateUiState()
    {
        _startButton.Enabled = !_running;
        _stopButton.Enabled = _running || _currentBucket.Count > 0;
        _openArchiveFolderButton.Enabled = File.Exists(_archiveDatabasePath) || Directory.Exists(Path.GetDirectoryName(_archiveDatabasePath));
        _archiveTransferButton.Enabled = _archiveDatabase is not null;
        _archiveTransferButton.Text = _archiveTransferPaused ? "Возобновить передачу" : "Пауза передачи";
        UpdateArchiveTransferStatusLine();
    }

    private void UpdateArchiveTransferStatusLine()
    {
        string collectionState = _running ? "Сбор активен" : "Сбор остановлен";
        string transferState = _archiveTransferPaused ? "передача: ПАУЗА" : "передача: активна";
        string indexState = _lastIndexRoute.Length > 28 ? _lastIndexRoute[..28] : _lastIndexRoute;
        _sourceStateValue.Text = $"{collectionState} | {transferState} | TX:{_rtCommitCount}/{_rtRollbackCount} | EDF miss:{_rtDeadlineMisses} | Outbox:{_outboxCountCached} | архив:{_archiveCountCached} | MVCC:#{_lastMvccSnapshotId} | {indexState}";
        _toolTip.SetToolTip(_sourceStateValue,
            $"{collectionState}. {transferState}. В очереди RT_ArchiveOutbox: {_outboxCountCached}. В отдельной архивной БД: {_archiveCountCached} точек. Пауза не останавливает сбор данных.");
    }

    private void RefreshOutboxCount()
    {
        try
        {
            _outboxCountCached = _operationalDatabase.Scan(OutboxTableName).Count;
        }
        catch (Exception ex)
        {
            Log("Не удалось обновить количество записей Outbox: " + ex.Message);
        }
        UpdateArchiveTransferStatusLine();
    }

    private void ToggleArchiveTransfer()
    {
        if (!_archiveTransferPaused)
        {
            _archiveTransferPaused = true;
            if (!_operationalTransactionActive)
                RefreshOutboxCount();
            Log($"ПЕРЕДАЧА В АРХИВ ПРИОСТАНОВЛЕНА. Сбор продолжает работать; очередь содержит {_outboxCountCached} точек.");
        }
        else
        {
            _archiveTransferPaused = false;
            Log("ПЕРЕДАЧА В АРХИВ ВОЗОБНОВЛЕНА.");
            if (_operationalTransactionActive)
            {
                Log("Текущая транзакция сбора ещё активна. Очередь будет передана после её COMMIT.");
            }
            else
            {
                try
                {
                    FlushArchiveOutbox();
                    Log("Очередь Outbox обработана.");
                }
                catch (Exception ex)
                {
                    // Leave the rows in Outbox. The maintenance timer will retry while transfer is active.
                    Log("ОШИБКА ПЕРЕДАЧИ. Записи сохранены в Outbox и будут отправлены повторно: " + ex.Message);
                }
            }
        }

        UpdateUiState();
        UpdateArchiveTransferStatusLine();
    }

    private void OpenArchiveFolder()
    {
        try
        {
            string? directory = Path.GetDirectoryName(_archiveDatabasePath);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_archiveDatabasePath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log("Не удалось открыть папку архива: " + ex.Message);
        }
    }

    private void RecoverOperationalTransaction()
    {
        if (!_operationalTransactionActive) return;
        try { _operationalDatabase.Rollback(); _rtRollbackCount++; }
        catch { /* The native engine may already have rolled back a failed transaction. */ }
        _operationalTransactionActive = false;
    }

    private static void TryRollback(NativeDatabase database)
    {
        try
        {
            TransactionStateDto state = database.GetTransactionState();
            if (state.Active) database.Rollback();
        }
        catch { /* Preserve the original storage error. */ }
    }

    private static SystemMetricSample ToSystemMetricSample(DbRowDto row)
    {
        return new SystemMetricSample(
            ReadDateTimeUtc(row, "TimestampUtc"),
            ReadInt64(row, "SampleNumber"),
            ReadDouble(row, "CpuLoadPercent"),
            ReadDouble(row, "RamTotalMb"),
            ReadDouble(row, "RamUsedMb"),
            ReadDouble(row, "RamFreeMb"),
            ReadDouble(row, "RamUsagePercent"),
            ReadDouble(row, "ProcessMemoryMb"),
            ReadInt32(row, "ThreadCount"),
            ReadString(row, "Quality"));
    }

    private static DateTime ReadDateTimeUtc(DbRowDto row, string columnName)
    {
        if (!row.Values.TryGetValue(columnName, out JsonElement value) || value.ValueKind != JsonValueKind.Number)
            throw new InvalidDataException($"В записи отсутствует время '{columnName}'.");
        return new DateTime(value.GetInt64(), DateTimeKind.Utc);
    }

    private static double ReadDouble(DbRowDto row, string columnName)
    {
        if (!row.Values.TryGetValue(columnName, out JsonElement value) || value.ValueKind != JsonValueKind.Number)
            return 0;
        return value.GetDouble();
    }

    private static int ReadInt32(DbRowDto row, string columnName)
    {
        if (!row.Values.TryGetValue(columnName, out JsonElement value) || value.ValueKind != JsonValueKind.Number)
            return 0;
        return value.GetInt32();
    }

    private static long ReadInt64(DbRowDto row, string columnName)
    {
        if (!row.Values.TryGetValue(columnName, out JsonElement value) || value.ValueKind != JsonValueKind.Number)
            return 0;
        return value.GetInt64();
    }

    private static string ReadString(DbRowDto row, string columnName)
    {
        if (!row.Values.TryGetValue(columnName, out JsonElement value) || value.ValueKind != JsonValueKind.String)
            return string.Empty;
        return value.GetString() ?? string.Empty;
    }

    private void ShowProcessingError(string operation, Exception ex)
    {
        Log($"ОШИБКА / {operation}: {ex.Message}");
        MessageBox.Show(this, ex.Message, operation, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private void Log(string message)
    {
        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
        string[] lines = _logBox.Lines;
        if (lines.Length > 300)
            _logBox.Lines = lines[^220..];
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_closing) return;
        _closing = true;
        _sampleTimer.Stop();
        _maintenanceTimer.Stop();
        _running = false;
        try
        {
            if (_currentBucket.Count > 0)
            {
                DateTime end = _currentBucket[^1].TimestampUtc.AddMilliseconds(SampleIntervalMs);
                FinalizeCurrentBucket(end, partial: true);
            }
            else if (_operationalTransactionActive)
            {
                _operationalDatabase.Commit();
                _operationalTransactionActive = false;
            }
            if (!_archiveTransferPaused)
                FlushArchiveOutbox();
            else
            {
                RefreshOutboxCount();
                Log($"Передача оставлена на паузе. Очередь из {_outboxCountCached} точек сохранена в основной БД.");
            }
        }
        catch (Exception ex)
        {
            RecoverOperationalTransaction();
            Log("При закрытии осталась ошибка архивации: " + ex.Message);
        }
        finally
        {
            _sampleTimer.Dispose();
            _maintenanceTimer.Dispose();
            try { _archiveDatabase?.Dispose(); }
            catch (Exception ex) { Log("Ошибка закрытия файла архива: " + ex.Message); }
            _archiveDatabase = null;
        }
    }

    private sealed record ArchiveAggregate(
        string BucketKey,
        DateTime BucketStartUtc,
        DateTime BucketEndUtc,
        int DurationMs,
        double CpuAvgPercent,
        double CpuMinPercent,
        double CpuMaxPercent,
        double RamUsedAvgMb,
        double RamFreeAvgMb,
        double RamUsageAvgPercent,
        double ProcessMemoryAvgMb,
        double ThreadCountAvg,
        int SampleCount,
        int WarningCount,
        string Quality)
    {
        public Dictionary<string, object?> ToDatabaseValues() => new(StringComparer.OrdinalIgnoreCase)
        {
            ["BucketKey"] = BucketKey,
            ["BucketStartUtc"] = BucketStartUtc,
            ["BucketEndUtc"] = BucketEndUtc,
            ["DurationMs"] = DurationMs,
            ["CpuAvgPercent"] = CpuAvgPercent,
            ["CpuMinPercent"] = CpuMinPercent,
            ["CpuMaxPercent"] = CpuMaxPercent,
            ["RamUsedAvgMb"] = RamUsedAvgMb,
            ["RamFreeAvgMb"] = RamFreeAvgMb,
            ["RamUsageAvgPercent"] = RamUsageAvgPercent,
            ["ProcessMemoryAvgMb"] = ProcessMemoryAvgMb,
            ["ThreadCountAvg"] = ThreadCountAvg,
            ["SampleCount"] = SampleCount,
            ["WarningCount"] = WarningCount,
            ["Quality"] = Quality
        };

        public static ArchiveAggregate FromSamples(
            IReadOnlyList<SystemMetricSample> samples,
            DateTime bucketStartUtc,
            DateTime bucketEndUtc,
            bool partial)
        {
            if (samples.Count == 0) throw new ArgumentException("Пустой интервал нельзя архивировать.", nameof(samples));

            double Average(Func<SystemMetricSample, double> selector) => samples.Average(selector);
            double cpuMin = samples.Min(sample => sample.CpuLoadPercent);
            double cpuMax = samples.Max(sample => sample.CpuLoadPercent);
            int warningCount = samples.Count(sample => !sample.Quality.Equals("GOOD", StringComparison.OrdinalIgnoreCase));
            string quality = samples.Any(sample => sample.Quality == "BAD")
                ? "BAD"
                : warningCount > 0 ? "WARNING" : "GOOD";
            int durationMs = (int)Math.Clamp((bucketEndUtc - bucketStartUtc).TotalMilliseconds, 1, 1000);
            if (!partial) durationMs = 1000;

            return new ArchiveAggregate(
                bucketStartUtc.Ticks.ToString(CultureInfo.InvariantCulture),
                bucketStartUtc,
                bucketEndUtc,
                durationMs,
                Average(sample => sample.CpuLoadPercent),
                cpuMin,
                cpuMax,
                Average(sample => sample.RamUsedMb),
                Average(sample => sample.RamFreeMb),
                Average(sample => sample.RamUsagePercent),
                Average(sample => sample.ProcessMemoryMb),
                Average(sample => sample.ThreadCount),
                samples.Count,
                warningCount,
                quality);
        }
    }
}
