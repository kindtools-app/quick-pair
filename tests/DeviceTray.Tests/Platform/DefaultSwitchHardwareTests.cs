using DeviceTray.Core.Models;
using DeviceTray.Platform.Audio;
using DeviceTray.Platform.Interop;
using Xunit.Abstractions;

namespace DeviceTray.Tests.Platform;

/// <summary>
/// Changes the real default playback device and restores it (every role, as it was). Opt-in only:
/// set DEVICETRAY_ALLOW_DEFAULT_SWITCH=1. Skipped silently otherwise.
/// </summary>
[Trait("Category", "Hardware")]
public sealed class DefaultSwitchHardwareTests(ITestOutputHelper output)
{
    private static readonly ERole[] Roles = [ERole.Console, ERole.Multimedia, ERole.Communications];

    [Fact]
    public async Task SetDefault_switches_all_roles_and_original_defaults_are_restored()
    {
        if (Environment.GetEnvironmentVariable("DEVICETRAY_ALLOW_DEFAULT_SWITCH") != "1")
        {
            output.WriteLine("Skipped: set DEVICETRAY_ALLOW_DEFAULT_SWITCH=1 to run.");
            return;
        }

        var original = ReadDefaults();
        foreach (var (role, id) in original)
        {
            output.WriteLine($"Original {role}: {id}");
        }

        using var service = new CoreAudioService();
        service.Start();
        var outputs = service.Endpoints.Where(e => e.Flow == AudioFlow.Render).ToList();
        var target = outputs.FirstOrDefault(e => !e.IsDefault);
        if (target is null)
        {
            output.WriteLine("Only one playback device: nothing to switch to.");
            return;
        }

        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.EndpointsChanged += (_, list) =>
        {
            if (list.Any(e => e.Id == target.Id && e.IsDefault && e.IsDefaultCommunications))
            {
                changed.TrySetResult();
            }
        };

        try
        {
            output.WriteLine($"Switching to: {target.FullName}");
            service.SetDefault(target.Id);

            var after = ReadDefaults();
            Assert.All(Roles, role => Assert.Equal(target.Id, after[role]));

            var notified = await Task.WhenAny(changed.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Same(changed.Task, notified); // the notification client saw it and the snapshot reflects it
            output.WriteLine("Windows reports the new default for console, multimedia and communications; snapshot updated.");
        }
        finally
        {
            Restore(original);
            var restored = ReadDefaults();
            foreach (var role in Roles)
            {
                output.WriteLine($"Restored {role}: {restored[role]}");
                Assert.Equal(original[role], restored[role]);
            }
        }
    }

    private static Dictionary<ERole, string?> ReadDefaults() => Mta.Run(() =>
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCoClass();
        try
        {
            return Roles.ToDictionary(r => r, r => EndpointReader.GetDefaultId(enumerator, EDataFlow.Render, r));
        }
        finally
        {
            ComObjects.Release(enumerator);
        }
    });

    private static void Restore(Dictionary<ERole, string?> original) => Mta.Run(() =>
    {
        var policy = (IPolicyConfig)new PolicyConfigClientCoClass();
        try
        {
            foreach (var (role, id) in original)
            {
                if (id is not null)
                {
                    Assert.Equal(0, policy.SetDefaultEndpoint(id, role));
                }
            }
        }
        finally
        {
            ComObjects.Release(policy);
        }
    });
}
