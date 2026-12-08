using System.Runtime.InteropServices;
using DeviceTray.Platform.Interop;

namespace DeviceTray.Platform.Audio;

/// <summary>Raw properties of one endpoint, read from its property store.</summary>
internal sealed record EndpointProperties(
    string Id,
    EDataFlow Flow,
    uint State,
    string? FriendlyName,
    string? Description,
    string? InterfaceName,
    int? FormFactor,
    Guid? ContainerId);

/// <summary>Enumerates endpoints and reads their properties, releasing every COM object it touches.</summary>
internal static class EndpointReader
{
    public static List<EndpointProperties> Enumerate(IMMDeviceEnumerator enumerator, EDataFlow flow, uint stateMask)
    {
        var result = new List<EndpointProperties>();
        if (!HResult.Succeeded(enumerator.EnumAudioEndpoints(flow, stateMask, out var collection)) || collection is null)
        {
            return result;
        }

        try
        {
            if (!HResult.Succeeded(collection.GetCount(out uint count)))
            {
                return result;
            }

            for (uint i = 0; i < count; i++)
            {
                if (!HResult.Succeeded(collection.Item(i, out var device)) || device is null)
                {
                    continue;
                }

                try
                {
                    if (Read(device, flow) is { } props)
                    {
                        result.Add(props);
                    }
                }
                finally
                {
                    ComObjects.Release(device);
                }
            }
        }
        finally
        {
            ComObjects.Release(collection);
        }

        return result;
    }

    public static EndpointProperties? Read(IMMDevice device, EDataFlow flow)
    {
        if (!HResult.Succeeded(device.GetId(out var id)) || string.IsNullOrEmpty(id))
        {
            return null;
        }

        device.GetState(out uint state);
        if (flow == EDataFlow.All)
        {
            // Endpoint ids look like "{0.0.0.00000000}.{guid}" for render and "{0.0.1.00000000}.{guid}" for capture.
            flow = id.StartsWith("{0.0.1.", StringComparison.Ordinal) ? EDataFlow.Capture : EDataFlow.Render;
        }

        if (!HResult.Succeeded(device.OpenPropertyStore(0 /* STGM_READ */, out var store)) || store is null)
        {
            return new EndpointProperties(id, flow, state, null, null, null, null, null);
        }

        try
        {
            return new EndpointProperties(
                id,
                flow,
                state,
                GetString(store, PropertyKeys.DeviceFriendlyName),
                GetString(store, PropertyKeys.DeviceDescription),
                GetString(store, PropertyKeys.DeviceInterfaceFriendlyName),
                GetInt(store, PropertyKeys.AudioEndpointFormFactor),
                GetGuid(store, PropertyKeys.DeviceContainerId));
        }
        finally
        {
            ComObjects.Release(store);
        }
    }

    public static string? GetDefaultId(IMMDeviceEnumerator enumerator, EDataFlow flow, ERole role)
    {
        if (!HResult.Succeeded(enumerator.GetDefaultAudioEndpoint(flow, role, out var device)) || device is null)
        {
            return null; // E_NOTFOUND: no device of that flow
        }

        try
        {
            return HResult.Succeeded(device.GetId(out var id)) ? id : null;
        }
        finally
        {
            ComObjects.Release(device);
        }
    }

    private static string? GetString(IPropertyStore store, PropertyKey key) => WithValue(store, key, v => v.AsString());

    private static int? GetInt(IPropertyStore store, PropertyKey key) => WithValue(store, key, v => v.AsInt());

    private static Guid? GetGuid(IPropertyStore store, PropertyKey key) => WithValue(store, key, v => v.AsGuid());

    private static T? WithValue<T>(IPropertyStore store, PropertyKey key, Func<PropVariant, T?> read)
    {
        var k = key;
        if (!HResult.Succeeded(store.GetValue(ref k, out var value)))
        {
            return default;
        }

        try
        {
            return read(value);
        }
        finally
        {
            Ole32.PropVariantClear(ref value);
        }
    }

    public static string Describe(int hr) => Marshal.GetExceptionForHR(hr)?.Message ?? $"HRESULT 0x{hr:X8}";
}
