using MyDBMS.WinForms.Interop;

namespace MyDBMS.WinForms.UI;

internal sealed class EdfSchedulerDialog : Form
{
    private readonly NativeDatabase _database;
    private readonly TextBox _taskId = new() { Width = 140, Text = "Task-1" };
    private readonly NumericUpDown _deadline = new() { Minimum = 1, Maximum = 600000, Value = 100, Width = 90 };
    private readonly NumericUpDown _priority = new() { Minimum = 0, Maximum = 100, Value = 5, Width = 70 };
    private readonly NumericUpDown _execution = new() { Minimum = 0, Maximum = 600000, Value = 20, Width = 90 };
    private readonly Label _stats = new() { Dock = DockStyle.Fill, AutoSize = false, AutoEllipsis = true, ForeColor = SystemColors.ControlText, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolTip _toolTip = new();
    private readonly ListBox _history = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, HorizontalScrollbar = true };
    private int _nextId = 2;

    public EdfSchedulerDialog(NativeDatabase database)
    {
        _database = database;
        Text = "Планировщик soft real-time — EDF";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(820, 560);
        MinimumSize = new Size(660, 460);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.25F);
        BackColor = SystemColors.Control;
        DialogSizing.FitToWorkingArea(this);
        BuildLayout();
        RefreshStats();
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 4 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 146));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);
        root.Controls.Add(new Label
        {
            Text = "EDF — Earliest Deadline First",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 13F, FontStyle.Bold),
            ForeColor = SystemColors.ControlText,
            Margin = new Padding(0, 0, 0, 10)
        }, 0, 0);
        root.Controls.Add(new Label
        {
            Text = "Демонстрационная очередь: первой выбирается задача с ближайшим deadline.",
            AutoSize = false, Dock = DockStyle.Fill, ForeColor = SystemColors.GrayText,
            TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 0, 0, 8)
        }, 0, 1);
        var entry = new GroupBox { Text = "Добавить задачу", Dock = DockStyle.Fill, Height = 146, Padding = new Padding(8), Margin = Padding.Empty };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, AutoScroll = true, Padding = new Padding(2) };
        flow.Controls.Add(MakeField("ID", _taskId));
        flow.Controls.Add(MakeField("Deadline, мс от сейчас", _deadline));
        flow.Controls.Add(MakeField("Приоритет", _priority));
        flow.Controls.Add(MakeField("Оценка выполнения, мс", _execution));
        var add = MakeButton("Добавить в очередь", SystemColors.Control, SystemColors.ControlText);
        add.Click += (_, _) => SubmitTask();
        flow.Controls.Add(add);
        entry.Controls.Add(flow);
        root.Controls.Add(entry, 0, 2);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0, 10, 0, 0) };
        bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, AutoScroll = true };
        var dispatch = MakeButton("Выполнить следующую по EDF", SystemColors.Control, SystemColors.ControlText);
        dispatch.Click += (_, _) => DispatchNext();
        var refresh = MakeButton("Обновить статистику", SystemColors.Control, SystemColors.ControlText);
        refresh.Click += (_, _) => RefreshStats();
        actions.Controls.Add(dispatch);
        actions.Controls.Add(refresh);
        bottom.Controls.Add(actions, 0, 0);
        bottom.Controls.Add(_stats, 0, 1);
        var historyPanel = new Panel { Dock = DockStyle.Fill, BackColor = SystemColors.Window, Padding = new Padding(6), Margin = new Padding(0, 8, 0, 0), BorderStyle = BorderStyle.FixedSingle };
        historyPanel.Controls.Add(_history);
        bottom.Controls.Add(historyPanel, 0, 2);
        root.Controls.Add(bottom, 0, 3);
    }

    private static Control MakeField(string title, Control input)
    {
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
        stack.Controls.Add(new Label { Text = title, AutoSize = true, MaximumSize = new Size(145, 0), ForeColor = SystemColors.GrayText, Font = new Font("Segoe UI", 8.5F) });
        stack.Controls.Add(input);
        return stack;
    }

    private void SubmitTask()
    {
        try
        {
            string id = string.IsNullOrWhiteSpace(_taskId.Text) ? $"Task-{_nextId}" : _taskId.Text.Trim();
            _database.SchedulerSubmit(id, (int)_deadline.Value, (int)_priority.Value, (int)_execution.Value);
            _history.Items.Insert(0, $"В очередь добавлена {id}: deadline={_deadline.Value} мс, priority={_priority.Value}, execution={_execution.Value} мс");
            _taskId.Text = $"Task-{_nextId++}";
            RefreshStats();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "EDF", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void DispatchNext()
    {
        try
        {
            var result = _database.SchedulerDispatchNext();
            string status = result.DeadlineMet ? "ON TIME" : $"DEADLINE MISSED (+{result.LatenessMs} мс)";
            _history.Items.Insert(0, $"{result.TaskId}: {status}; приоритет={result.Priority}; latency={result.FinishedUnixMs - result.StartedUnixMs} мс");
            RefreshStats();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "EDF", MessageBoxButtons.OK, MessageBoxIcon.Information); }
    }

    private void RefreshStats()
    {
        try
        {
            var stats = _database.SchedulerGetStats();
            _stats.Text = $"В очереди: {stats.QueueSize}   |   Поступило: {stats.Submitted}   |   Выполнено: {stats.Completed}{Environment.NewLine}Просрочено: {stats.DeadlineMisses}   |   Макс. опоздание: {stats.MaximumLatenessMs} мс";
            _toolTip.SetToolTip(_stats, _stats.Text.Replace(Environment.NewLine, " | "));
        }
        catch (Exception ex)
        {
            _stats.Text = ex.Message;
            _toolTip.SetToolTip(_stats, ex.Message);
        }
    }

    private static Button MakeButton(string text, Color back, Color fore) => new()
    {
        Text = text, AutoSize = true, Height = 32, FlatStyle = FlatStyle.Standard,
        UseVisualStyleBackColor = true, Padding = new Padding(8, 0, 8, 0), Margin = new Padding(6, 0, 0, 0)
    };
}
