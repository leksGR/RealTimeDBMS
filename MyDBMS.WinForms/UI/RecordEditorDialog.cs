using System.Globalization;
using MyDBMS.WinForms.Interop;

namespace MyDBMS.WinForms.UI;

internal sealed class RecordEditorDialog : Form
{
    private readonly TableSchemaDto _schema;
    private readonly Dictionary<string, Control> _editors = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, object?> Values { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public RecordEditorDialog(TableSchemaDto schema, Dictionary<string, object?>? initialValues = null)
    {
        _schema = schema;
        Text = initialValues is null ? $"Добавление записи — {schema.Name}" : $"Изменение записи — {schema.Name}";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(560, 420);
        // Keep the initial form compact; long schemas use the scrollable field area.
        Size = new Size(680, Math.Clamp(230 + schema.Columns.Count * 54, 430, 520));
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.25F);
        BackColor = SystemColors.Control;
        DialogSizing.FitToWorkingArea(this);
        BuildLayout(initialValues);
    }

    private void BuildLayout(Dictionary<string, object?>? initialValues)
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        root.Controls.Add(new Label
        {
            Text = initialValues is null ? "Заполните значения столбцов" : "Измените нужные значения",
            AutoSize = false,
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI Semibold", 13F, FontStyle.Bold),
            ForeColor = SystemColors.ControlText,
            AutoEllipsis = true,
            Margin = new Padding(0, 0, 0, 10)
        }, 0, 0);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = SystemColors.Window, Padding = new Padding(10), BorderStyle = BorderStyle.FixedSingle };
        var fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = _schema.Columns.Count, Padding = new Padding(4) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        int rowIndex = 0;
        foreach (var column in _schema.Columns)
        {
            var label = new Label
            {
                Text = $"{column.Name}\n{TypeDescription(column.Type)} · {(column.IsNullable ? "необязательное" : "обязательное")}{(column.IsPrimaryKey ? " · PK" : string.Empty)}",
                AutoSize = true,
                MaximumSize = new Size(190, 0),
                ForeColor = SystemColors.ControlText,
                Padding = new Padding(0, 7, 8, 7),
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 4, 8, 4)
            };
            fields.Controls.Add(label, 0, rowIndex);

            Control editor;
            if (column.Type == ColumnType.Boolean)
            {
                var combo = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList, Height = 32 };
                combo.Items.AddRange(column.IsNullable ? new object[] { "(NULL)", "true", "false" } : new object[] { "true", "false" });
                combo.SelectedIndex = column.IsNullable ? 0 : 1;
                editor = combo;
            }
            else
            {
                editor = new TextBox { Dock = DockStyle.Top, BorderStyle = BorderStyle.FixedSingle, PlaceholderText = Placeholder(column) };
            }
            if (initialValues is not null && initialValues.TryGetValue(column.Name, out var initial))
                SetEditorValue(editor, column, initial);
            _editors[column.Name] = editor;
            fields.Controls.Add(editor, 1, rowIndex);

            fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rowIndex++;
        }
        scroll.Controls.Add(fields);
        root.Controls.Add(scroll, 0, 1);

        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = true, Padding = new Padding(0, 10, 0, 0) };
        var save = MakeButton(initialValues is null ? "Добавить запись" : "Сохранить изменения", SystemColors.Control, SystemColors.ControlText);
        save.Click += (_, _) => ValidateAndAccept();
        var cancel = MakeButton("Отмена", SystemColors.Control, SystemColors.ControlText);
        cancel.DialogResult = DialogResult.Cancel;
        footer.Controls.Add(save);
        footer.Controls.Add(cancel);
        root.Controls.Add(footer, 0, 2);
        AcceptButton = save;
        CancelButton = cancel;
    }

    private void ValidateAndAccept()
    {
        try
        {
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var column in _schema.Columns)
            {
                Control editor = _editors[column.Name];
                string raw = editor is ComboBox combo ? Convert.ToString(combo.SelectedItem) ?? string.Empty : editor.Text.Trim();
                if (raw == "(NULL)") raw = string.Empty;
                if (string.IsNullOrWhiteSpace(raw))
                {
                    if (!column.IsNullable) throw new InvalidOperationException($"Заполните обязательное поле '{column.Name}'.");
                    values[column.Name] = null;
                    continue;
                }

                values[column.Name] = column.Type switch
                {
                    ColumnType.Int32 => int.TryParse(raw, NumberStyles.Integer, CultureInfo.CurrentCulture, out int i32)
                        ? i32 : throw new InvalidOperationException($"Поле '{column.Name}' должно быть целым числом Int32."),
                    ColumnType.Int64 => long.TryParse(raw, NumberStyles.Integer, CultureInfo.CurrentCulture, out long i64)
                        ? i64 : throw new InvalidOperationException($"Поле '{column.Name}' должно быть целым числом Int64."),
                    ColumnType.Double => double.TryParse(raw, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out double dbl)
                        ? dbl : throw new InvalidOperationException($"Поле '{column.Name}' должно быть числом."),
                    ColumnType.Boolean => bool.TryParse(raw, out bool boolean)
                        ? boolean : throw new InvalidOperationException($"Поле '{column.Name}' должно быть true или false."),
                    ColumnType.String => raw,
                    ColumnType.DateTime => DateTime.TryParse(raw, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out DateTime dateTime)
                        ? dateTime : throw new InvalidOperationException($"Поле '{column.Name}' должно содержать дату и время."),
                    ColumnType.Guid => Guid.TryParse(raw, out Guid guid)
                        ? guid : throw new InvalidOperationException($"Поле '{column.Name}' должно содержать GUID."),
                    _ => throw new InvalidOperationException("Неизвестный тип столбца.")
                };
            }

            Values = values;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Проверьте запись", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static void SetEditorValue(Control editor, ColumnSchemaDto column, object? value)
    {
        if (value is null)
        {
            if (editor is ComboBox nullableCombo && nullableCombo.Items.Contains("(NULL)")) nullableCombo.SelectedItem = "(NULL)";
            else editor.Text = string.Empty;
            return;
        }
        if (editor is ComboBox combo)
        {
            string text = Convert.ToString(value, CultureInfo.InvariantCulture)!.ToLowerInvariant();
            combo.SelectedItem = text;
            return;
        }
        editor.Text = value switch
        {
            DateTime dateTime => dateTime.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.CurrentCulture),
            Guid guid => guid.ToString(),
            bool boolean => boolean ? "true" : "false",
            _ => Convert.ToString(value, CultureInfo.CurrentCulture) ?? string.Empty
        };
    }

    private static string TypeDescription(ColumnType type) => type switch
    {
        ColumnType.Int32 => "целое число 32 бит",
        ColumnType.Int64 => "целое число 64 бит",
        ColumnType.Double => "вещественное число",
        ColumnType.Boolean => "логическое значение",
        ColumnType.String => "текст",
        ColumnType.DateTime => "дата и время",
        ColumnType.Guid => "уникальный идентификатор",
        _ => "значение"
    };

    private static string Placeholder(ColumnSchemaDto column) => column.Type switch
    {
        ColumnType.Int32 => "Например, 125",
        ColumnType.Int64 => "Например, 100000",
        ColumnType.Double => "Например, 82,4",
        ColumnType.String => "Введите текст",
        ColumnType.DateTime => "дд.мм.гггг чч:мм:сс",
        ColumnType.Guid => "xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
        _ => string.Empty
    };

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
