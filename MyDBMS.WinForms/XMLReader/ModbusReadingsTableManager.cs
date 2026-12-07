using MyDBMS.WinForms.Interop;

namespace MyDBMS.WinForms.XMLReader;

/// <summary>Owns the database table schema used for Modbus readings.</summary>
internal sealed class ModbusReadingsTableManager
{
    public const string TableName = "ModbusReadings";
    public const string RegisterAddressColumn = "RegisterAddress";
    public const string SensorNameColumn = "SensorName";
    public const string DeviceAddressColumn = "DeviceAddress";
    public const string DeviceNameColumn = "DeviceName";
    public const string ValueColumn = "Value";
    public const string StatusColumn = "Status";
    public const string DeviceDescriptionColumn = "DeviceDescription";

    public IReadOnlyList<ColumnSchemaDto> CreateColumnDefinitions() => new[]
    {
        Column(RegisterAddressColumn, ColumnType.Int32, nullable: false),
        Column(SensorNameColumn, ColumnType.String, nullable: false, maxLength: 256),
        Column(DeviceAddressColumn, ColumnType.Int32, nullable: false),
        Column(DeviceNameColumn, ColumnType.String, nullable: false, maxLength: 256),
        // Values are stored as text so registers of different configured types fit one table.
        Column(ValueColumn, ColumnType.String, nullable: true),
        Column(StatusColumn, ColumnType.String, nullable: false, maxLength: 16),
        Column(DeviceDescriptionColumn, ColumnType.String, nullable: true, maxLength: 1024)
    };

    public void EnsureTable(NativeDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);

        bool exists = database.ListTables().Any(table =>
            table.Name.Equals(TableName, StringComparison.OrdinalIgnoreCase));
        if (!exists)
        {
            database.CreateTable(TableName, CreateColumnDefinitions());
            return;
        }

        ValidateExistingSchema(database.GetSchema(TableName));
    }

    public Guid Insert(NativeDatabase database, ModbusReading reading)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(reading);
        EnsureTable(database);
        return database.Insert(TableName, reading.ToDatabaseValues());
    }

    private void ValidateExistingSchema(TableSchemaDto existing)
    {
        ColumnSchemaDto[] expected = CreateColumnDefinitions().ToArray();
        if (existing.Columns.Count != expected.Length)
            throw IncompatibleSchema();

        for (int i = 0; i < expected.Length; i++)
        {
            ColumnSchemaDto actual = existing.Columns[i];
            ColumnSchemaDto required = expected[i];
            if (!actual.Name.Equals(required.Name, StringComparison.OrdinalIgnoreCase) ||
                actual.Type != required.Type ||
                actual.IsNullable != required.IsNullable ||
                actual.MaxLength != required.MaxLength)
                throw IncompatibleSchema();
        }
    }

    private static InvalidOperationException IncompatibleSchema() => new(
        $"Таблица '{TableName}' уже существует, но её столбцы не совпадают со схемой Modbus.");

    private static ColumnSchemaDto Column(string name, ColumnType type, bool nullable, int maxLength = 0) => new()
    {
        Name = name,
        Type = type,
        IsNullable = nullable,
        IsPrimaryKey = false,
        MaxLength = maxLength
    };
}
