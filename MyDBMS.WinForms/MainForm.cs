using MyDBMS.WinForms.Interop;
using MyDBMS.WinForms.Modbus;
using MyDBMS.WinForms.UI;
using MyDBMS.WinForms.XMLReader;

namespace MyDBMS.WinForms;

internal sealed class MainForm : Form
{
    private readonly ListBox _tableList = new();
    private readonly DataGridView _grid = new();
    private readonly TextBox _searchBox = new();
    private readonly TextBox _logBox = new();
    private readonly Panel _emptyDatabasePanel = new();
    private readonly Label _databaseName = new();
    private readonly Label _connectionBadge = new();
    private readonly Label _tableNameLabel = new();
    private readonly Label _rowCountValue = new();
    private readonly Label _pageCountValue = new();
    private readonly Label _fileSizeValue = new();
    private readonly ToolStripStatusLabel _statusLabel = new();
    private readonly ToolStripStatusLabel _engineLabel = new();
    private readonly ToolStripStatusLabel _transactionLabel = new();

    private Button _createDatabaseButton = null!;
    private Button _createTableButton = null!;
    private Button _addButton = null!;
    private Button _editButton = null!;
    private Button _deleteButton = null!;
    private ToolStripMenuItem _closeFileMenuItem = null!;
    private ToolStripMenuItem _createTableMenuItem = null!;
    private ToolStripMenuItem _addRecordMenuItem = null!;
    private ToolStripMenuItem _editRecordMenuItem = null!;
    private ToolStripMenuItem _deleteRecordMenuItem = null!;
    private ToolStripMenuItem _refreshMenuItem = null!;
    private ToolStripMenuItem _beginMenuItem = null!;
    private ToolStripMenuItem _commitMenuItem = null!;
    private ToolStripMenuItem _rollbackMenuItem = null!;
    private ToolStripMenuItem _indexMenuItem = null!;
    private ToolStripMenuItem _snapshotMenuItem = null!;
    private ToolStripMenuItem _showSnapshotMenuItem = null!;
    private ToolStripMenuItem _edfMenuItem = null!;
    private ToolStripMenuItem _realtimeMonitorMenuItem = null!;
    private SplitContainer _workspaceSplit = null!;

    private NativeDatabase? _database;
    private string? _databasePath;
    private TableSchemaDto? _currentSchema;
    private List<DbRowDto> _currentRows = new();
    private bool _changingTableSelection;
    private ulong? _lastSnapshotId;

    public MainForm()
    {
        Text = "MyDBMS — система управления базами данных";
        StartPosition = FormStartPosition.CenterScreen;
        // Open maximized so the workspace uses the available display area.
        // The restored window remains resizable and can be made compact.
        MinimumSize = new Size(740, 470);
        Size = new Size(1120, 700);
        WindowState = FormWindowState.Maximized;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.25F);
        BackColor = SystemColors.Control;

        BuildLayout();
        Shown += (_, _) =>
        {
            // Clamp the restored-window minimum to this monitor, including high-DPI screens.
            Rectangle workArea = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(
                Math.Min(MinimumSize.Width, Math.Max(440, workArea.Width - 32)),
                Math.Min(MinimumSize.Height, Math.Max(360, workArea.Height - 48)));

            // Scale splitter measurements for the current monitor DPI.
            float dpiScale = DeviceDpi / 96F;
            int availableSplitWidth = Math.Max(1, _workspaceSplit.Width - _workspaceSplit.SplitterWidth);
            int leftMinimum = (int)Math.Ceiling(160 * dpiScale);
            int rightMinimum = (int)Math.Ceiling(430 * dpiScale);
            if (leftMinimum + rightMinimum > availableSplitWidth)
            {
                leftMinimum = Math.Max(1, (int)(availableSplitWidth * 0.30));
                rightMinimum = Math.Max(1, availableSplitWidth - leftMinimum);
            }
            _workspaceSplit.Panel1MinSize = leftMinimum;
            _workspaceSplit.Panel2MinSize = rightMinimum;
            int maxLeft = _workspaceSplit.Width - _workspaceSplit.Panel2MinSize - _workspaceSplit.SplitterWidth;
            int preferredLeft = (int)Math.Round(210 * dpiScale);
            if (maxLeft >= _workspaceSplit.Panel1MinSize)
                _workspaceSplit.SplitterDistance = Math.Max(_workspaceSplit.Panel1MinSize, Math.Min(preferredLeft, maxLeft));
        };
        UpdateUiState();
        FormClosing += (_, _) => CloseDatabase(silent: true);
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = Padding.Empty,
            Margin = Padding.Empty,
            BackColor = SystemColors.Control
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        Control menu = BuildMenu();
        Control header = BuildHeader();
        Control toolbar = BuildToolbar();
        Control workspace = BuildWorkspace();
        Control status = BuildStatusBar();
        menu.Margin = header.Margin = toolbar.Margin = workspace.Margin = status.Margin = Padding.Empty;
        root.Controls.Add(menu, 0, 0);
        root.Controls.Add(header, 0, 1);
        root.Controls.Add(toolbar, 0, 2);
        root.Controls.Add(workspace, 0, 3);
        root.Controls.Add(status, 0, 4);
    }

    private Control BuildMenu()
    {
        var menu = new MenuStrip
        {
            Dock = DockStyle.Fill,
            GripStyle = ToolStripGripStyle.Hidden,
            BackColor = SystemColors.Control,
            Font = Font,
            Padding = new Padding(6, 1, 0, 1),
            RenderMode = ToolStripRenderMode.System,
            Margin = Padding.Empty
        };

        var file = new ToolStripMenuItem("Файл");
        file.DropDownItems.Add(MenuItem("Создать базу данных…", CreateDatabase));
        file.DropDownItems.Add(MenuItem("Открыть базу данных…", OpenDatabase));
        _closeFileMenuItem = MenuItem("Закрыть базу данных", () => CloseDatabase());
        file.DropDownItems.Add(_closeFileMenuItem);
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(MenuItem("Выход", () => Close()));

        var data = new ToolStripMenuItem("Данные");
        _createTableMenuItem = MenuItem("Создать таблицу…", CreateTable);
        _addRecordMenuItem = MenuItem("Добавить запись…", AddRecord);
        _editRecordMenuItem = MenuItem("Изменить выбранную запись…", EditSelectedRecord);
        _deleteRecordMenuItem = MenuItem("Удалить выбранную запись", DeleteSelectedRecord);
        _refreshMenuItem = MenuItem("Обновить", RefreshCurrentView);
        data.DropDownItems.Add(_createTableMenuItem);
        data.DropDownItems.Add(_addRecordMenuItem);
        data.DropDownItems.Add(_editRecordMenuItem);
        data.DropDownItems.Add(_deleteRecordMenuItem);
        data.DropDownItems.Add(new ToolStripSeparator());
        data.DropDownItems.Add(_refreshMenuItem);

        var transactions = new ToolStripMenuItem("Транзакции");
        _beginMenuItem = MenuItem("BEGIN — начать", BeginTransaction);
        _commitMenuItem = MenuItem("COMMIT — зафиксировать", CommitTransaction);
        _rollbackMenuItem = MenuItem("ROLLBACK — отменить", RollbackTransaction);
        transactions.DropDownItems.Add(_beginMenuItem);
        transactions.DropDownItems.Add(_commitMenuItem);
        transactions.DropDownItems.Add(_rollbackMenuItem);

        var tools = new ToolStripMenuItem("Диагностика и настройка");
        _indexMenuItem = MenuItem("Сравнение индексов…", ManageIndexes);
        _snapshotMenuItem = MenuItem("MVCC — состояние версий…", CaptureSnapshot);
        _showSnapshotMenuItem = MenuItem("MVCC — проверить snapshot…", ShowSnapshot);
        _edfMenuItem = MenuItem("EDF — диагностика очереди…", OpenEdfScheduler);
        _realtimeMonitorMenuItem = MenuItem("Центр данных реального времени…", OpenRealtimeMonitor);
        tools.DropDownItems.Add(_realtimeMonitorMenuItem);
        tools.DropDownItems.Add(new ToolStripSeparator());
        tools.DropDownItems.Add(_indexMenuItem);
        tools.DropDownItems.Add(_snapshotMenuItem);
        tools.DropDownItems.Add(_showSnapshotMenuItem);
        tools.DropDownItems.Add(_edfMenuItem);

        var help = new ToolStripMenuItem("Справка");
        help.DropDownItems.Add(MenuItem("Функции MyDBMS…", () => new HelpDialog().ShowDialog(this)));

        menu.Items.AddRange(new ToolStripItem[] { file, data, transactions, tools, help });
        return menu;
    }

    private static ToolStripMenuItem MenuItem(string text, Action action)
    {
        var item = new ToolStripMenuItem(text);
        item.Click += (_, _) => action();
        return item;
    }

    private Control BuildHeader()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Window,
            Padding = new Padding(16, 5, 16, 5),
            BorderStyle = BorderStyle.FixedSingle,
            Margin = Padding.Empty
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.Controls.Add(layout);

        var title = new Label
        {
            Text = "MyDBMS",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 14F, FontStyle.Bold),
            ForeColor = SystemColors.ControlText,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0)
        };
        layout.Controls.Add(title, 0, 0);

        _connectionBadge.Text = "База не открыта";
        _connectionBadge.AutoSize = true;
        _connectionBadge.ForeColor = SystemColors.GrayText;
        _connectionBadge.TextAlign = ContentAlignment.MiddleRight;
        _connectionBadge.Anchor = AnchorStyles.Right;
        _connectionBadge.Margin = new Padding(0);
        layout.Controls.Add(_connectionBadge, 1, 0);
        return panel;
    }

    private Control BuildToolbar()
    {
        // A compact six-column toolbar keeps all primary actions visible
        // even when the window is restored to its minimum supported width.
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Control,
            Padding = new Padding(8, 4, 8, 4),
            Margin = Padding.Empty
        };
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            BackColor = SystemColors.Control,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        for (int i = 0; i < 6; i++)
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 6F));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(row);

        _createDatabaseButton = MakeButton("Создать", CreateDatabase, "Создать файл базы данных");
        row.Controls.Add(_createDatabaseButton, 0, 0);
        row.Controls.Add(MakeButton("Открыть", OpenDatabase, "Открыть существующую базу данных"), 1, 0);
        _createTableButton = MakeButton("Таблица", CreateTable, "Создать новую таблицу");
        row.Controls.Add(_createTableButton, 2, 0);
        _addButton = MakeButton("Добавить", AddRecord, "Добавить запись в выбранную таблицу");
        row.Controls.Add(_addButton, 3, 0);
        _editButton = MakeButton("Изменить", EditSelectedRecord, "Изменить выбранную запись");
        row.Controls.Add(_editButton, 4, 0);
        _deleteButton = MakeButton("Удалить", DeleteSelectedRecord, "Удалить выбранную запись");
        row.Controls.Add(_deleteButton, 5, 0);
        return panel;
    }

    private Control BuildWorkspace()
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            FixedPanel = FixedPanel.Panel1,
            BorderStyle = BorderStyle.None,
            BackColor = SystemColors.Control,
            SplitterWidth = 5
        };
        _workspaceSplit = split;
        split.Panel1.Padding = new Padding(6, 6, 3, 6);
        split.Panel2.Padding = new Padding(3, 6, 6, 6);
        split.Panel1.Controls.Add(BuildSidebar());
        split.Panel2.Controls.Add(BuildMainContent());
        return split;
    }

    private Control BuildSidebar()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Window,
            Padding = new Padding(8),
            BorderStyle = BorderStyle.FixedSingle
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(layout);

        layout.Controls.Add(new Label
        {
            Text = "Таблицы",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 10F, FontStyle.Bold),
            ForeColor = SystemColors.ControlText,
            Margin = new Padding(0, 0, 0, 8)
        }, 0, 0);

        _databaseName.Text = "Файл не выбран";
        _databaseName.AutoSize = false;
        _databaseName.Dock = DockStyle.Fill;
        _databaseName.Height = 30;
        _databaseName.AutoEllipsis = true;
        _databaseName.ForeColor = SystemColors.GrayText;
        _databaseName.Font = Font;
        _databaseName.Margin = new Padding(0, 0, 0, 8);
        _databaseName.TextAlign = ContentAlignment.MiddleLeft;
        layout.Controls.Add(_databaseName, 0, 1);

        _tableList.Dock = DockStyle.Fill;
        _tableList.BorderStyle = BorderStyle.FixedSingle;
        _tableList.BackColor = SystemColors.Window;
        _tableList.ForeColor = SystemColors.WindowText;
        _tableList.Font = Font;
        _tableList.IntegralHeight = false;
        _tableList.HorizontalScrollbar = true;
        _tableList.ItemHeight = 24;
        _tableList.SelectedIndexChanged += (_, _) =>
        {
            if (!_changingTableSelection && _tableList.SelectedItem is TableSummaryDto table)
                LoadSelectedTable(table.Name);
        };
        layout.Controls.Add(_tableList, 0, 2);
        return panel;
    }

    private Control BuildMainContent()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Window,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8)
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        panel.Controls.Add(layout);

        _tableNameLabel.Text = "Выберите таблицу";
        _tableNameLabel.AutoSize = false;
        _tableNameLabel.Dock = DockStyle.Fill;
        _tableNameLabel.Font = new Font("Segoe UI", 11F, FontStyle.Bold);
        _tableNameLabel.ForeColor = SystemColors.ControlText;
        _tableNameLabel.AutoEllipsis = true;
        _tableNameLabel.TextAlign = ContentAlignment.MiddleLeft;
        _tableNameLabel.Margin = new Padding(0);
        layout.Controls.Add(_tableNameLabel, 0, 0);

        _searchBox.Dock = DockStyle.Fill;
        _searchBox.PlaceholderText = "Поиск по строкам...";
        _searchBox.BorderStyle = BorderStyle.FixedSingle;
        _searchBox.Margin = new Padding(0, 1, 0, 3);
        _searchBox.TextChanged += (_, _) => RenderGrid();
        layout.Controls.Add(_searchBox, 0, 1);

        var metrics = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
        foreach (var label in new[] { _rowCountValue, _pageCountValue, _fileSizeValue })
        {
            label.AutoSize = false;
            label.Dock = DockStyle.Fill;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.Font = new Font("Segoe UI", 8.5F);
            label.ForeColor = SystemColors.ControlText;
            label.Margin = new Padding(0, 0, 6, 0);
            label.AutoEllipsis = true;
        }
        _rowCountValue.Text = "Строк: —";
        _pageCountValue.Text = "Страницы: —";
        _fileSizeValue.Text = "Размер: —";
        metrics.Controls.Add(_rowCountValue, 0, 0);
        metrics.Controls.Add(_pageCountValue, 1, 0);
        metrics.Controls.Add(_fileSizeValue, 2, 0);
        _toolTip.SetToolTip(_rowCountValue, "Количество записей в выбранной таблице.");
        _toolTip.SetToolTip(_pageCountValue, "Количество страниц данных и общее количество страниц файла.");
        _toolTip.SetToolTip(_fileSizeValue, "Размер файла базы данных.");
        layout.Controls.Add(metrics, 0, 2);

        ConfigureGrid();
        _grid.BorderStyle = BorderStyle.FixedSingle;
        _grid.BackgroundColor = SystemColors.Window;
        _grid.Margin = Padding.Empty;
        var tableContent = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = SystemColors.Window };
        tableContent.Controls.Add(_grid);
        BuildEmptyDatabasePanel();
        tableContent.Controls.Add(_emptyDatabasePanel);
        layout.Controls.Add(tableContent, 0, 3);

        var logPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 0), Margin = Padding.Empty };
        var logLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        logLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        logLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        logLayout.Controls.Add(new Label
        {
            Text = "Журнал операций",
            AutoSize = true,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
            ForeColor = SystemColors.ControlText,
            Margin = new Padding(0, 0, 0, 1)
        }, 0, 0);
        _logBox.Dock = DockStyle.Fill;
        _logBox.Multiline = true;
        _logBox.ReadOnly = true;
        _logBox.BorderStyle = BorderStyle.FixedSingle;
        _logBox.BackColor = SystemColors.Window;
        _logBox.ForeColor = SystemColors.WindowText;
        _logBox.Font = new Font("Consolas", 8F);
        _logBox.ScrollBars = ScrollBars.Vertical;
        logLayout.Controls.Add(_logBox, 0, 1);
        logPanel.Controls.Add(logLayout);
        layout.Controls.Add(logPanel, 0, 4);
        return panel;
    }

    private void BuildEmptyDatabasePanel()
    {
        _emptyDatabasePanel.Dock = DockStyle.Fill;
        _emptyDatabasePanel.BackColor = SystemColors.Window;

        var content = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 3,
            Anchor = AnchorStyles.None,
            Padding = new Padding(12),
            BackColor = SystemColors.Window
        };
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.Controls.Add(new Label
        {
            Text = "В этой базе пока нет таблиц",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 14F, FontStyle.Bold),
            ForeColor = SystemColors.ControlText,
            Anchor = AnchorStyles.None,
            Margin = new Padding(0, 0, 0, 8)
        }, 0, 0);
        content.Controls.Add(new Label
        {
            Text = "Можно настроить опрос Modbus-устройств и сбор данных.",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Anchor = AnchorStyles.None,
            Margin = new Padding(0, 0, 0, 16)
        }, 0, 1);

        var collectButton = new Button
        {
            Text = "Собрать данные с Modbus устройств",
            AutoSize = true,
            Height = 36,
            UseVisualStyleBackColor = true,
            Padding = new Padding(12, 0, 12, 0),
            Anchor = AnchorStyles.None,
            Cursor = Cursors.Hand
        };
        collectButton.Click += (_, _) => OpenModbusCollectionSetup();
        content.Controls.Add(collectButton, 0, 2);

        var center = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 1,
            BackColor = SystemColors.Window
        };
        center.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        center.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        center.Controls.Add(content, 0, 0);
        _emptyDatabasePanel.Controls.Add(center);
    }

    private async void OpenModbusCollectionSetup()
    {
        if (_database is null || _tableList.Items.Count > 0) return;
        DialogResult result;
        int pollingDelayMilliseconds;
        using (var dialog = new ModbusCollectionSetupDialog())
        {
            result = dialog.ShowDialog(this);
            pollingDelayMilliseconds = dialog.PollingDelayMilliseconds;
        }

        if (result != DialogResult.OK) return;

        try
        {
            using var facade = new ModbusPollingFacade(_database);
            ModbusConfiguration configuration = facade.LoadConfiguration();
            ModbusServerConfiguration server = configuration.Servers.FirstOrDefault()
                ?? throw new InvalidDataException("В XML не найден сервер Modbus.");
            if (string.IsNullOrWhiteSpace(server.CommPort))
                throw new InvalidDataException($"Для сервера '{server.Name}' не задан COM-порт.");
            if (!server.BaudRate.HasValue)
                throw new InvalidDataException($"Для сервера '{server.Name}' не задана скорость порта.");

            int sensorCount = configuration.Devices.Sum(device => device.Sensors.Count);
            Log($"Прочитана Modbus-конфигурация: {configuration.Devices.Count} устройств, {sensorCount} регистров. Таблица '{ModbusReadingsTableManager.TableName}' подготовлена.");
            SetStatus("Запуск опроса Modbus.");

            using (var pollingWindow = new ModbusCollectionPlaceholderDialog(
                facade, _database, server.CommPort, server.BaudRate.Value, pollingDelayMilliseconds))
            {
                pollingWindow.ShowDialog(this);
            }

            await facade.StopAsync();
            RefreshTables(ModbusReadingsTableManager.TableName);
            RefreshDiagnostics();
            SetStatus("Опрос Modbus остановлен. Полученные показания сохранены.");
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private Control BuildStatusBar()
    {
        var strip = new StatusStrip
        {
            Dock = DockStyle.Fill,
            SizingGrip = false,
            BackColor = SystemColors.Control,
            Padding = new Padding(8, 0, 8, 0),
            RenderMode = ToolStripRenderMode.System,
            Margin = Padding.Empty
        };
        _statusLabel.Text = "Готово";
        _statusLabel.Spring = true;
        _statusLabel.ForeColor = SystemColors.ControlText;
        _engineLabel.Text = "C++";
        _engineLabel.ForeColor = SystemColors.GrayText;
        _transactionLabel.Text = "TX: нет";
        _transactionLabel.ForeColor = SystemColors.ControlText;
        strip.Items.Add(_statusLabel);
        strip.Items.Add(_transactionLabel);
        strip.Items.Add(new ToolStripStatusLabel { Text = "  |  " });
        strip.Items.Add(_engineLabel);
        return strip;
    }

    private void ConfigureGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.BackgroundColor = SystemColors.Window;
        _grid.BorderStyle = BorderStyle.FixedSingle;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.ReadOnly = true;
        _grid.MultiSelect = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.ScrollBars = ScrollBars.Both;
        _grid.ShowCellToolTips = true;
        _grid.RowHeadersVisible = false;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        _grid.RowTemplate.Height = 28;
        _grid.ColumnHeadersHeight = 42;
        _grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _grid.EnableHeadersVisualStyles = true;
        _grid.DefaultCellStyle.Font = Font;
        _grid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        _grid.DefaultCellStyle.SelectionBackColor = SystemColors.Highlight;
        _grid.DefaultCellStyle.SelectionForeColor = SystemColors.HighlightText;
        _grid.AlternatingRowsDefaultCellStyle.BackColor = SystemColors.Window;
        _grid.GridColor = SystemColors.ControlLight;
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) EditSelectedRecord(); };
        _grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0)
                e.ToolTipText = Convert.ToString(_grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value) ?? string.Empty;
        };
        _grid.SelectionChanged += (_, _) => UpdateUiState();
    }

    private Button MakeButton(string text, Action action, string tooltip)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = false,
            Dock = DockStyle.Fill,
            MinimumSize = new Size(0, 30),
            FlatStyle = FlatStyle.Standard,
            UseVisualStyleBackColor = true,
            Font = new Font("Segoe UI", 8.5F),
            Padding = new Padding(2, 0, 2, 0),
            Margin = new Padding(2, 0, 2, 0),
            Cursor = Cursors.Hand
        };
        button.Click += (_, _) => action();
        _toolTip.SetToolTip(button, tooltip);
        return button;
    }

    private readonly ToolTip _toolTip = new();

    private void CreateDatabase()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Создать базу данных MyDBMS",
            Filter = "Файл базы данных MyDBMS (*.db)|*.db|Все файлы (*.*)|*.*",
            DefaultExt = "db",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = "MyDatabase.db"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        RunOperation("Создание базы данных", () =>
        {
            CloseDatabase(silent: true);
            _database = NativeDatabase.Create(dialog.FileName);
            _databasePath = Path.GetFullPath(dialog.FileName);
            Log($"Создана база данных: {_databasePath}");
            RefreshTables();
            RefreshDiagnostics();
            UpdateUiState();
            SetStatus("Новая база данных создана.");
        });
    }

    private void OpenDatabase()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Открыть базу данных MyDBMS",
            Filter = "Файлы базы данных (*.db)|*.db|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        RunOperation("Открытие базы данных", () =>
        {
            CloseDatabase(silent: true);
            _database = NativeDatabase.Open(dialog.FileName);
            _databasePath = Path.GetFullPath(dialog.FileName);
            Log($"Открыта база данных: {_databasePath}");
            RefreshTables();
            var openDiagnostics = _database.GetDiagnostics();
            if (!string.Equals(openDiagnostics.LastRecoveryAction, "none", StringComparison.OrdinalIgnoreCase))
                Log($"Recovery: {openDiagnostics.LastRecoveryAction}");
            RefreshDiagnostics();
            UpdateUiState();
            SetStatus("База данных открыта через C++ ядро.");
        });
    }

    private void CloseDatabase(bool silent = false)
    {
        if (_database is null) return;
        try
        {
            _database.Close();
            Log("База данных штатно закрыта.");
            if (!silent) SetStatus("База данных закрыта.");
        }
        catch (Exception ex)
        {
            if (!silent) ShowError(ex);
        }
        finally
        {
            _database = null;
            _databasePath = null;
            _lastSnapshotId = null;
            _currentSchema = null;
            _currentRows.Clear();
            _tableList.Items.Clear();
            _grid.Columns.Clear();
            _grid.Rows.Clear();
            _databaseName.Text = "Файл не выбран";
            _tableNameLabel.Text = "Выберите таблицу";
            _toolTip.SetToolTip(_tableNameLabel, string.Empty);
            _rowCountValue.Text = "Строк: —";
            _pageCountValue.Text = "Страницы: —";
            _fileSizeValue.Text = "Размер: —";
            _connectionBadge.Text = "База не открыта";
            _connectionBadge.ForeColor = SystemColors.GrayText;
            _changingTableSelection = true;
            _tableList.ClearSelected();
            _changingTableSelection = false;
            UpdateUiState();
        }
    }

    private void CreateTable()
    {
        if (_database is null) return;
        using var dialog = new CreateTableDialog();
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        RunOperation("Создание таблицы", () =>
        {
            _database.CreateTable(dialog.TableName, dialog.Columns);
            Log($"Создана таблица '{dialog.TableName}' ({dialog.Columns.Count} столбцов).");
            RefreshTables(dialog.TableName);
            RefreshDiagnostics();
            SetStatus($"Таблица '{dialog.TableName}' создана.");
        });
    }

    private void AddRecord()
    {
        if (_database is null || _currentSchema is null || IsAutomaticallyManagedTable(_currentSchema.Name)) return;
        using var dialog = new RecordEditorDialog(_currentSchema);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        RunOperation("Добавление записи", () =>
        {
            Guid id = _database.Insert(_currentSchema.Name, dialog.Values);
            Log($"INSERT: добавлена запись {id} в '{_currentSchema.Name}'.");
            RefreshCurrentTable();
            RefreshTables(_currentSchema.Name);
            RefreshDiagnostics();
            SetStatus("Запись добавлена и сохранена.");
        });
    }

    private void EditSelectedRecord()
    {
        if (_database is null || _currentSchema is null || IsAutomaticallyManagedTable(_currentSchema.Name) || _grid.CurrentRow?.Tag is not DbRowDto row) return;
        using var dialog = new RecordEditorDialog(_currentSchema, row.ToEditableValues(_currentSchema));
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        RunOperation("Изменение записи", () =>
        {
            _database.Update(_currentSchema.Name, row.Id, dialog.Values);
            Log($"UPDATE: изменена запись {row.Id} в '{_currentSchema.Name}'.");
            RefreshCurrentTable();
            RefreshTables(_currentSchema.Name);
            RefreshDiagnostics();
            SetStatus("Изменения записи сохранены.");
        });
    }

    private void DeleteSelectedRecord()
    {
        if (_database is null || _currentSchema is null || IsAutomaticallyManagedTable(_currentSchema.Name) || _grid.CurrentRow?.Tag is not DbRowDto row) return;
        var answer = MessageBox.Show(this,
            $"Удалить выбранную запись из таблицы '{_currentSchema.Name}'?\n\nID: {row.Id}",
            "Подтверждение удаления", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer != DialogResult.Yes) return;
        RunOperation("Удаление записи", () =>
        {
            _database.Delete(_currentSchema.Name, row.Id);
            Log($"DELETE: удалена запись {row.Id} из '{_currentSchema.Name}'.");
            RefreshCurrentTable();
            RefreshTables(_currentSchema.Name);
            RefreshDiagnostics();
            SetStatus("Запись удалена.");
        });
    }

    private void RefreshCurrentView()
    {
        if (_database is null) return;
        RunOperation("Обновление данных", () =>
        {
            string? selected = _currentSchema?.Name;
            RefreshTables(selected);
            if (selected is not null) LoadSelectedTable(selected);
            RefreshDiagnostics();
            Log("Выполнено обновление отображаемых данных из файла БД.");
            SetStatus("Данные обновлены.");
        });
    }

    private void RefreshTables(string? selectName = null)
    {
        if (_database is null) return;
        var tables = _database.ListTables();
        _changingTableSelection = true;
        _tableList.BeginUpdate();
        _tableList.Items.Clear();
        foreach (var table in tables) _tableList.Items.Add(table);
        _tableList.EndUpdate();
        if (selectName is not null)
        {
            for (int i = 0; i < _tableList.Items.Count; i++)
            {
                if (_tableList.Items[i] is TableSummaryDto item && item.Name.Equals(selectName, StringComparison.OrdinalIgnoreCase))
                {
                    _tableList.SelectedIndex = i;
                    break;
                }
            }
        }
        if (_tableList.SelectedIndex < 0 && _tableList.Items.Count > 0) _tableList.SelectedIndex = 0;
        _changingTableSelection = false;

        _databaseName.Text = Path.GetFileName(_databasePath ?? "База данных");
        if (_tableList.SelectedItem is TableSummaryDto selected)
            LoadSelectedTable(selected.Name);
        else
        {
            _currentSchema = null;
            _currentRows.Clear();
            _grid.Columns.Clear();
            _grid.Rows.Clear();
            _tableNameLabel.Text = "В базе пока нет таблиц";
            _toolTip.SetToolTip(_tableNameLabel, string.Empty);
            _rowCountValue.Text = "Строк: 0";
        }
        UpdateUiState();
    }

    private void LoadSelectedTable(string tableName)
    {
        if (_database is null) return;
        try
        {
            _currentSchema = _database.GetSchema(tableName);
            _currentRows = _database.Scan(tableName);
            _tableNameLabel.Text = _currentSchema.Name;
            _toolTip.SetToolTip(_tableNameLabel, _currentSchema.Name);
            ConfigureGridColumns(_currentSchema);
            RenderGrid();
            _rowCountValue.Text = $"Строк: {_currentRows.Count:N0}";
            UpdateUiState();
            if (IsAutomaticallyManagedTable(tableName))
                SetStatus($"Таблица '{tableName}' заполняется автоматически модулем RT Monitor. Ручное редактирование отключено.");
            else
                SetStatus($"Открыта таблица '{tableName}'. Строк: {_currentRows.Count:N0}.");
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private const int MaxVisibleTableColumns = 4;

    private void ConfigureGridColumns(TableSchemaDto schema)
    {
        _grid.Columns.Clear();
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "__Ordinal",
            HeaderText = "№",
            Visible = true,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            MinimumWidth = 55,
            FillWeight = 8
        });

        HashSet<string> visibleNames = GetVisibleColumnNames(schema);
        foreach (var column in schema.Columns)
        {
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = column.Name,
                HeaderText = column.IsPrimaryKey ? $"{column.Name} (PK)" : column.Name,
                ToolTipText = column.IsPrimaryKey ? $"{column.Name} — первичный ключ" : column.Name,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                MinimumWidth = 80,
                Visible = visibleNames.Contains(column.Name)
            });
        }

        string hiddenHint = schema.Columns.Count > MaxVisibleTableColumns
            ? $"Показаны {visibleNames.Count} из {schema.Columns.Count} столбцов. Все поля сохранены в БД; остальные скрыты только в представлении."
            : $"Столбцов: {schema.Columns.Count}.";
        _toolTip.SetToolTip(_tableNameLabel, $"{schema.Name}. {hiddenHint}");
    }

    private static HashSet<string> GetVisibleColumnNames(TableSchemaDto schema)
    {
        // For generated RT tables, prioritize the fields that are most useful for a quick visual check.
        string[]? preferred = schema.Name.Equals("RT_SystemMetrics", StringComparison.OrdinalIgnoreCase)
            ? new[] { "TimestampUtc", "CpuLoadPercent", "RamUsedMb", "Quality" }
            : schema.Name.Equals("RT_ArchiveOutbox", StringComparison.OrdinalIgnoreCase) ||
              schema.Name.Equals("RT_SystemMetricsArchive", StringComparison.OrdinalIgnoreCase)
                ? new[] { "BucketStartUtc", "CpuAvgPercent", "CpuMinPercent", "CpuMaxPercent" }
                : null;

        IEnumerable<string> selected = preferred is null
            ? schema.Columns.Take(MaxVisibleTableColumns).Select(column => column.Name)
            : preferred.Where(name => schema.Columns.Any(column =>
                column.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));

        return new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
    }

    private void RenderGrid()
    {
        _grid.Rows.Clear();
        if (_currentSchema is null) return;
        string search = _searchBox.Text.Trim();
        for (int rowIndex = 0; rowIndex < _currentRows.Count; rowIndex++)
        {
            var row = _currentRows[rowIndex];
            var display = new object?[_currentSchema.Columns.Count + 1];
            display[0] = rowIndex + 1;

            for (int i = 0; i < _currentSchema.Columns.Count; i++)
            {
                var column = _currentSchema.Columns[i];
                object? value = row.GetDisplayValue(column);

                if (column.Name.Equals("CpuLoadPercent", StringComparison.OrdinalIgnoreCase) &&
                    value is double cpu)
                    value = Math.Round(cpu, 0).ToString("0", System.Globalization.CultureInfo.CurrentCulture);
                else if (column.Name.Equals("RamUsedMb", StringComparison.OrdinalIgnoreCase) &&
                         value is double ram)
                    value = Math.Round(ram, 0).ToString("0", System.Globalization.CultureInfo.CurrentCulture);

                display[i + 1] = value;
            }

            if (!string.IsNullOrEmpty(search) &&
                !display.Skip(1).Any(value =>
                    Convert.ToString(value)?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true))
                continue;

            int index = _grid.Rows.Add(display);
            _grid.Rows[index].Tag = row;
        }
        _rowCountValue.Text = $"Строк: {_currentRows.Count:N0}";
        UpdateUiState();
    }

    private void RefreshCurrentTable()
    {
        if (_database is null || _currentSchema is null) return;
        string name = _currentSchema.Name;
        _currentSchema = _database.GetSchema(name);
        _currentRows = _database.Scan(name);
        ConfigureGridColumns(_currentSchema);
        RenderGrid();
    }

    private void RefreshDiagnostics()
    {
        if (_database is null) return;
        var diagnostics = _database.GetDiagnostics();
        _pageCountValue.Text = $"Стр.: {diagnostics.DataPageCount}/{diagnostics.PageCount}";
        _fileSizeValue.Text = $"Размер: {diagnostics.FileSizeText}";
        _toolTip.SetToolTip(_pageCountValue, $"Страниц данных: {diagnostics.DataPageCount:N0}. Всего страниц: {diagnostics.PageCount:N0}.");
        _toolTip.SetToolTip(_fileSizeValue, $"Размер файла базы данных: {diagnostics.FileSizeText}.");
    }

    private static bool IsAutomaticallyManagedTable(string tableName) =>
        tableName.Equals("RT_SystemMetrics", StringComparison.OrdinalIgnoreCase) ||
        tableName.Equals("RT_ArchiveOutbox", StringComparison.OrdinalIgnoreCase);

    private void UpdateUiState()
    {
        bool opened = _database is not null;
        _emptyDatabasePanel.Visible = opened && _tableList.Items.Count == 0;
        if (_emptyDatabasePanel.Visible) _emptyDatabasePanel.BringToFront();
        bool hasTable = opened && _currentSchema is not null;
        bool systemManagedTable = hasTable && IsAutomaticallyManagedTable(_currentSchema!.Name);
        bool hasEditableTable = hasTable && !systemManagedTable;
        bool hasRow = hasTable && _grid.CurrentRow?.Tag is DbRowDto;
        _closeFileMenuItem.Enabled = opened;
        _refreshMenuItem.Enabled = opened;
        _createDatabaseButton.Enabled = true;
        _tableList.Enabled = opened;
        _searchBox.Enabled = hasTable;
        _snapshotMenuItem.Enabled = opened;
        _showSnapshotMenuItem.Enabled = hasTable && _lastSnapshotId.HasValue;
        _edfMenuItem.Enabled = opened;
        _realtimeMonitorMenuItem.Enabled = opened;
        _databaseName.Text = opened ? Path.GetFileName(_databasePath ?? "База данных") : "Файл не выбран";
        _toolTip.SetToolTip(_databaseName, _databasePath ?? "Файл базы данных не выбран");
        _toolTip.SetToolTip(_searchBox, "Локальный поиск по уже загруженным строкам выбранной таблицы.");
        string recordActionHint = systemManagedTable
            ? "Эта таблица заполняется автоматически модулем RT Monitor. Ручное добавление, изменение и удаление отключены."
            : "Добавить запись в выбранную таблицу.";
        _toolTip.SetToolTip(_addButton, recordActionHint);
        _toolTip.SetToolTip(_editButton, systemManagedTable ? recordActionHint : "Изменить выбранную запись.");
        _toolTip.SetToolTip(_deleteButton, systemManagedTable ? recordActionHint : "Удалить выбранную запись.");
        _addRecordMenuItem.ToolTipText = recordActionHint;
        _editRecordMenuItem.ToolTipText = systemManagedTable ? recordActionHint : "Изменить выбранную запись.";
        _deleteRecordMenuItem.ToolTipText = systemManagedTable ? recordActionHint : "Удалить выбранную запись.";
        if (opened)
        {
            _connectionBadge.Text = "База открыта";
            _connectionBadge.ForeColor = SystemColors.ControlText;
            try
            {
                var tx = _database!.GetTransactionState();
                bool writesAllowed = !tx.Failed;
                _createTableButton.Enabled = writesAllowed;
                _createTableMenuItem.Enabled = writesAllowed;
                _addButton.Enabled = hasEditableTable && writesAllowed;
                _addRecordMenuItem.Enabled = hasEditableTable && writesAllowed;
                _editButton.Enabled = hasRow && hasEditableTable && writesAllowed;
                _editRecordMenuItem.Enabled = hasRow && hasEditableTable && writesAllowed;
                _deleteButton.Enabled = hasRow && hasEditableTable && writesAllowed;
                _deleteRecordMenuItem.Enabled = hasRow && hasEditableTable && writesAllowed;
                _indexMenuItem.Enabled = hasTable;
                _beginMenuItem.Enabled = !tx.Active;
                _commitMenuItem.Enabled = tx.Active && !tx.Failed;
                _rollbackMenuItem.Enabled = tx.Active;
                _transactionLabel.Text = tx.Active
                    ? (tx.Failed ? "TX: ошибка" : "TX: активна")
                    : "TX: нет";
                _transactionLabel.ToolTipText = tx.Active
                    ? $"Активная транзакция #{tx.TransactionId}. Состояние: {(tx.Failed ? "ошибка — требуется ROLLBACK" : "активна")}."
                    : $"Активной транзакции нет. Последняя фиксация: #{tx.LastCommittedTransactionId}.";
                _transactionLabel.ForeColor = SystemColors.ControlText;
            }
            catch
            {
                _createTableButton.Enabled = true;
                _createTableMenuItem.Enabled = true;
                _addButton.Enabled = hasEditableTable;
                _addRecordMenuItem.Enabled = hasEditableTable;
                _editButton.Enabled = hasRow && hasEditableTable;
                _editRecordMenuItem.Enabled = hasRow && hasEditableTable;
                _deleteButton.Enabled = hasRow && hasEditableTable;
                _deleteRecordMenuItem.Enabled = hasRow && hasEditableTable;
                _indexMenuItem.Enabled = hasTable;
                _beginMenuItem.Enabled = true;
                _commitMenuItem.Enabled = false;
                _rollbackMenuItem.Enabled = false;
                _transactionLabel.Text = "TX: недоступно";
                _transactionLabel.ToolTipText = "Не удалось получить состояние транзакции.";
            }
        }
        else
        {
            _connectionBadge.Text = "База не открыта";
            _connectionBadge.ForeColor = SystemColors.GrayText;
            _createTableButton.Enabled = false;
            _createTableMenuItem.Enabled = false;
            _addButton.Enabled = false;
            _addRecordMenuItem.Enabled = false;
            _editButton.Enabled = false;
            _editRecordMenuItem.Enabled = false;
            _deleteButton.Enabled = false;
            _deleteRecordMenuItem.Enabled = false;
            _beginMenuItem.Enabled = false;
            _commitMenuItem.Enabled = false;
            _rollbackMenuItem.Enabled = false;
            _indexMenuItem.Enabled = false;
            _snapshotMenuItem.Enabled = false;
            _showSnapshotMenuItem.Enabled = false;
            _edfMenuItem.Enabled = false;
            _realtimeMonitorMenuItem.Enabled = false;
            _transactionLabel.Text = "TX: нет";
            _transactionLabel.ToolTipText = "База данных не открыта.";
            _transactionLabel.ForeColor = SystemColors.ControlText;
        }
    }

    private void BeginTransaction()
    {
        if (_database is null) return;
        using var dialog = new TransactionOptionsDialog();
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        RunOperation("BEGIN", () =>
        {
            _database.Begin(dialog.IsolationLevel);
            Log($"BEGIN: начата транзакция, уровень изоляции {dialog.IsolationLevel}.");
            RefreshDiagnostics();
            UpdateUiState();
            SetStatus("Транзакция начата. Изменения будут зафиксированы только после COMMIT.");
        });
    }

    private void CommitTransaction()
    {
        if (_database is null) return;
        RunOperation("COMMIT", () =>
        {
            _database.Commit();
            Log("COMMIT: транзакция зафиксирована в журнале и файле БД.");
            if (_currentSchema is not null) RefreshCurrentTable();
            RefreshTables(_currentSchema?.Name);
            RefreshDiagnostics();
            UpdateUiState();
            SetStatus("COMMIT выполнен. Изменения зафиксированы.");
        });
    }

    private void RollbackTransaction()
    {
        if (_database is null) return;
        RunOperation("ROLLBACK", () =>
        {
            _database.Rollback();
            Log("ROLLBACK: изменения отменены, before-image восстановлен.");
            RefreshTables(_currentSchema?.Name);
            RefreshDiagnostics();
            UpdateUiState();
            SetStatus("ROLLBACK выполнен. База возвращена к состоянию до BEGIN.");
        });
    }

    private void ManageIndexes()
    {
        if (_database is null || _currentSchema is null) return;
        using var dialog = new IndexManagerDialog(_database, _currentSchema);
        dialog.ShowDialog(this);
        RefreshDiagnostics();
        UpdateUiState();
    }

    private void CaptureSnapshot()
    {
        if (_database is null) return;
        RunOperation("MVCC snapshot", () =>
        {
            _lastSnapshotId = _database.GetSnapshotId();
            Log($"MVCC: сохранён snapshot ID {_lastSnapshotId.Value}.");
            UpdateUiState();
            SetStatus($"Снимок MVCC #{_lastSnapshotId.Value} сохранён.");
        });
    }

    private void ShowSnapshot()
    {
        if (_database is null || _currentSchema is null || !_lastSnapshotId.HasValue) return;
        RunOperation("Просмотр MVCC snapshot", () =>
        {
            var rows = _database.ScanAtSnapshot(_currentSchema.Name, _lastSnapshotId.Value);
            Log($"MVCC: прочитано {rows.Count:N0} строк на snapshot #{_lastSnapshotId.Value}.");
            using var viewer = new SnapshotViewerDialog(_currentSchema, _lastSnapshotId.Value, rows);
            viewer.ShowDialog(this);
        });
    }

    private void OpenEdfScheduler()
    {
        if (_database is null) return;
        using var dialog = new EdfSchedulerDialog(_database);
        dialog.ShowDialog(this);
        RefreshDiagnostics();
    }

    private void OpenRealtimeMonitor()
    {
        if (_database is null || string.IsNullOrWhiteSpace(_databasePath)) return;

        try
        {
            var transaction = _database.GetTransactionState();
            if (transaction.Active || transaction.Failed)
            {
                MessageBox.Show(this,
                    "Перед запуском RT-мониторинга завершите текущую транзакцию основной БД через COMMIT или ROLLBACK.",
                    "MyDBMS — RT Monitor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            using var dialog = new RealtimeMonitorForm(_database, _databasePath);
            dialog.ShowDialog(this);
            RefreshTables("RT_SystemMetrics");
            RefreshDiagnostics();
            UpdateUiState();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void RunOperation(string name, Action operation)
    {
        try { operation(); }
        catch (Exception ex)
        {
            Log($"ОШИБКА / {name}: {ex.Message}");
            SetStatus($"Ошибка: {name}.");
            MessageBox.Show(this, ex.Message, name, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowError(Exception ex)
    {
        Log($"ОШИБКА: {ex.Message}");
        SetStatus("Операция завершилась ошибкой.");
        MessageBox.Show(this, ex.Message, "MyDBMS", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private void Log(string message)
    {
        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        var lines = _logBox.Lines;
        if (lines.Length > 250) _logBox.Lines = lines.Skip(lines.Length - 200).ToArray();
    }

    private void SetStatus(string message)
    {
        _statusLabel.Text = message.Length > 42 ? message[..39] + "…" : message;
        _statusLabel.ToolTipText = message;
    }
}
