using Microsoft.Win32.SafeHandles;

namespace MyDBMS.WinForms.Interop;

internal sealed class SafeDatabaseHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeDatabaseHandle(IntPtr handle) : base(ownsHandle: true) => SetHandle(handle);

    protected override bool ReleaseHandle()
    {
        // The native close function always releases the handle, even if flushing reports an error.
        _ = NativeMethods.Close(handle);
        return true;
    }
}
