using System.Runtime.InteropServices;

namespace DeviceTray.Platform.Bluetooth;

/// <summary>
/// Drops the whole Bluetooth Classic link (ACL) of a paired device, the way "Disconnect" in Windows Settings does:
/// <c>IOCTL_BTH_DISCONNECT_DEVICE</c> (bthioctl.h) sent to the local radio with the device address.
/// <para>
/// Needed because the audio-profile disconnect (KS ONESHOT_DISCONNECT) only closes A2DP / hands-free; headsets that
/// keep another profile open (e.g. AVRCP or a vendor service) then stay "connected" and the row never changes.
/// </para>
/// </summary>
internal static partial class BluetoothLinkInterop
{
    // CTL_CODE(FILE_DEVICE_BLUETOOTH = 0x41, 0x03, METHOD_BUFFERED, FILE_ANY_ACCESS)
    private const uint IoctlBthDisconnectDevice = 0x0041000C;
    private const int ErrorNoMoreItems = 259;

    /// <summary>Returns 0 when a radio accepted the request, otherwise the last Win32 error.</summary>
    public static int Disconnect(ulong address)
    {
        var findParams = new FindRadioParams { Size = (uint)Marshal.SizeOf<FindRadioParams>() };
        IntPtr find;
        IntPtr radio;
        try
        {
            find = BluetoothFindFirstRadio(ref findParams, out radio);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return Marshal.GetHRForException(ex);
        }

        if (find == IntPtr.Zero)
        {
            int error = Marshal.GetLastPInvokeError();
            return error != 0 ? error : ErrorNoMoreItems;
        }

        int lastError = ErrorNoMoreItems;
        try
        {
            while (true)
            {
                try
                {
                    ulong input = address;
                    if (DeviceIoControl(radio, IoctlBthDisconnectDevice, ref input, sizeof(ulong), IntPtr.Zero, 0, out _, IntPtr.Zero))
                    {
                        return 0;
                    }

                    lastError = Marshal.GetLastPInvokeError();
                }
                finally
                {
                    CloseHandle(radio);
                }

                if (!BluetoothFindNextRadio(find, out radio))
                {
                    return lastError;
                }
            }
        }
        finally
        {
            BluetoothFindRadioClose(find);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FindRadioParams
    {
        public uint Size;
    }

    [LibraryImport("BluetoothApis.dll", SetLastError = true)]
    private static partial IntPtr BluetoothFindFirstRadio(ref FindRadioParams findParams, out IntPtr radio);

    [LibraryImport("BluetoothApis.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BluetoothFindNextRadio(IntPtr find, out IntPtr radio);

    [LibraryImport("BluetoothApis.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BluetoothFindRadioClose(IntPtr find);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        IntPtr device, uint code, ref ulong input, uint inputSize, IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
