using DeviceTray.Core.Models;
using DeviceTray.Platform.Audio;
using DeviceTray.Platform.Bluetooth;
using Xunit.Abstractions;

namespace DeviceTray.Tests.Platform;

/// <summary>
/// Read-only checks against the real machine: they exercise every COM vtable used for reading (MMDevice, property store,
/// endpoint volume, device topology) and the WinRT watchers. They never change defaults, volume, connections or the
/// radio, and pass on machines without audio or Bluetooth hardware.
/// </summary>
[Trait("Category", "Hardware")]
public sealed class HardwareSmokeTests(ITestOutputHelper output)
{
    [Fact]
    public void CoreAudio_enumerates_endpoints_with_one_default_per_flow()
    {
        using var service = new CoreAudioService();
        string? error = null;
        service.Error += (_, e) => error = e;
        service.Start();

        var endpoints = service.Endpoints;
        foreach (var e in endpoints)
        {
            output.WriteLine($"{e.Flow,-7} {(e.IsDefault ? "*" : " ")}{(e.IsDefaultCommunications ? "c" : " ")} {e.FullName} vol={e.Volume:0.00} mute={e.IsMuted} kind={e.Kind} container={e.ContainerId}");
        }

        Assert.Null(error);
        foreach (var flow in new[] { AudioFlow.Render, AudioFlow.Capture })
        {
            var ofFlow = endpoints.Where(e => e.Flow == flow).ToList();
            if (ofFlow.Count > 0)
            {
                Assert.Single(ofFlow, e => e.IsDefault);
            }
        }

        Assert.All(endpoints, e => Assert.InRange(e.Volume, 0f, 1f));
        Assert.All(endpoints, e => Assert.False(string.IsNullOrWhiteSpace(e.Name)));
    }

    [Fact]
    public void KsConnector_finds_filters_for_bluetooth_audio_containers_without_sending_anything()
    {
        var connector = new BluetoothAudioConnector();
        var containers = connector.GetAudioContainerIds();
        output.WriteLine($"{containers.Count} audio containers");
        foreach (var container in containers)
        {
            var filters = connector.GetKsFilterIds(container);
            output.WriteLine($"{container}: {string.Join(" | ", filters)}");
        }
    }

    [Fact]
    public async Task Bluetooth_watchers_report_paired_devices()
    {
        using var service = new WinRtBluetoothService();
        var tcs = new TaskCompletionSource<IReadOnlyList<BluetoothDeviceInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var radio = new TaskCompletionSource<RadioState>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.DevicesChanged += (_, list) => tcs.TrySetResult(list);
        service.RadioStateChanged += (_, s) => radio.TrySetResult(s);
        service.Error += (_, e) => output.WriteLine("error: " + e);
        service.Start();

        var finished = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        if (finished == tcs.Task)
        {
            foreach (var d in await tcs.Task)
            {
                output.WriteLine($"{d.Name} [{d.Kind}, {d.Transport}] connected={d.IsConnected} audio={d.HasAudio} canConnect={d.CanConnect} battery={d.BatteryPercent} container={d.ContainerId}");
            }
        }
        else
        {
            output.WriteLine("No paired devices reported within 10 s.");
        }

        await Task.WhenAny(radio.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        output.WriteLine("Radio: " + service.RadioState);

        // The container-scoped AQS battery query must be accepted by Windows (a malformed AQS throws).
        if (finished == tcs.Task)
        {
            foreach (var d in (await tcs.Task).Where(d => d.ContainerId is not null))
            {
                var level = await service.ReadBatteryAsync(d.ContainerId!.Value);
                output.WriteLine($"Battery property for {d.Name}: {level?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}");
                Assert.True(level is null or (>= 0 and <= 100));
            }
        }
    }
}
