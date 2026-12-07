using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace MyDBMS.WinForms.XMLReader;

/// <summary>Reads device and register configuration from the XML export.</summary>
internal sealed class ModbusConfigurationReader
{
    public const string BundledConfigurationRelativePath = "XMLReader\\MotorEmulation.xml";

    public ModbusConfiguration ReadBundledConfiguration()
    {
        string assemblyDirectory = Path.GetDirectoryName(typeof(ModbusConfigurationReader).Assembly.Location)
            ?? AppContext.BaseDirectory;
        return Read(Path.Combine(assemblyDirectory, BundledConfigurationRelativePath));
    }

    public ModbusConfiguration Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    public ModbusConfiguration Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead) throw new ArgumentException("Поток XML должен поддерживать чтение.", nameof(stream));

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            CloseInput = false
        };

        using var xmlReader = XmlReader.Create(stream, settings);
        XDocument document;
        try
        {
            document = XDocument.Load(xmlReader, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"Не удалось прочитать XML-конфигурацию Modbus: {ex.Message}", ex);
        }

        XElement root = document.Root
            ?? throw new InvalidDataException("XML-конфигурация пуста: корневой элемент Servers не найден.");
        if (!NameIs(root, "Servers"))
            throw new InvalidDataException($"Ожидался корневой элемент <Servers>, получен <{root.Name.LocalName}>.");

        var servers = ChildElements(root, "Server")
            .Select(ReadServer)
            .ToArray();
        return new ModbusConfiguration(servers);
    }

    private static ModbusServerConfiguration ReadServer(XElement element)
    {
        string name = RequiredText(element, "Name", "Server");
        int? port = OptionalInt(element, "Port");
        var devices = ChildElements(element, "Device")
            .Select(device => ReadDevice(device, name, port))
            .ToArray();

        return new ModbusServerConfiguration(
            Name: name,
            Port: port,
            Description: OptionalText(element, "Desc"),
            Mode: OptionalText(element, "Mode"),
            CommPort: OptionalText(element, "COMMPORT"),
            BaudRate: OptionalInt(element, "BAUD"),
            Parity: OptionalInt(element, "PARITY"),
            StopBits: OptionalInt(element, "STOPS"),
            DataBits: OptionalInt(element, "BITS"),
            Interval: OptionalInt(element, "INTERVAL"),
            Devices: Array.AsReadOnly(devices));
    }

    private static ModbusDeviceConfiguration ReadDevice(XElement element, string serverName, int? serverPort)
    {
        string name = RequiredText(element, "Name", $"Device в сервере '{serverName}'");
        int address = RequiredInt(element, "Number", $"Device '{name}'");
        var sensors = ChildElements(element, "Register")
            .Select(register => ReadSensor(register, name))
            .ToArray();

        return new ModbusDeviceConfiguration(
            ServerName: serverName,
            ServerPort: serverPort,
            Name: name,
            Address: address,
            Description: OptionalText(element, "Description"),
            Sensors: Array.AsReadOnly(sensors));
    }

    private static ModbusSensorConfiguration ReadSensor(XElement element, string deviceName)
    {
        string name = RequiredText(element, "Name", $"Register в устройстве '{deviceName}'");
        string context = $"Register '{name}' устройства '{deviceName}'";

        return new ModbusSensorConfiguration(
            Name: name,
            RegisterAddress: RequiredInt(element, "Addr", context),
            BitAddress: OptionalInt(element, "BitAddr") ?? 0,
            ValueTypeCode: OptionalInt(element, "vType"),
            WorkType: OptionalInt(element, "WorkType"),
            DataFormat: OptionalInt(element, "DataFormat"),
            PeriodMilliseconds: OptionalInt(element, "Period"),
            RegisterCount: OptionalInt(element, "RegsCount"),
            FullName: OptionalText(element, "RegFullName"),
            Description: OptionalText(element, "Description"));
    }

    private static string RequiredText(XElement parent, string childName, string context)
    {
        string? value = OptionalText(parent, childName);
        return value ?? throw new InvalidDataException($"В {context} отсутствует обязательный элемент <{childName}>.");
    }

    private static int RequiredInt(XElement parent, string childName, string context)
    {
        string value = RequiredText(parent, childName, context);
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result))
            return result;

        throw new InvalidDataException($"Элемент <{childName}> в {context} должен содержать целое число, получено '{value}'.");
    }

    private static int? OptionalInt(XElement parent, string childName)
    {
        string? value = OptionalText(parent, childName);
        if (value is null) return null;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result))
            return result;

        throw new InvalidDataException($"Элемент <{childName}> должен содержать целое число, получено '{value}'.");
    }

    private static string? OptionalText(XElement parent, string childName)
    {
        XElement? child = ChildElement(parent, childName);
        string? value = child?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static IEnumerable<XElement> ChildElements(XElement parent, string childName) =>
        parent.Elements().Where(element => NameIs(element, childName));

    private static XElement? ChildElement(XElement parent, string childName) =>
        ChildElements(parent, childName).FirstOrDefault();

    private static bool NameIs(XElement element, string expectedName) =>
        element.Name.LocalName.Equals(expectedName, StringComparison.OrdinalIgnoreCase);
}
