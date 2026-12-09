using MyDBMS.WinForms.Interop;
using MyDBMS.WinForms.Modbus;
using MyDBMS.WinForms.XMLReader;

namespace MyDBMS.WinForms.UI;

internal sealed class ModbusCollectionSetupDialog : Form
{
    private readonly NumericUpDown _pollingPeriod = new()
    {
        Minimum = 1,
        Maximum = 3_600_000,
        Value = 1000,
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

    public int PollingDelayMilliseconds => checked((int)_pollingPeriod.Value);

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
            Text = "мс",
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
    private readonly ModbusPollingFacade _facade;
    private readonly ModbusSession _databaseSession;
    private readonly string _portName;
    private readonly int _baudRate;
    private readonly int _pollingDelayMilliseconds;
    private readonly ListBox _list = new();
    private int _cycleNumber;

    public ModbusCollectionPlaceholderDialog(
        ModbusPollingFacade facade,
        NativeDatabase database,
        string portName,
        int baudRate,
        int pollingDelayMilliseconds)
    {
        _facade = facade;
        _databaseSession = ModbusSession.Attach(database);
        _portName = portName;
        _baudRate = baudRate;
        _pollingDelayMilliseconds = pollingDelayMilliseconds;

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

        _list.Dock = DockStyle.Fill;
        _list.BorderStyle = BorderStyle.FixedSingle;
        _list.BackColor = SystemColors.Window;
        _list.ForeColor = SystemColors.WindowText;
        _list.IntegralHeight = false;
        _list.Margin = new Padding(0, 0, 0, 10);
        root.Controls.Add(_list, 0, 0);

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
        _facade.SensorPolled += OnSensorPolled;
        _facade.CycleCompleted += OnCycleCompleted;
        FormClosed += (_, _) =>
        {
            _facade.SensorPolled -= OnSensorPolled;
            _facade.CycleCompleted -= OnCycleCompleted;
            _databaseSession.Dispose();
        };
        Shown += (_, _) => StartPolling();
        DialogSizing.FitToWorkingArea(this);
    }

    private void StartPolling()
    {
        try
        {
            _facade.Start(_portName, _baudRate, _pollingDelayMilliseconds);
            AppendLine($"Опрос запущен: {_portName}, {_baudRate} бод.");
        }
        catch (Exception ex)
        {
            AppendLine($"Не удалось запустить опрос: {ex.Message}");
        }
    }

    private void OnSensorPolled(PollingInfo info)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => OnSensorPolled(info)));
            return;
        }

        var configuration = _facade.Configuration;
        var device = configuration?.Devices.FirstOrDefault(item => item.Name == info.DeviceName);
        var sensor = device?.Sensors.FirstOrDefault(item => item.Name == info.SensorName);
        string? displayValue = sensor is null
            ? info.Value
            : _databaseSession.FormatReadingValue(sensor, info.Value);

        if (!info.IsSuccess && device is not null && sensor is not null)
        {
            try { _databaseSession.SaveReading(device, sensor, info.Value, crcIsValid: false); }
            catch (Exception ex) { AppendLine($"Ошибка записи предупреждения: {ex.Message}"); }
        }

        string result = info.IsSuccess
            ? $"{info.DeviceName} / {info.SensorName}: {displayValue} — Success"
            : $"{info.DeviceName} / {info.SensorName}: Warning — {info.ErrorMessage}";
        AppendLine(result);
    }

    private void OnCycleCompleted()
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action(OnCycleCompleted));
            return;
        }
        AppendLine($"Цикл {_cycleNumber++ + 1} завершён.");
    }

    private void AppendLine(string text)
    {
        _list.Items.Add($"[{DateTime.Now:HH:mm:ss}] {text}");
        if (_list.Items.Count > 500) _list.Items.RemoveAt(0);
        if (_list.Items.Count > 0) _list.TopIndex = _list.Items.Count - 1;
    }
}
