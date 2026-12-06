#pragma once

#include <stdint.h>

#ifdef MODBUS_EXPORTS
    #define MODBUS_API __declspec(dllexport)
#else
    #define MODBUS_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif

    // Непрозрачный тип хэндла (в C# приходит как IntPtr / SafeHandle)
    typedef struct ModbusMasterHandle ModbusMasterHandle;

    enum ModbusStatusCode {
        MODBUS_OK = 0,
        MODBUS_ERR_INVALID_ARG = 1,
        MODBUS_ERR_NOT_OPEN = 2,
        MODBUS_ERR_OPEN_FAILED = 3,
        MODBUS_ERR_IO_OR_TIMEOUT = 4,
        MODBUS_ERR_INTERNAL = 5
    };

    MODBUS_API ModbusMasterHandle* __cdecl modbus_create(void);
    MODBUS_API void __cdecl modbus_destroy(ModbusMasterHandle* handle);

    MODBUS_API int __cdecl modbus_open(
        ModbusMasterHandle* handle,
        const char* portName,
        int baudRate);

    MODBUS_API void __cdecl modbus_close(ModbusMasterHandle* handle);

    MODBUS_API int __cdecl modbus_read_holding_registers(
        ModbusMasterHandle* handle,
        uint8_t slaveId,
        uint16_t startAddress,
        uint16_t quantity,
        uint16_t* outRegisters);

    MODBUS_API int __cdecl modbus_get_last_error(
        ModbusMasterHandle* handle,
        char* buffer,
        int bufferSize);

#ifdef __cplusplus
}
#endif