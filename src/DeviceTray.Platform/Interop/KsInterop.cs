using System.Runtime.InteropServices;

namespace DeviceTray.Platform.Interop;

/// <summary>
/// IKsControl (ks.h) – sends kernel-streaming property requests to the audio driver's KS filter.
/// Vtable after IUnknown: KsProperty, KsMethod, KsEvent.
/// </summary>
[ComImport]
[Guid("28F54685-06FD-11D2-B27A-00A0C9223196")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IKsControl
{
    [PreserveSig]
    int KsProperty(ref KsProperty property, uint propertyLength, IntPtr propertyData, uint dataLength, out uint bytesReturned);

    [PreserveSig]
    int KsMethod(ref KsProperty method, uint methodLength, IntPtr methodData, uint dataLength, out uint bytesReturned);

    [PreserveSig]
    int KsEvent(IntPtr ksEvent, uint eventLength, IntPtr eventData, uint dataLength, out uint bytesReturned);
}

/// <summary>KSPROPERTY / KSIDENTIFIER: GUID Set, ULONG Id, ULONG Flags (24 bytes, 8-byte aligned union).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct KsProperty(Guid set, uint id, uint flags)
{
    public Guid Set = set;
    public uint Id = id;
    public uint Flags = flags;
}

internal static class KsConstants
{
    public const uint KSPROPERTY_TYPE_GET = 0x00000001;
    public const uint KSPROPERTY_TYPE_SET = 0x00000002;

    /// <summary>KSPROPSETID_BtAudio (bthhfpddi.h / bthdef.h).</summary>
    public static readonly Guid KSPROPSETID_BtAudio = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");

    /// <summary>Asks the Bluetooth audio driver to (re)connect the device's audio profiles.</summary>
    public const uint KSPROPERTY_ONESHOT_RECONNECT = 0;

    /// <summary>Asks the Bluetooth audio driver to disconnect the device's audio profiles.</summary>
    public const uint KSPROPERTY_ONESHOT_DISCONNECT = 1;
}
