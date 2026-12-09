using System.Runtime.InteropServices;

namespace MyDBMS.WinForms.Modbus;

internal enum ModbusStatusCode : int
{
    Ok = 0,
    InvalidArg = 1,
    NotOpen = 2,
    OpenFailed = 3,
    IoOrTimeout = 4,
    Internal = 5
}

internal static class ModbusClient
{
    private const string LibraryName = "ModbusDll.dll";

    [DllImport(LibraryName, EntryPoint = "modbus_create", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr Create();

    [DllImport(LibraryName, EntryPoint = "modbus_destroy", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void Destroy(IntPtr master);

    [DllImport(LibraryName, EntryPoint = "modbus_open", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Open(
        IntPtr master,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string port,
        int baudRate);

    [DllImport(LibraryName, EntryPoint = "modbus_close", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void Close(IntPtr master);

    [DllImport(LibraryName, EntryPoint = "modbus_read_holding_registers", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ReadHoldingRegisters(
        IntPtr master,
        byte slaveId,
        ushort startAddress,
        ushort quantity,
        [Out] ushort[] outRegisters);

    [DllImport(LibraryName, EntryPoint = "modbus_get_last_error", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int GetLastError(
        IntPtr master,
        [Out] byte[] buffer,
        int bufferSize);
}
