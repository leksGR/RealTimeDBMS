# ModbusSession: инструкция для фасада

Фасад отвечает за Modbus-запросы и разбор ответов. `ModbusSession` отвечает за конфигурацию и запись в БД. Для рабочего сценария фасаду достаточно одного класса и трёх методов: `Open`, `LoadConfiguration`, `SaveReading`.

## Готовая БД

Если файл БД уже создан и открыт отдельно для фасада:

```csharp
using MyDBMS.WinForms.XMLReader;

using var session = ModbusSession.Open(databasePath);
ModbusConfiguration config = session.LoadConfiguration(xmlPath);

foreach (ModbusDeviceConfiguration device in config.Devices)
{
    foreach (ModbusSensorConfiguration sensor in device.Sensors)
    {
        ModbusResponse response = await ReadFromSlaveAsync(
            slaveAddress: device.Address,
            registerAddress: sensor.RegisterAddress,
            bitAddress: sensor.BitAddress);

        session.SaveReading(device, sensor, response.Value, response.CrcIsValid);
    }
}
```

`ModbusResponse` и `ReadFromSlaveAsync` здесь условные: их предоставляет фасад. Он получает из конфигурации параметры запроса, отправляет его слейву и сообщает сессии значение и результат CRC.

## Откуда берётся databasePath в WinForms

Кнопка **Файл → Создать базу данных** показывает `SaveFileDialog`. Когда пользователь подтверждает путь, `MainForm.CreateDatabase()` вызывает `NativeDatabase.Create(dialog.FileName)` и сохраняет полный путь в `_databasePath`. Это и есть файл новой БД; отдельную БД ридер не создаёт.

Поскольку главное окно уже держит этот файл открытым в `_database`, фасад внутри этого же WinForms-приложения должен использовать тот же handle, а не второй `Open`:

```csharp
using var session = ModbusSession.Attach(_database); // внутри MyDBMS.WinForms
var config = session.LoadBundledConfiguration();
```

`Attach` внутренний и предназначен для главного окна: при Dispose он не закрывает `_database`. Если фасад запускается отдельно и никто ещё не открыл этот файл, передайте сохранённый путь:

```csharp
using var session = ModbusSession.Open(_databasePath);
var config = session.LoadConfiguration(xmlPath);
```

Не открывайте файл повторно через `Open`, пока главное окно уже держит его открытым.

## Создать БД в этом же сценарии

```csharp
using var session = ModbusSession.Create("data.db");
var config = session.LoadConfiguration("MotorEmulation.xml");
// дальше тот же цикл опроса и SaveReading
```

Если XML лежит рядом с приложением в `XMLReader\MotorEmulation.xml`, используйте `session.LoadBundledConfiguration()` вместо `LoadConfiguration(xmlPath)`. При ручном чтении передавайте полный или корректно разрешённый относительно рабочего каталога путь.

## Что делает API

- `Open(path)` открывает существующий файл БД. `Create(path)` создаёт новый.
- `LoadConfiguration(xmlPath)` проверяет XML и только после успешного разбора создаёт либо проверяет таблицу `ModbusReadings`. Возвращает конфигурацию и сохраняет её в сессии.
- `config.Devices` — устройства; `device.Address` — Modbus slave/unit address; `device.Sensors` — регистры датчиков этого устройства.
- `sensor.RegisterAddress` берётся из `<Register>/<Addr>`, `sensor.BitAddress` — из `<BitAddr>`. Значения сохраняются так, как заданы в XML, без пересчёта смещения.
- `SaveReading(device, sensor, value, crcIsValid)` сам заполняет адрес регистра, имя датчика, адрес/имя устройства и описание. `true` даёт статус `Success`, `false` — `Warning`. Метод проверяет, что устройство и датчик взяты из загруженной конфигурации.
- Для датчиков XML с `vType=3`, `DataFormat=4`, `RegsCount=2` при записи меняется порядок 16-битных слов, чтобы получить исходное 32-битное целое; для `StartTime` с `vType=7`, `DataFormat=8`, `RegsCount=4` регистры декодируются в дату/время. Это соответствует порядку слов в текущем XML.
- Каждое чтение добавляется отдельной строкой. Повторный `LoadConfiguration` не создаёт вторую таблицу; несовместимая существующая схема приводит к ошибке с пояснением.
- Значения `<Value>` из XML не вставляются: это конфигурационные/примерные значения, а не свежие ответы. Столбец `Value` имеет тип String, чтобы принимать разные типы данных регистров.
- В таблице ровно семь полей: `RegisterAddress`, `SensorName`, `DeviceAddress`, `DeviceName`, `Value`, `Status`, `DeviceDescription`. Идентификатор записи MyDBMS создаёт отдельно.

## Жизненный цикл и ошибки

Сессию открывайте один раз на цикл сбора и освобождайте через `using`. Не открывайте тот же файл второй сессией, пока им уже владеет окно MyDBMS: ядро не рассчитано на одновременные handles одного файла. Внутри WinForms `ModbusSession.Attach(_database)` переиспользует уже открытый handle.

Ошибки чтения XML, несовместимая схема и ошибки ядра выбрасываются как исключения. Фасаду следует показывать/логировать исключение и не продолжать цикл записи после ошибки подготовки.
