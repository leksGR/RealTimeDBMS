using MyDBMS.WinForms.Interop;
using MyDBMS.WinForms.Modbus;
using MyDBMS.WinForms.XMLReader;
using System.Globalization;
using System.Text;

internal sealed record PollingInfo(
    string DeviceName,
    string SensorName,
    string? Value,
    bool IsSuccess,
    string? ErrorMessage);

internal sealed class ModbusPollingFacade : IDisposable
{
    private readonly ModbusSession _session;
    private readonly object _nativeSync = new();
    private IntPtr _masterHandle;
    private CancellationTokenSource? _cts;
    private Task? _pollingTask;
    private bool _disposed;

    public bool IsRunning => _pollingTask is { IsCompleted: false };
    public ModbusConfiguration? Configuration => _session.Configuration;

    public event Action<PollingInfo>? SensorPolled;
    public event Action? CycleCompleted;

    public ModbusPollingFacade(NativeDatabase database)
    {
        _session = ModbusSession.Attach(database);
        _masterHandle = ModbusClient.Create();
        if (_masterHandle == IntPtr.Zero)
        {
            _session.Dispose();
            throw new InvalidOperationException("Не удалось создать экземпляр Modbus-мастера.");
        }
    }

    public ModbusConfiguration LoadConfiguration(string? xmlPath = null) =>
        string.IsNullOrWhiteSpace(xmlPath)
            ? _session.LoadBundledConfiguration()
            : _session.LoadConfiguration(xmlPath);

    public void Start(string portName, int baudRate, int delayMs = 200)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRunning) return;
        if (Configuration is null)
            throw new InvalidOperationException("Сначала загрузите XML-конфигурацию.");

        string normalizedPort = portName.StartsWith(@"\\.\", StringComparison.Ordinal)
            ? portName
            : $@"\\.\{portName}";

        lock (_nativeSync)
        {
            var status = (ModbusStatusCode)ModbusClient.Open(_masterHandle, normalizedPort, baudRate);
            if (status != ModbusStatusCode.Ok)
                throw new InvalidOperationException($"Не удалось открыть порт {portName}: {ReadLastErrorLocked()}");
        }

        _cts = new CancellationTokenSource();

        _pollingTask = RunLoopAsync(delayMs, _cts.Token);
    }

    public async Task StopAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync();
        }

        if (_pollingTask is not null)
        {
            try { await _pollingTask; }
            catch (OperationCanceledException) { }
            _pollingTask = null;
        }

        _cts?.Dispose();
        _cts = null;

        lock (_nativeSync)
        {
            if (_masterHandle != IntPtr.Zero)
                ModbusClient.Close(_masterHandle);
        }
    }

    private async Task RunLoopAsync(int delayMs, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                foreach (var device in Configuration!.Devices)
                {
                    foreach (var sensor in device.Sensors)
                    {
                        ct.ThrowIfCancellationRequested();

                        var (status, regs, error) = await Task.Run(
                            () => ReadNative(device, sensor), ct);

                        if (_disposed || ct.IsCancellationRequested)
                            return;

                        if (status == ModbusStatusCode.Ok)
                        {
                            string value = FormatRegisters(regs, sensor);
                            _session.SaveReading(device, sensor, value, crcIsValid: true);
                            SensorPolled?.Invoke(new(device.Name, sensor.Name, value, true, null));
                        }
                        else
                        {
                            SensorPolled?.Invoke(new(device.Name, sensor.Name, null, false, error));
                        }

                        await Task.Delay(delayMs, ct);
                    }
                }

                CycleCompleted?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            // Штатная остановка цикла
        }
    }

    private (ModbusStatusCode Status, ushort[] Registers, string? Error) ReadNative(
        ModbusDeviceConfiguration device, ModbusSensorConfiguration sensor)
    {
        byte slaveId = checked((byte)device.Address);
        ushort startAddress = checked((ushort)sensor.RegisterAddress);
        ushort quantity = checked((ushort)(sensor.RegisterCount ?? 1));
        var buffer = new ushort[quantity];

        lock (_nativeSync)
        {
            if (_disposed || _masterHandle == IntPtr.Zero)
                return (ModbusStatusCode.NotOpen, Array.Empty<ushort>(), "Мастер закрыт.");

            var status = (ModbusStatusCode)ModbusClient.ReadHoldingRegisters(
                _masterHandle, slaveId, startAddress, quantity, buffer);

            if (status != ModbusStatusCode.Ok)
                return (status, Array.Empty<ushort>(), ReadLastErrorLocked());

            return (ModbusStatusCode.Ok, buffer, null);
        }
    }

    private string ReadLastErrorLocked()
    {
        byte[] bytes = new byte[256];
        int len = ModbusClient.GetLastError(_masterHandle, bytes, bytes.Length);
        return len > 0
            ? Encoding.UTF8.GetString(bytes, 0, Math.Min(len, bytes.Length))
            : "Неизвестная ошибка Modbus DLL.";
    }

    private static string FormatRegisters(ushort[] registers, ModbusSensorConfiguration sensor)
    {
        if (registers.Length == 0) return string.Empty;
        if (registers.Length == 1) return registers[0].ToString(CultureInfo.InvariantCulture);
        if (registers.Length == 2 && sensor.ValueTypeCode == 3)
        {
            int value = (registers[0] << 16) | registers[1];
            return value.ToString(CultureInfo.InvariantCulture);
        }

        return string.Join(" ", registers.Select(r => $"0x{r:X4}"));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;

        lock (_nativeSync)
        {
            if (_masterHandle != IntPtr.Zero)
            {
                ModbusClient.Close(_masterHandle);
                ModbusClient.Destroy(_masterHandle);
                _masterHandle = IntPtr.Zero;
            }
        }

        _session.Dispose();
    }
}