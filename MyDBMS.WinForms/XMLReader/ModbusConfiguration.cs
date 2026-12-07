namespace MyDBMS.WinForms.XMLReader;

public sealed class ModbusConfiguration
{
    public IReadOnlyList<ModbusServerConfiguration> Servers { get; }
    public IReadOnlyList<ModbusDeviceConfiguration> Devices { get; }

    public ModbusConfiguration(IEnumerable<ModbusServerConfiguration> servers)
    {
        Servers = Array.AsReadOnly(servers.ToArray());
        Devices = Array.AsReadOnly(Servers.SelectMany(server => server.Devices).ToArray());
    }
}

public sealed record ModbusServerConfiguration(
    string Name,
    int? Port,
    string? Description,
    string? Mode,
    string? CommPort,
    int? BaudRate,
    int? Parity,
    int? StopBits,
    int? DataBits,
    int? Interval,
    IReadOnlyList<ModbusDeviceConfiguration> Devices);

public sealed record ModbusDeviceConfiguration(
    string ServerName,
    int? ServerPort,
    string Name,
    int Address,
    string? Description,
    IReadOnlyList<ModbusSensorConfiguration> Sensors);

public sealed record ModbusSensorConfiguration(
    string Name,
    int RegisterAddress,
    int BitAddress,
    int? ValueTypeCode,
    int? WorkType,
    int? DataFormat,
    int? PeriodMilliseconds,
    int? RegisterCount,
    string? FullName,
    string? Description);

public enum ModbusReadingStatus
{
    Success,
    Warning
}

internal sealed record ModbusReading(
    int RegisterAddress,
    string SensorName,
    int DeviceAddress,
    string DeviceName,
    string? Value,
    ModbusReadingStatus Status,
    string? DeviceDescription)
{
    public Dictionary<string, object?> ToDatabaseValues() => new(StringComparer.OrdinalIgnoreCase)
    {
        [ModbusReadingsTableManager.RegisterAddressColumn] = RegisterAddress,
        [ModbusReadingsTableManager.SensorNameColumn] = SensorName,
        [ModbusReadingsTableManager.DeviceAddressColumn] = DeviceAddress,
        [ModbusReadingsTableManager.DeviceNameColumn] = DeviceName,
        [ModbusReadingsTableManager.ValueColumn] = Value,
        [ModbusReadingsTableManager.StatusColumn] = Status.ToString(),
        [ModbusReadingsTableManager.DeviceDescriptionColumn] = DeviceDescription
    };
}
