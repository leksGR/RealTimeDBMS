namespace MyDBMS.WinForms.UI;

internal sealed class TransactionOptionsDialog : Form
{
    private readonly ComboBox _isolation = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };

    public int IsolationLevel => _isolation.SelectedIndex;

    public TransactionOptionsDialog()
    {
        Text = "Начало транзакции";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(440, 195);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.25F);
        BackColor = SystemColors.Control;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 3 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);
        root.Controls.Add(new Label
        {
            Text = "Уровень изоляции для снимка транзакции",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 11F, FontStyle.Bold),
            ForeColor = SystemColors.ControlText,
            MaximumSize = new Size(410, 0),
            Margin = new Padding(0, 0, 0, 12)
        }, 0, 0);
        _isolation.Items.AddRange(new object[]
        {
            "READ UNCOMMITTED (0)",
            "READ COMMITTED (1)",
            "REPEATABLE READ (2)",
            "SERIALIZABLE (3)"
        });
        _isolation.SelectedIndex = 1;
        root.Controls.Add(_isolation, 0, 1);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = true, Margin = new Padding(0, 14, 0, 0) };
        var begin = new Button { Text = "Начать BEGIN", AutoSize = true, Height = 32, UseVisualStyleBackColor = true };
        begin.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        var cancel = new Button { Text = "Отмена", AutoSize = true, Height = 32, DialogResult = DialogResult.Cancel, UseVisualStyleBackColor = true };
        buttons.Controls.Add(begin);
        buttons.Controls.Add(cancel);
        root.Controls.Add(buttons, 0, 2);
        AcceptButton = begin;
        CancelButton = cancel;
    }
}
