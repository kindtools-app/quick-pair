using DeviceTray.Core.Localization;
using DeviceTray.Core.Models;
using DeviceTray.Platform.Interop;

namespace DeviceTray.Platform.Audio;

/// <summary>
/// Connects / disconnects Bluetooth audio devices the way the Windows Sound panel's "Connect" does: by sending
/// KSPROPERTY_ONESHOT_RECONNECT / _DISCONNECT (KSPROPSETID_BtAudio) to the kernel-streaming filter behind each of the
/// device's audio endpoints (A2DP "Stereo" and HFP "Hands-Free" have separate filters).
/// <para>
/// Path: endpoint (matched by ContainerId) -> IDeviceTopology -> connector 0 -> device id of the connected KS filter
/// -> IMMDevice for that filter -> IKsControl -> KsProperty(GET).
/// </para>
/// Works while the device is disconnected because the endpoints stay registered in the "unplugged" state.
/// </summary>
public sealed class BluetoothAudioConnector
{
    private const uint EndpointStates = DeviceState.Active | DeviceState.Unplugged;

    /// <summary>ContainerIds that own at least one audio endpoint (connected or not).</summary>
    public IReadOnlySet<Guid> GetAudioContainerIds() => Mta.Run(() =>
    {
        var set = new HashSet<Guid>();
        WithEnumerator(enumerator =>
        {
            foreach (var p in EndpointReader.Enumerate(enumerator, EDataFlow.All, EndpointStates))
            {
                if (p.ContainerId is { } id)
                {
                    set.Add(id);
                }
            }
        });
        return set;
    });

    public ConnectResult Connect(Guid containerId) => Send(containerId, KsConstants.KSPROPERTY_ONESHOT_RECONNECT);

    public ConnectResult Disconnect(Guid containerId) => Send(containerId, KsConstants.KSPROPERTY_ONESHOT_DISCONNECT);

    /// <summary>Device ids of the KS filters behind the container's endpoints (diagnostics).</summary>
    public IReadOnlyList<string> GetKsFilterIds(Guid containerId) => Mta.Run(() =>
    {
        var ids = new List<string>();
        WithEnumerator(enumerator => ids.AddRange(FindFilterIds(enumerator, containerId)));
        return (IReadOnlyList<string>)ids;
    });

    private ConnectResult Send(Guid containerId, uint propertyId) => Mta.Run(() =>
    {
        ConnectResult result = ConnectResult.FailNoAudioConnection(Strings.Get("Audio_NoBluetoothAudio"));
        WithEnumerator(enumerator =>
        {
            var filters = FindFilterIds(enumerator, containerId);
            if (filters.Count == 0)
            {
                return;
            }

            int lastError = 0;
            int succeeded = 0;
            foreach (var filterId in filters)
            {
                int hr = SendToFilter(enumerator, filterId, propertyId);
                if (HResult.Succeeded(hr))
                {
                    succeeded++;
                }
                else
                {
                    lastError = hr;
                }
            }

            result = succeeded > 0
                ? ConnectResult.Ok
                : ConnectResult.Fail(Strings.Format("Audio_Refused", EndpointReader.Describe(lastError)));
        });
        return result;
    });

    private static List<string> FindFilterIds(IMMDeviceEnumerator enumerator, Guid containerId)
    {
        var filters = new List<string>();
        foreach (var endpoint in EndpointReader.Enumerate(enumerator, EDataFlow.All, EndpointStates))
        {
            if (endpoint.ContainerId != containerId)
            {
                continue;
            }

            if (GetConnectedFilterId(enumerator, endpoint.Id) is { } filterId
                && !filters.Contains(filterId, StringComparer.OrdinalIgnoreCase))
            {
                filters.Add(filterId);
            }
        }

        return filters;
    }

    private static string? GetConnectedFilterId(IMMDeviceEnumerator enumerator, string endpointId)
    {
        if (!HResult.Succeeded(enumerator.GetDevice(endpointId, out var endpoint)) || endpoint is null)
        {
            return null;
        }

        object? topologyObject = null;
        IConnector? connector = null;
        try
        {
            var iid = AudioIids.IDeviceTopology;
            if (!HResult.Succeeded(endpoint.Activate(ref iid, ClsCtx.All, IntPtr.Zero, out topologyObject))
                || topologyObject is not IDeviceTopology topology)
            {
                return null;
            }

            if (!HResult.Succeeded(topology.GetConnector(0, out connector)) || connector is null)
            {
                return null;
            }

            return HResult.Succeeded(connector.GetDeviceIdConnectedTo(out var filterId)) ? filterId : null;
        }
        finally
        {
            ComObjects.Release(connector);
            ComObjects.Release(topologyObject);
            ComObjects.Release(endpoint);
        }
    }

    private static int SendToFilter(IMMDeviceEnumerator enumerator, string filterId, uint propertyId)
    {
        int hr = enumerator.GetDevice(filterId, out var filterDevice);
        if (!HResult.Succeeded(hr) || filterDevice is null)
        {
            return hr;
        }

        object? controlObject = null;
        try
        {
            var iid = AudioIids.IKsControl;
            hr = filterDevice.Activate(ref iid, ClsCtx.All, IntPtr.Zero, out controlObject);
            if (!HResult.Succeeded(hr) || controlObject is not IKsControl control)
            {
                return HResult.Succeeded(hr) ? HResult.E_NOTFOUND : hr;
            }

            var property = new KsProperty(KsConstants.KSPROPSETID_BtAudio, propertyId, KsConstants.KSPROPERTY_TYPE_GET);
            return control.KsProperty(ref property, (uint)System.Runtime.InteropServices.Marshal.SizeOf<KsProperty>(), IntPtr.Zero, 0, out _);
        }
        finally
        {
            ComObjects.Release(controlObject);
            ComObjects.Release(filterDevice);
        }
    }

    private static void WithEnumerator(Action<IMMDeviceEnumerator> action)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCoClass();
        try
        {
            action(enumerator);
        }
        finally
        {
            ComObjects.Release(enumerator);
        }
    }
}
