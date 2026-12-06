#define MODBUS_EXPORTS
#include "ModbusApi.h"
#include "Master.h"

#include <cstring>
#include <exception>
#include <memory>
#include <new>
#include <string>
#include <vector>

struct ModbusMasterHandle
{
    std::unique_ptr<Master> master;
    std::string lastError;
};

ModbusMasterHandle* __cdecl modbus_create(void)
{
    return new (std::nothrow) ModbusMasterHandle();
}

void __cdecl modbus_destroy(ModbusMasterHandle* handle)
{
    delete handle;
}

int __cdecl modbus_open(ModbusMasterHandle* handle, const char* portName, int baudRate)
{
    if (!handle || !portName || baudRate <= 0)
        return MODBUS_ERR_INVALID_ARG;

    try
    {
        handle->lastError.clear();
        handle->master = std::make_unique<Master>(std::string(portName), baudRate);
        return MODBUS_OK;
    }
    catch (const std::exception& ex)
    {
        handle->master.reset();
        handle->lastError = ex.what();
        return MODBUS_ERR_OPEN_FAILED;
    }
    catch (...)
    {
        handle->master.reset();
        handle->lastError = "Unknown native exception in modbus_open.";
        return MODBUS_ERR_INTERNAL;
    }
}

void __cdecl modbus_close(ModbusMasterHandle* handle)
{
    if (!handle) return;
    handle->master.reset();
}

int __cdecl modbus_read_holding_registers(
    ModbusMasterHandle* handle,
    uint8_t slaveId,
    uint16_t startAddress,
    uint16_t quantity,
    uint16_t* outRegisters)
{
    if (!handle || !outRegisters || quantity == 0)
        return MODBUS_ERR_INVALID_ARG;

    if (!handle->master)
    {
        handle->lastError = "Port is not open.";
        return MODBUS_ERR_NOT_OPEN;
    }

    try
    {
        handle->lastError.clear();
        std::vector<uint16_t> regs = handle->master->ReadHoldingRegisters(slaveId, startAddress, quantity);
        if (regs.size() < quantity)
        {
            handle->lastError = "No response or incomplete frame from slave.";
            return MODBUS_ERR_IO_OR_TIMEOUT;
        }
        std::memcpy(outRegisters, regs.data(), quantity * sizeof(uint16_t));
        return MODBUS_OK;
    }
    catch (const std::exception& ex)
    {
        handle->lastError = ex.what();
        return MODBUS_ERR_IO_OR_TIMEOUT;
    }
    catch (...)
    {
        handle->lastError = "Unknown native exception in read.";
        return MODBUS_ERR_INTERNAL;
    }
}

int __cdecl modbus_get_last_error(ModbusMasterHandle* handle, char* buffer, int bufferSize)
{
    if (!handle || !buffer || bufferSize <= 0)
        return 0;

    const size_t copyLen = (std::min)(handle->lastError.size(), static_cast<size_t>(bufferSize - 1));
    if (copyLen > 0)
        std::memcpy(buffer, handle->lastError.data(), copyLen);
    buffer[copyLen] = '\0';
    return static_cast<int>(copyLen);
}