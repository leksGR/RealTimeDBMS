using System.Globalization;
using MyDBMS.WinForms.Interop;

namespace MyDBMS.WinForms.UI;

internal sealed class IndexManagerDialog : Form
{
    private readonly NativeDatabase _database;
    private readonly TableSchemaDto _schema;
    private readonly ComboBox _column = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
    private readonly ComboBox _indexType = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly CheckBox _unique = new() { Text = "Уникальный индекс", AutoSize = true };
    private readonly TextBox _searchValue = new() { Width = 220, PlaceholderText = "Значение для поиска" };
    private readonly RichTextBox _output = new() { Dock = DockStyle.Fill, ReadOnly = true, WordWrap = true, BorderStyle = BorderStyle.FixedSingle, BackColor = SystemColors.Window, Font = new Font("Consolas", 9F) };
    private readonly ListBox _indexes = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, HorizontalScrollbar = true };

    private sealed class TypeOption
    {
        public string Name { get; }
        public int Value { get; }
        public TypeOption(string name, int value) { Name = name; Value = value; }
        public override string ToString() => Name;
    }

    public IndexManagerDialog(NativeDatabase database, TableSchemaDto schema)
    {
        _database = database;
        _schema = schema;
        Text = $"Индексы — {schema.Name}";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(660, 460);
        Size = new Size(820, 590);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.25F);
        BackColor = SystemColors.Control;
        DialogSizing.FitToWorkingArea(this);
        BuildLayout();
        RefreshIndexList();
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 116));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);
        root.Controls.Add(new Label
        {
            Text = "Индексы таблицы",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 13F, FontStyle.Bold),
            ForeColor = SystemColors.ControlText,
            Margin = new Padding(0, 0, 0, 12)
        }, 0, 0);

        var create = new GroupBox { Text = "Создание индекса", Dock = DockStyle.Top, Height = 116, Padding = new Padding(8), Margin = Padding.Empty };
        var createFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, AutoScroll = true, Padding = new Padding(2) };
        _column.Items.AddRange(_schema.Columns.Cast<object>().ToArray());
        _column.Width = 165;
        _column.DisplayMember = nameof(ColumnSchemaDto.Name);
        if (_column.Items.Count > 0) _column.SelectedIndex = 0;
        _indexType.Items.AddRange(new object[] { new TypeOption("B-Tree", 1), new TypeOption("T-Tree", 2) });
        _indexType.Width = 125;
        _indexType.SelectedIndex = 0;
        var createButton = MakeButton("Создать индекс", SystemColors.Control, SystemColors.ControlText);
        createButton.Click += (_, _) => CreateIndex();
        createFlow.Controls.Add(new Label { Text = "Столбец", AutoSize = true, Margin = new Padding(0, 9, 5, 0) });
        createFlow.Controls.Add(_column);
        createFlow.Controls.Add(new Label { Text = "Структура", AutoSize = true, Margin = new Padding(12, 9, 5, 0) });
        createFlow.Controls.Add(_indexType);
        createFlow.Controls.Add(_unique);
        createFlow.Controls.Add(createButton);
        create.Controls.Add(createFlow);
        root.Controls.Add(create, 0, 1);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, BorderStyle = BorderStyle.FixedSingle, SplitterWidth = 5 };
        var indexLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(6) };
        indexLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        indexLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        indexLayout.Controls.Add(new Label { Text = "Созданные индексы", AutoSize = true, ForeColor = SystemColors.ControlText, Font = new Font("Segoe UI Semibold", 9F, FontStyle.Bold) }, 0, 0);
        _indexes.BorderStyle = BorderStyle.FixedSingle;
        indexLayout.Controls.Add(_indexes, 0, 1);
        split.Panel1.Controls.Add(indexLayout);

        var searchPanel = new Panel { Dock = DockStyle.Fill, BackColor = SystemColors.Window, Padding = new Padding(10) };
        var searchLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        searchLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        searchLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        searchLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        searchLayout.Controls.Add(new Label { Text = "Поиск по индексу (точное совпадение)", AutoSize = true, ForeColor = SystemColors.ControlText, Font = new Font("Segoe UI Semibold", 9F, FontStyle.Bold), Margin = new Padding(0, 0, 0, 8) }, 0, 0);
        var searchFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        searchFlow.Controls.Add(new Label { Text = "Значение", AutoSize = true, Margin = new Padding(0, 8, 5, 0) });
        searchFlow.Controls.Add(_searchValue);
        var searchButton = MakeButton("Найти", SystemColors.Control, SystemColors.ControlText);
        searchButton.Click += (_, _) => SearchIndex();
        searchFlow.Controls.Add(searchButton);
        searchLayout.Controls.Add(searchFlow, 0, 1);
        searchLayout.Controls.Add(_output, 0, 2);
        searchPanel.Controls.Add(searchLayout);
        split.Panel2.Controls.Add(searchPanel);
        root.Controls.Add(split, 0, 2);

        Shown += (_, _) =>
        {
            // Apply constraints after docking; before layout a new SplitContainer is too small.
            float dpiScale = DeviceDpi / 96F;
            int availableHeight = Math.Max(1, split.Height - split.SplitterWidth);
            int upperMinimum = (int)Math.Ceiling(90 * dpiScale);
            int lowerMinimum = (int)Math.Ceiling(130 * dpiScale);
            if (upperMinimum + lowerMinimum > availableHeight)
            {
                upperMinimum = Math.Max(1, (int)(availableHeight * 0.40));
                lowerMinimum = Math.Max(1, availableHeight - upperMinimum);
            }
            split.Panel1MinSize = upperMinimum;
            split.Panel2MinSize = lowerMinimum;
            int available = split.Height - split.SplitterWidth - split.Panel2MinSize;
            if (available >= split.Panel1MinSize)
                split.SplitterDistance = Math.Max(split.Panel1MinSize, Math.Min(split.Height / 2, available));
        };
    }

    private void CreateIndex()
    {
        if (_column.SelectedItem is not ColumnSchemaDto column || _indexType.SelectedItem is not TypeOption type) return;
        try
        {
            _database.CreateIndex(_schema.Name, column.Name, type.Value, _unique.Checked);
            _output.Text = $"Индекс {type.Name} успешно создан для {_schema.Name}.{column.Name}.";
            RefreshIndexList();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void SearchIndex()
    {
        if (_column.SelectedItem is not ColumnSchemaDto column || _indexType.SelectedItem is not TypeOption type) return;
        try
        {
            object value = ParseSearchValue(column.Type, _searchValue.Text.Trim());
            var rows = _database.IndexLookup(_schema.Name, column.Name, type.Value, value);
            _output.Text = rows.Count == 0
                ? "Совпадений не найдено. Проверьте столбец, тип индекса и значение."
                : $"Найдено записей: {rows.Count}{Environment.NewLine}{Environment.NewLine}" +
                    string.Join(Environment.NewLine, rows.Select(row => $"ID: {row.Id}{Environment.NewLine}" +
                        string.Join("; ", row.Values.Select(pair => $"{pair.Key}={pair.Value}"))));
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private static object ParseSearchValue(ColumnType type, string text) => type switch
    {
        ColumnType.Int32 => int.Parse(text, CultureInfo.InvariantCulture),
        ColumnType.Int64 => long.Parse(text, CultureInfo.InvariantCulture),
        ColumnType.Double => double.Parse(text, CultureInfo.InvariantCulture),
        ColumnType.Boolean => bool.Parse(text),
        ColumnType.Guid => Guid.Parse(text),
        ColumnType.DateTime => DateTime.Parse(text, CultureInfo.CurrentCulture).ToUniversalTime().Ticks,
        _ => text
    };

    private void RefreshIndexList()
    {
        _indexes.Items.Clear();
        foreach (var index in _database.ListIndexes().Where(i => i.TableName.Equals(_schema.Name, StringComparison.OrdinalIgnoreCase)))
            _indexes.Items.Add($"{index.Type,-7}  {index.ColumnName,-18}  ключей: {index.KeyCount}  {(index.IsUnique ? "UNIQUE" : "")}");
        if (_indexes.Items.Count == 0) _indexes.Items.Add("Индексы пока не созданы.");
    }

    private void ShowError(Exception ex) => MessageBox.Show(this, ex.Message, "Индексный движок", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static Button MakeButton(string text, Color back, Color fore) => new()
    {
        Text = text, AutoSize = true, Height = 32, FlatStyle = FlatStyle.Standard,
        UseVisualStyleBackColor = true, Padding = new Padding(8, 0, 8, 0), Margin = new Padding(6, 0, 0, 0)
    };
}
