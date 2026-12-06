using System.Globalization;
using System.Text.Json;
using MyDBMS.WinForms.Interop;

namespace MyDBMS.WinForms.UI;

/// <summary>
/// Простое окно сравнения точечного поиска по временным B-Tree и T-Tree.
/// Для эксперимента индексы строятся в памяти и не меняют рабочую БД.
/// Значения CPU/RAM и времени нормализуются так же, как отображаются в таблице.
/// </summary>
internal sealed class IndexManagerDialog : Form
{
    private readonly NativeDatabase _database;
    private readonly TableSchemaDto _schema;

    private readonly ComboBox _column = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        IntegralHeight = false
    };
    private readonly TextBox _searchValue = new();
    private readonly NumericUpDown _iterations = new()
    {
        Minimum = 1,
        Maximum = 1_000_000,
        Increment = 100,
        Value = 10_000,
        ThousandsSeparator = true
    };
    private readonly Button _compareButton = new()
    {
        Text = "Сравнить",
        AutoSize = true,
        MinimumSize = new Size(120, 32)
    };
    private readonly Label _status = new()
    {
        AutoSize = true,
        Text = "Выбери столбец и значение."
    };
    private readonly Label _bSummary = new() { AutoSize = true, Text = "Среднее: —   Найдено: —" };
    private readonly Label _tSummary = new() { AutoSize = true, Text = "Среднее: —   Найдено: —" };
    private readonly DataGridView _bResults = new();
    private readonly DataGridView _tResults = new();

    private sealed class ColumnOption
    {
        public ColumnSchemaDto Column { get; }
        public ColumnOption(ColumnSchemaDto column) => Column = column;
        public override string ToString() => Column.Name;
    }

    public IndexManagerDialog(NativeDatabase database, TableSchemaDto schema)
    {
        _database = database;
        _schema = schema;

        Text = $"Сравнение индексов — {schema.Name}";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(920, 640);
        Size = new Size(1120, 760);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.25F);

        BuildLayout();
        LoadColumns();
        _column.SelectedIndexChanged += (_, _) => FillSuggestedValue();
        FillSuggestedValue();
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 180));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);

        var inputGroup = new GroupBox
        {
            Text = "Параметры поиска",
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            Margin = new Padding(0, 0, 0, 10)
        };

        var input = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 3,
            Padding = Padding.Empty,
            Margin = Padding.Empty
        };
        input.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 105));
        input.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
        input.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 105));
        input.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
        input.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        input.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        input.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));

        AddField(input, 0, 0, "Столбец", _column);
        AddField(input, 0, 2, "Повторений", _iterations);

        var valueLabel = CreateFieldLabel("Значение");
        input.Controls.Add(valueLabel, 0, 1);
        _searchValue.Dock = DockStyle.Fill;
        _searchValue.Margin = new Padding(0, 2, 8, 2);
        input.Controls.Add(_searchValue, 1, 1);
        input.SetColumnSpan(_searchValue, 3);

        var actionCell = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        _compareButton.Margin = new Padding(0, 1, 10, 0);
        _compareButton.Click += (_, _) => RunBenchmark();
        actionCell.Controls.Add(_compareButton);
        input.Controls.Add(actionCell, 1, 2);

        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Margin = new Padding(0, 0, 0, 0);
        input.Controls.Add(_status, 2, 2);
        input.SetColumnSpan(_status, 2);

        inputGroup.Controls.Add(input);
        root.Controls.Add(inputGroup, 0, 0);

        var results = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        results.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        results.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        results.Controls.Add(BuildResultPanel("B-Tree", _bSummary, _bResults), 0, 0);
        results.Controls.Add(BuildResultPanel("T-Tree", _tSummary, _tResults), 1, 0);
        root.Controls.Add(results, 0, 1);
    }

    private static Control BuildResultPanel(string title, Label summary, DataGridView grid)
    {
        var group = new GroupBox
        {
            Text = title,
            Dock = DockStyle.Fill,
            Padding = new Padding(10),
            Margin = new Padding(0, 0, 8, 0)
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        summary.Dock = DockStyle.Fill;
        summary.TextAlign = ContentAlignment.MiddleLeft;
        summary.Margin = Padding.Empty;
        summary.Font = new Font("Segoe UI Semibold", 9F, FontStyle.Bold);
        layout.Controls.Add(summary, 0, 0);

        ConfigureResultGrid(grid);
        layout.Controls.Add(grid, 0, 1);
        group.Controls.Add(layout);
        return group;
    }

    private static Label CreateFieldLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        TextAlign = ContentAlignment.MiddleLeft,
        Margin = new Padding(0, 0, 8, 0)
    };

    private static void AddField(TableLayoutPanel layout, int row, int labelColumn, string labelText, Control field)
    {
        layout.Controls.Add(CreateFieldLabel(labelText), labelColumn, row);
        field.Dock = DockStyle.Fill;
        field.Margin = new Padding(0, 2, 8, 2);
        layout.Controls.Add(field, labelColumn + 1, row);
    }

    private static void ConfigureResultGrid(DataGridView grid)
    {
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.BackgroundColor = SystemColors.Window;
        grid.BorderStyle = BorderStyle.FixedSingle;
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        grid.RowTemplate.Height = 30;
        grid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.ColumnHeadersHeight = 32;
        grid.Columns.Add("Ordinal", "№");
        grid.Columns.Add("TimestampUtc", "TimestampUtc");
        grid.Columns.Add("CpuLoadPercent", "CpuLoadPercent");
        grid.Columns.Add("RamUsedMb", "RamUsedMb");
        grid.Columns.Add("OtherFields", "OtherFields");
        grid.Columns["Ordinal"]!.FillWeight = 8;
        grid.Columns["TimestampUtc"]!.FillWeight = 23;
        grid.Columns["CpuLoadPercent"]!.FillWeight = 18;
        grid.Columns["RamUsedMb"]!.FillWeight = 15;
        grid.Columns["OtherFields"]!.FillWeight = 36;
    }

    private void LoadColumns()
    {
        _column.Items.Clear();
        string[] visibleFields =
        {
            "TimestampUtc",
            "CpuLoadPercent",
            "RamUsedMb",
            "Quality"
        };

        foreach (string name in visibleFields)
        {
            var column = _schema.Columns.FirstOrDefault(c =>
                c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (column is not null)
                _column.Items.Add(new ColumnOption(column));
        }

        if (_column.Items.Count > 0)
        {
            int defaultIndex = 0;
            for (int i = 0; i < _column.Items.Count; i++)
            {
                if (_column.Items[i] is ColumnOption option &&
                    option.Column.Name.Equals("RamUsedMb", StringComparison.OrdinalIgnoreCase))
                {
                    defaultIndex = i;
                    break;
                }
            }
            _column.SelectedIndex = defaultIndex;
        }
    }

    private void FillSuggestedValue()
    {
        if (_column.SelectedItem is not ColumnOption option)
        {
            _searchValue.Clear();
            return;
        }

        try
        {
            var rows = _database.Scan(_schema.Name);
            var row = rows.FirstOrDefault(r =>
                r.Values.TryGetValue(option.Column.Name, out var value) &&
                value.ValueKind != JsonValueKind.Null);

            _searchValue.Text = row is null ? string.Empty : FormatSearchValue(row, option.Column);
        }
        catch
        {
            _searchValue.Clear();
        }
    }

    private void RunBenchmark()
    {
        if (_column.SelectedItem is not ColumnOption option)
        {
            MessageBox.Show(this, "Выбери столбец.", "Сравнение индексов",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (string.IsNullOrWhiteSpace(_searchValue.Text))
        {
            MessageBox.Show(this, "Введи значение для поиска.", "Сравнение индексов",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            object value = ParseValue(option.Column, _searchValue.Text.Trim());
            _compareButton.Enabled = false;
            Cursor = Cursors.WaitCursor;
            _status.Text = "Выполняется…";
            _bSummary.Text = "Среднее: —   Найдено: —";
            _tSummary.Text = "Среднее: —   Найдено: —";
            _bResults.Rows.Clear();
            _tResults.Rows.Clear();
            Application.DoEvents();

            var result = _database.BenchmarkIndexes(
                _schema.Name,
                option.Column.Name,
                value,
                (int)_iterations.Value);

            double bUs = result.BTree.AverageNs / 1000.0;
            double tUs = result.TTree.AverageNs / 1000.0;
            _bSummary.Text = $"Среднее: {bUs:F3} мкс   Найдено: {result.BTreeRecordIds.Count}";
            _tSummary.Text = $"Среднее: {tUs:F3} мкс   Найдено: {result.TTreeRecordIds.Count}";

            var allRows = _database.Scan(_schema.Name);
            var ordinalById = new Dictionary<Guid, int>();
            for (int i = 0; i < allRows.Count; i++)
                ordinalById[allRows[i].Id] = i + 1;

            FillResultGrid(_bResults, result.BTreeRecordIds, allRows, ordinalById);
            FillResultGrid(_tResults, result.TTreeRecordIds, allRows, ordinalById);

            bool sameRecords = result.BTreeRecordIds.Count == result.TTreeRecordIds.Count &&
                result.BTreeRecordIds.ToHashSet().SetEquals(result.TTreeRecordIds);
            _status.Text = sameRecords
                ? result.BTreeRecordIds.Count == 0 ? "Совпадений нет." : "Оба дерева вернули одинаковые записи."
                : "Ошибка: деревья вернули разные записи.";
        }
        catch (Exception ex)
        {
            _status.Text = "Ошибка поиска.";
            MessageBox.Show(this, ex.Message, "Сравнение индексов",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            Cursor = Cursors.Default;
            _compareButton.Enabled = true;
        }
    }

    private static void FillResultGrid(
        DataGridView grid,
        IReadOnlyList<Guid> ids,
        IReadOnlyList<DbRowDto> allRows,
        IReadOnlyDictionary<Guid, int> ordinalById)
    {
        grid.Rows.Clear();
        var byId = allRows.ToDictionary(r => r.Id);

        foreach (Guid id in ids.OrderBy(id => ordinalById.TryGetValue(id, out int n) ? n : int.MaxValue))
        {
            if (!byId.TryGetValue(id, out var row))
                continue;

            string timestamp = FormatDateTime(row, "TimestampUtc");
            string cpu = GetRounded(row, "CpuLoadPercent");
            string ramUsed = GetRounded(row, "RamUsedMb");
            string otherFields = BuildOtherFields(row);

            int index = grid.Rows.Add(
                ordinalById.TryGetValue(id, out int ordinal) ? ordinal.ToString(CultureInfo.InvariantCulture) : "—",
                timestamp,
                cpu,
                ramUsed,
                otherFields);
            grid.Rows[index].Cells[4].ToolTipText = otherFields;
        }
    }

    private static string BuildOtherFields(DbRowDto row)
    {
        var parts = new List<string>();
        foreach (var pair in row.Values)
        {
            if (pair.Key.Equals("TimestampUtc", StringComparison.OrdinalIgnoreCase) ||
                pair.Key.Equals("CpuLoadPercent", StringComparison.OrdinalIgnoreCase) ||
                pair.Key.Equals("RamUsedMb", StringComparison.OrdinalIgnoreCase))
                continue;

            parts.Add($"{pair.Key}={FormatFieldValue(pair.Key, pair.Value)}");
        }
        return string.Join("; ", parts);
    }

    private static string FormatFieldValue(string name, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return "NULL";

        if (name.Equals("TimestampUtc", StringComparison.OrdinalIgnoreCase) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long ticks))
            return new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.CurrentCulture);

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) &&
            (name.EndsWith("Mb", StringComparison.OrdinalIgnoreCase) ||
             name.EndsWith("Percent", StringComparison.OrdinalIgnoreCase)))
            return Math.Round(number, 0).ToString("0", CultureInfo.CurrentCulture);

        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ToString();
    }

    private static string FormatDateTime(DbRowDto row, string name)
    {
        if (!row.Values.TryGetValue(name, out var value) ||
            value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long ticks))
            return "—";

        return new DateTime(ticks, DateTimeKind.Utc).ToLocalTime()
            .ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.CurrentCulture);
    }

    private static string GetRounded(DbRowDto row, string name)
    {
        if (!row.Values.TryGetValue(name, out var value) ||
            value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double number))
            return "—";

        return Math.Round(number, 0)
            .ToString("0", CultureInfo.CurrentCulture);
    }

    private static object ParseValue(ColumnSchemaDto column, string text) => column.Type switch
    {
        ColumnType.Int32 => int.Parse(text, NumberStyles.Integer, CultureInfo.CurrentCulture),
        ColumnType.Int64 => long.Parse(text, NumberStyles.Integer, CultureInfo.CurrentCulture),
        ColumnType.Double => double.Parse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture),
        ColumnType.Boolean => bool.Parse(text),
        ColumnType.Guid => Guid.Parse(text),
        ColumnType.DateTime => DateTime.Parse(text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal).ToUniversalTime().Ticks,
        _ => text
    };

    private static string FormatSearchValue(DbRowDto row, ColumnSchemaDto column)
    {
        if (!row.Values.TryGetValue(column.Name, out var value) || value.ValueKind == JsonValueKind.Null)
            return string.Empty;

        return column.Type switch
        {
            ColumnType.Int32 => value.GetInt32().ToString(CultureInfo.InvariantCulture),
            ColumnType.Int64 => value.GetInt64().ToString(CultureInfo.InvariantCulture),
            ColumnType.Double => Math.Round(value.GetDouble(), 0)
                .ToString("0", CultureInfo.CurrentCulture),
            ColumnType.Boolean => value.GetBoolean().ToString(),
            ColumnType.DateTime => new DateTime(value.GetInt64(), DateTimeKind.Utc).ToLocalTime()
                .ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.CurrentCulture),
            ColumnType.Guid => value.GetString() ?? string.Empty,
            _ => value.GetString() ?? value.ToString()
        };
    }
}
