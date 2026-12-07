namespace MyDBMS.WinForms.UI;

internal sealed class ModbusCollectionSetupDialog : Form
{
    private readonly NumericUpDown _pollingPeriod = new()
    {
        Minimum = 1,
        Maximum = 3600,
        Value = 1,
        DecimalPlaces = 0,
        ThousandsSeparator = true,
        Width = 120
    };

    public ModbusCollectionSetupDialog()
    {
        Text = "Сбор данных с Modbus устройств";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(520, 230);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.25F);
        BackColor = SystemColors.Control;

        BuildLayout();
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16),
            ColumnCount = 1,
            RowCount = 3
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        root.Controls.Add(new Label
        {
            Text = "Период опроса устройств",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 14F, FontStyle.Bold),
            ForeColor = SystemColors.ControlText,
            Margin = new Padding(0, 0, 0, 16)
        }, 0, 0);

        var periodRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty
        };
        periodRow.Controls.Add(_pollingPeriod);
        periodRow.Controls.Add(new Label
        {
            Text = "сек.",
            AutoSize = true,
            ForeColor = SystemColors.ControlText,
            Margin = new Padding(8, 5, 0, 0)
        });
        root.Controls.Add(periodRow, 0, 1);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            Margin = Padding.Empty
        };
        var collect = new Button
        {
            Text = "Собрать и записать данные",
            AutoSize = true,
            Height = 34,
            UseVisualStyleBackColor = true,
            Padding = new Padding(10, 0, 10, 0),
            Cursor = Cursors.Hand
        };
        collect.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };

        var cancel = new Button
        {
            Text = "Отмена",
            AutoSize = true,
            Height = 34,
            DialogResult = DialogResult.Cancel,
            UseVisualStyleBackColor = true
        };
        buttons.Controls.Add(collect);
        buttons.Controls.Add(cancel);
        root.Controls.Add(buttons, 0, 2);

        CancelButton = cancel;
    }
}

internal sealed class ModbusCollectionPlaceholderDialog : Form
{
    public ModbusCollectionPlaceholderDialog()
    {
        Text = "Сбор и запись данных";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(420, 280);
        Size = new Size(640, 420);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.25F);
        BackColor = SystemColors.Window;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 1,
            RowCount = 2,
            BackColor = SystemColors.Control
        };
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        var list = new ListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Window,
            ForeColor = SystemColors.WindowText,
            IntegralHeight = false,
            Margin = new Padding(0, 0, 0, 10)
        };
        root.Controls.Add(list, 0, 0);

        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty
        };
        var close = new Button
        {
            Text = "Закрыть",
            AutoSize = true,
            Height = 34,
            DialogResult = DialogResult.OK,
            UseVisualStyleBackColor = true
        };
        footer.Controls.Add(close);
        root.Controls.Add(footer, 0, 1);

        AcceptButton = close;
        CancelButton = close;
        DialogSizing.FitToWorkingArea(this);
    }
}
