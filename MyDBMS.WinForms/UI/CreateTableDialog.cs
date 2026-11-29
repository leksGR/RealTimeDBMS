using MyDBMS.WinForms.Interop;

namespace MyDBMS.WinForms.UI;

internal sealed class CreateTableDialog : Form
{
    private readonly TextBox _tableName = new() { Dock = DockStyle.Fill, PlaceholderText = "Например, Sensors" };
    private readonly DataGridView _columns = new();

    public string TableName => _tableName.Text.Trim();
    public List<ColumnSchemaDto> Columns { get; private set; } = new();

    public CreateTableDialog()
    {
        Text = "Создание таблицы";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(640, 430);
        Size = new Size(760, 500);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.25F);
        BackColor = SystemColors.Control;
        DialogSizing.FitToWorkingArea(this);

        BuildLayout();
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 1,
            RowCount = 4
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        var heading = new Label
        {
            Text = "Новая таблица",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 17F, FontStyle.Bold),
            ForeColor = SystemColors.ControlText,
            Margin = new Padding(0, 0, 0, 12)
        };
        root.Controls.Add(heading, 0, 0);

        var namePanel = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 0, 0, 14) };
        namePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115));
        namePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        namePanel.Controls.Add(new Label { Text = "Имя таблицы", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = SystemColors.ControlText }, 0, 0);
        namePanel.Controls.Add(_tableName, 1, 0);
        root.Controls.Add(namePanel, 0, 1);

        var gridPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10), BackColor = SystemColors.Window };
        var gridLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        gridLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        gridLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var gridTitle = new Label { Text = "Столбцы и типы данных", AutoSize = true, Font = new Font("Segoe UI Semibold", 10F, FontStyle.Bold), Margin = new Padding(0, 0, 0, 8) };
        gridLayout.Controls.Add(gridTitle, 0, 0);
        ConfigureGrid();
        gridLayout.Controls.Add(_columns, 0, 1);
        gridPanel.Controls.Add(gridLayout);
        root.Controls.Add(gridPanel, 0, 2);

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 10, 0, 0)
        };
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.Controls.Add(new Label
        {
            Text = "PK — уникальный и NOT NULL. MaxLength = 0 — без ограничения.",
            AutoSize = false,
            Dock = DockStyle.Fill,
            Height = 36,
            ForeColor = SystemColors.GrayText,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 0, 0, 8)
        }, 0, 0);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            Margin = Padding.Empty
        };
        var create = MakeButton("Создать таблицу", SystemColors.Control, SystemColors.ControlText);
        create.Click += (_, _) => ValidateAndAccept();
        var cancel = MakeButton("Отмена", SystemColors.Control, SystemColors.ControlText);
        cancel.DialogResult = DialogResult.Cancel;
        buttons.Controls.Add(create);
        buttons.Controls.Add(cancel);
        footer.Controls.Add(buttons, 0, 1);
        root.Controls.Add(footer, 0, 3);

        AcceptButton = create;
        CancelButton = cancel;
    }

    private void ConfigureGrid()
    {
        _columns.Dock = DockStyle.Fill;
        _columns.BackgroundColor = SystemColors.Window;
        _columns.BorderStyle = BorderStyle.FixedSingle;
        _columns.AllowUserToAddRows = true;
        _columns.AllowUserToDeleteRows = true;
        _columns.RowHeadersVisible = false;
        _columns.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _columns.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _columns.EditMode = DataGridViewEditMode.EditOnEnter;
        _columns.ColumnHeadersHeight = 42;
        _columns.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _columns.EnableHeadersVisualStyles = true;
        _columns.DefaultCellStyle.Font = Font;
        _columns.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        _columns.DataError += (_, e) => { e.ThrowException = false; };

        _columns.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColumnName", HeaderText = "Имя столбца", FillWeight = 33 });
        var typeColumn = new DataGridViewComboBoxColumn { Name = "ColumnType", HeaderText = "Тип данных", FillWeight = 25, ValueType = typeof(ColumnType), FlatStyle = FlatStyle.Standard };
        foreach (ColumnType type in Enum.GetValues<ColumnType>()) typeColumn.Items.Add(type);
        typeColumn.DefaultCellStyle.NullValue = ColumnType.String;
        _columns.Columns.Add(typeColumn);
        _columns.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Nullable", HeaderText = "NULL", FillWeight = 12 });
        _columns.Columns.Add(new DataGridViewCheckBoxColumn { Name = "PrimaryKey", HeaderText = "Первичный ключ", FillWeight = 17 });
        _columns.Columns.Add(new DataGridViewTextBoxColumn { Name = "MaxLength", HeaderText = "MaxLength", FillWeight = 13 });

        _columns.Rows.Add("ID", ColumnType.Int32, false, true, 0);
        _columns.Rows.Add("Name", ColumnType.String, true, false, 120);
        _columns.Rows.Add("CreatedAt", ColumnType.DateTime, true, false, 0);
    }

    private void ValidateAndAccept()
    {
        try
        {
            _columns.EndEdit();
            if (string.IsNullOrWhiteSpace(TableName)) throw new InvalidOperationException("Введите имя таблицы.");

            var columns = new List<ColumnSchemaDto>();
            foreach (DataGridViewRow row in _columns.Rows)
            {
                if (row.IsNewRow) continue;
                string name = Convert.ToString(row.Cells["ColumnName"].Value)?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name)) continue;

                object? typeValue = row.Cells["ColumnType"].Value;
                ColumnType type = typeValue is ColumnType enumType
                    ? enumType
                    : Enum.TryParse(Convert.ToString(typeValue), out ColumnType parsed) ? parsed : ColumnType.String;
                bool nullable = Convert.ToBoolean(row.Cells["Nullable"].Value ?? false);
                bool primary = Convert.ToBoolean(row.Cells["PrimaryKey"].Value ?? false);
                string maxText = Convert.ToString(row.Cells["MaxLength"].Value)?.Trim() ?? "0";
                if (!int.TryParse(maxText, out int maxLength) || maxLength < 0)
                    throw new InvalidOperationException($"Для столбца '{name}' MaxLength должен быть целым неотрицательным числом.");
                columns.Add(new ColumnSchemaDto
                {
                    Name = name,
                    Type = type,
                    IsNullable = primary ? false : nullable,
                    IsPrimaryKey = primary,
                    MaxLength = maxLength
                });
            }
            if (columns.Count == 0) throw new InvalidOperationException("Добавьте хотя бы один столбец.");
            if (columns.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Count)
                throw new InvalidOperationException("Имена столбцов должны быть уникальными.");
            if (columns.Count(c => c.IsPrimaryKey) > 1)
                throw new InvalidOperationException("В этой версии можно выбрать только один первичный ключ.");

            Columns = columns;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Проверьте описание таблицы", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static Button MakeButton(string text, Color back, Color fore) => new()
    {
        Text = text,
        AutoSize = true,
        Height = 36,
        FlatStyle = FlatStyle.Standard,
        UseVisualStyleBackColor = true,
        Padding = new Padding(10, 0, 10, 0),
        Margin = new Padding(6, 0, 0, 0),
        Cursor = Cursors.Hand
    };
}
