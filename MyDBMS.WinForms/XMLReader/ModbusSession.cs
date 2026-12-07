using MyDBMS.WinForms.Interop;

namespace MyDBMS.WinForms.XMLReader;

/// <summary>
/// One integration point for loading the Modbus XML, preparing its readings table,
/// and saving values returned by the Modbus facade.
/// </summary>
public sealed class ModbusSession : IDisposable
{
    private readonly NativeDatabase _database;
    private readonly bool _ownsDatabase;
    private readonly ModbusConfigurationReader _reader = new();
    private readonly ModbusReadingsTableManager _tableManager = new();
    private bool _disposed;

    private ModbusSession(NativeDatabase database, bool ownsDatabase)
    {
        _database = database;
        _ownsDatabase = ownsDatabase;
    }

    /// <summary>Open an existing MyDBMS database for Modbus collection.</summary>
    public static ModbusSession Open(string databasePath) =>
        new(NativeDatabase.Open(databasePath), ownsDatabase: true);

    /// <summary>Create a new MyDBMS database for Modbus collection.</summary>
    public static ModbusSession Create(string databasePath) =>
        new(NativeDatabase.Create(databasePath), ownsDatabase: true);

    /// <summary>Load XML configuration and create or verify the ModbusReadings table.</summary>
    public ModbusConfiguration LoadConfiguration(string xmlPath)
    {
        EnsureNotDisposed();
        ModbusConfiguration configuration = _reader.Read(xmlPath);
        _tableManager.EnsureTable(_database);
        Configuration = configuration;
        return configuration;
    }

    /// <summary>Load the MotorEmulation.xml file shipped beside the application.</summary>
    public ModbusConfiguration LoadBundledConfiguration()
    {
        EnsureNotDisposed();
        ModbusConfiguration configuration = _reader.ReadBundledConfiguration();
        _tableManager.EnsureTable(_database);
        Configuration = configuration;
        return configuration;
    }

    /// <summary>The configuration most recently loaded by this session.</summary>
    public ModbusConfiguration? Configuration { get; private set; }

    /// <summary>Insert one response. CRC-valid responses are Success; invalid CRC responses are Warning.</summary>
    public Guid SaveReading(
        ModbusDeviceConfiguration device,
        ModbusSensorConfiguration sensor,
        string? value,
        bool crcIsValid)
    {
        EnsureNotDisposed();
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(sensor);

        if (Configuration is null)
            throw new InvalidOperationException("Сначала вызовите LoadConfiguration или LoadBundledConfiguration.");
        if (!Configuration.Devices.Contains(device))
            throw new ArgumentException("Устройство не принадлежит загруженной XML-конфигурации.", nameof(device));
        if (!device.Sensors.Contains(sensor))
            throw new ArgumentException($"Датчик '{sensor.Name}' не принадлежит устройству '{device.Name}'.", nameof(sensor));

        var reading = new ModbusReading(
            RegisterAddress: sensor.RegisterAddress,
            SensorName: sensor.Name,
            DeviceAddress: device.Address,
            DeviceName: device.Name,
            Value: value,
            Status: crcIsValid ? ModbusReadingStatus.Success : ModbusReadingStatus.Warning,
            DeviceDescription: device.Description);

        return _tableManager.Insert(_database, reading);
    }

    private void EnsureNotDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ModbusSession));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsDatabase) _database.Dispose();
    }

    // The WinForms host already owns the database handle. This internal adapter
    // reuses it so the UI does not open the same file a second time.
    internal static ModbusSession Attach(NativeDatabase database) => new(database, ownsDatabase: false);
}
