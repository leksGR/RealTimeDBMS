# Дополнительные тесты структур данных

Файл `IndexesAndEdfStress.cpp` проверяет B-Tree, пакетно строимый T-Tree и EDF Scheduler без запуска WinForms.

## Запуск в Visual Studio Developer Command Prompt (x64)

Из корневой папки распакованного проекта:

```bat
cl /nologo /std:c++17 /EHsc /W4 /I. tests\IndexesAndEdfStress.cpp /Fe:tests\IndexesAndEdfStress.exe
tests\IndexesAndEdfStress.exe
```

Ожидаемый результат:

```text
PASS: B-Tree/T-Tree 50k random-key lookup, duplicate keys, range traversal, T-Tree erase, EDF serial-lane scheduling.
```

Тесты проверяют структуру индекса и модель планировщика. Они не заменяют тесты физического файла, WAL/Recovery или ручную проверку WinForms на Windows.

## Проверка XML-конфигурации Modbus и схемы таблицы

После сборки `MyDBMS.WinForms` в `Debug | x64` запустите в PowerShell:

```powershell
pwsh -NoProfile -File tests\ModbusConfigurationTests.ps1
```

Скрипт читает `MotorEmulation.xml`, сверяет устройства, адреса и регистры, создаёт временную БД, проверяет таблицу `ModbusReadings`, записывает одно тестовое показание, проверяет повторную загрузку и убеждается, что ошибочный XML не создаёт таблицу. Временные файлы удаляются после проверки.

## Проверка ошибочной транзакции через C API

Файл `transaction_failed_state.py` проверяет, что ошибка записи внутри явной транзакции переводит её в `Failed`, блокирует дальнейшие изменения и COMMIT, а ROLLBACK возвращает соединение в рабочее состояние. Запуск после сборки DLL: `python tests\transaction_failed_state.py path\to\MyDBMS.Native.dll`.
