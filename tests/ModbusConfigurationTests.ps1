param(
    [string]$AssemblyPath = (Join-Path $PSScriptRoot '..\MyDBMS.WinForms\bin\x64\Debug\net8.0-windows\MyDBMS.WinForms.dll'),
    [string]$ConfigurationPath = (Join-Path $PSScriptRoot '..\MyDBMS.WinForms\XMLReader\MotorEmulation.xml')
)

$ErrorActionPreference = 'Stop'

function Assert-Equal($actual, $expected, [string]$message) {
    if ($actual -ne $expected) {
        throw "$message Expected '$expected', got '$actual'."
    }
}

function Get-PropertyValue($instance, [string]$name) {
    return $instance.GetType().GetProperty($name).GetValue($instance)
}

if (-not (Test-Path -LiteralPath $AssemblyPath)) {
    throw "WinForms assembly not found: $AssemblyPath. Build MyDBMS.WinForms first."
}
if (-not (Test-Path -LiteralPath $ConfigurationPath)) {
    throw "Modbus XML configuration not found: $ConfigurationPath"
}

$assembly = [System.Reflection.Assembly]::LoadFrom([System.IO.Path]::GetFullPath($AssemblyPath))
$readerType = $assembly.GetType('MyDBMS.WinForms.XMLReader.ModbusConfigurationReader', $true)
$reader = [Activator]::CreateInstance($readerType)
$readFromPath = $readerType.GetMethod('Read', [type[]]@([string]))
$configuration = $readFromPath.Invoke($reader, @([System.IO.Path]::GetFullPath($ConfigurationPath)))
$bundledConfiguration = $readerType.GetMethod('ReadBundledConfiguration').Invoke($reader, @())
Assert-Equal (@(Get-PropertyValue $bundledConfiguration 'Devices').Count) 4 'Bundled XML copy and reader.'

$devices = @(Get-PropertyValue $configuration 'Devices')
Assert-Equal $devices.Count 4 'Parsed device count.'
Assert-Equal ((Get-PropertyValue $devices[0] 'Name')) 'TemperatureSensor_1' 'First device name.'
Assert-Equal ((Get-PropertyValue $devices[0] 'Address')) 1 'First device slave address from Device/Number.'
Assert-Equal ((Get-PropertyValue $devices[0] 'ServerPort')) 502 'Server port.'

$allSensors = @($devices | ForEach-Object { Get-PropertyValue $_ 'Sensors' })
$sensorCount = 0
foreach ($sensorList in $allSensors) { $sensorCount += $sensorList.Count }
Assert-Equal $sensorCount 5 'Parsed sensor/register count.'
$temperatureSensors = @(Get-PropertyValue $devices[0] 'Sensors')
Assert-Equal $temperatureSensors.Count 2 'Temperature device sensor count.'
Assert-Equal ((Get-PropertyValue $temperatureSensors[0] 'Name')) 'Temp' 'Sensor name.'
Assert-Equal ((Get-PropertyValue $temperatureSensors[0] 'RegisterAddress')) 0 'Sensor register address.'
Assert-Equal ((Get-PropertyValue $temperatureSensors[0] 'BitAddress')) 0 'Sensor bit address.'
if ($temperatureSensors[0].GetType().GetProperty('Value')) {
    throw 'Configuration sensor model must not expose the sample XML Value as a live measurement.'
}

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("MyDBMS_ModbusConfig_" + [guid]::NewGuid().ToString('N'))
$databasePath = "$tempRoot.db"
$invalidDatabasePath = "$tempRoot-invalid.db"
$invalidConfigurationPath = "$tempRoot-invalid.xml"
$database = $null
$invalidDatabase = $null
try {
    $databaseType = $assembly.GetType('MyDBMS.WinForms.Interop.NativeDatabase', $true)
    $database = $databaseType.GetMethod('Create').Invoke($null, @($databasePath))

    $loaderType = $assembly.GetType('MyDBMS.WinForms.XMLReader.ModbusConfigurationLoader', $true)
    $loader = [Activator]::CreateInstance($loaderType)
    $loadedConfiguration = $loaderType.GetMethod('LoadForDatabase').Invoke(
        $loader,
        @([System.IO.Path]::GetFullPath($ConfigurationPath), $database))

    $tableName = 'ModbusReadings'
    $schema = $databaseType.GetMethod('GetSchema').Invoke($database, @($tableName))
    $columns = @(Get-PropertyValue $schema 'Columns')
    $expectedNames = @('RegisterAddress', 'SensorName', 'DeviceAddress', 'DeviceName', 'Value', 'Status', 'DeviceDescription')
    Assert-Equal $columns.Count $expectedNames.Count 'Readings table column count.'
    for ($i = 0; $i -lt $expectedNames.Count; $i++) {
        Assert-Equal ((Get-PropertyValue $columns[$i] 'Name')) $expectedNames[$i] "Readings table column $i name."
    }

    $emptyRows = @($databaseType.GetMethod('Scan').Invoke($database, @($tableName)))
    Assert-Equal $emptyRows.Count 0 'The XML sample values must not be inserted as readings.'

    $managerType = $assembly.GetType('MyDBMS.WinForms.XMLReader.ModbusReadingsTableManager', $true)
    $manager = [Activator]::CreateInstance($managerType)
    $readingType = $assembly.GetType('MyDBMS.WinForms.XMLReader.ModbusReading', $true)
    $statusType = $assembly.GetType('MyDBMS.WinForms.XMLReader.ModbusReadingStatus', $true)
    $warningStatus = [Enum]::Parse($statusType, 'Warning')
    $reading = [Activator]::CreateInstance(
        $readingType,
        [object[]]@(0, 'Temp', 1, 'TemperatureSensor_1', '23.75', $warningStatus, 'Датчик температуры'))
    $managerType.GetMethod('Insert').Invoke($manager, @($database, $reading)) | Out-Null

    $rows = @($databaseType.GetMethod('Scan').Invoke($database, @($tableName)))
    Assert-Equal $rows.Count 1 'Inserted reading count.'
    $values = Get-PropertyValue $rows[0] 'Values'
    Assert-Equal $values['Status'].GetString() 'Warning' 'Reading status mapping.'
    Assert-Equal $values['Value'].GetString() '23.75' 'Reading value mapping.'
    Assert-Equal $values['DeviceName'].GetString() 'TemperatureSensor_1' 'Reading device mapping.'

    $loaderType.GetMethod('LoadForDatabase').Invoke(
        $loader,
        @([System.IO.Path]::GetFullPath($ConfigurationPath), $database)) | Out-Null
    Assert-Equal (@($databaseType.GetMethod('ListTables').Invoke($database, @())).Count) 1 'Repeated load must not duplicate the table.'

    [System.IO.File]::WriteAllText(
        $invalidConfigurationPath,
        '<Servers><Server><Name>Invalid</Name><Device><Name>MissingAddress</Name></Device></Server></Servers>')
    $invalidDatabase = $databaseType.GetMethod('Create').Invoke($null, @($invalidDatabasePath))
    try {
        $loaderType.GetMethod('LoadForDatabase').Invoke(
            $loader,
            @([System.IO.Path]::GetFullPath($invalidConfigurationPath), $invalidDatabase)) | Out-Null
        throw 'Invalid configuration unexpectedly loaded.'
    }
    catch {
        $caughtException = $_.Exception
        while ($caughtException.InnerException) { $caughtException = $caughtException.InnerException }
        Assert-Equal $caughtException.GetType().Name 'InvalidDataException' 'Invalid configuration error type.'
    }
    Assert-Equal (@($databaseType.GetMethod('ListTables').Invoke($invalidDatabase, @())).Count) 0 'Invalid XML must not create a database table.'
}
finally {
    if ($database) { $database.Dispose() }
    if ($invalidDatabase) { $invalidDatabase.Dispose() }
    foreach ($path in @($databasePath, "$databasePath.wal", $invalidDatabasePath, "$invalidDatabasePath.wal", $invalidConfigurationPath)) {
        if (Test-Path -LiteralPath $path) { [System.IO.File]::Delete($path) }
    }
}

Write-Output 'PASS: XML parsing, addresses, seven-column schema, sample-value exclusion, reading insert, idempotent setup, and invalid-config handling.'
