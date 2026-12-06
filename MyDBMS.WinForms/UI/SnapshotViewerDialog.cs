using MyDBMS.WinForms.Interop;

namespace MyDBMS.WinForms.UI;

internal sealed class SnapshotViewerDialog : Form
{
    private readonly ToolTip _toolTip = new();

    public SnapshotViewerDialog(TableSchemaDto schema, ulong snapshotId, IReadOnlyList<DbRowDto> rows)
    {
        Text = $"MVCC snapshot #{snapshotId} — {schema.Name}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(820, 540);
        MinimumSize = new Size(600, 380);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.25F);
        BackColor = SystemColors.Control;
        DialogSizing.FitToWorkingArea(this);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 2 };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);
        var heading = new Label
        {
            Text = $"Снимок MVCC #{snapshotId} · Записей: {rows.Count:N0}",
            AutoSize = false,
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI Semibold", 10.5F, FontStyle.Bold),
            ForeColor = SystemColors.ControlText,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 0, 0, 8)
        };
        _toolTip.SetToolTip(heading, $"Согласованный снимок данных. Snapshot ID: {snapshotId}. Записей: {rows.Count:N0}.");
        root.Controls.Add(heading, 0, 0);

        var grid = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, ScrollBars = ScrollBars.Both, RowHeadersVisible = false,
            EnableHeadersVisualStyles = true,
            BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle
        };
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
        grid.ColumnHeadersHeight = 42;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "__Id", HeaderText = "ID", Visible = false });
        const int maxVisibleColumns = 5;
        foreach (var column in schema.Columns.Select((value, index) => new { value, index }))
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = column.value.Name,
                HeaderText = column.value.Name,
                ToolTipText = column.value.Name,
                MinimumWidth = 80,
                Visible = column.index < maxVisibleColumns
            });
        }
        foreach (var row in rows)
        {
            var values = new object?[schema.Columns.Count + 1];
            values[0] = row.Id.ToString();
            for (int i = 0; i < schema.Columns.Count; i++) values[i + 1] = row.GetDisplayValue(schema.Columns[i]);
            grid.Rows.Add(values);
        }
        root.Controls.Add(grid, 0, 1);
    }
}
