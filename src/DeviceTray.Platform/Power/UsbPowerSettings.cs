using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DeviceTray.Core.Services;

namespace DeviceTray.Platform.Power;

/// <summary>
/// "USB selective suspend" in the active power plan. Reading needs no rights (powrprof); turning it off for mains power
/// runs powercfg elevated, so Windows asks for administrator permission (UAC). The battery (DC) value is left alone.
/// </summary>
public sealed partial class UsbPowerSettings : IUsbPowerSettings
{
    private const string SubgroupText = "2a737441-1930-4402-8d77-b2bebba308a3"; // USB settings
    private const string SettingText = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226"; // USB selective suspend setting
    private const int ErrorCancelled = 1223; // the user said "No" to UAC

    private static readonly Guid Subgroup = new(SubgroupText);
    private static readonly Guid Setting = new(SettingText);

    public event EventHandler<string>? Info;

    public bool? IsSelectiveSuspendOnAc
    {
        get
        {
            try
            {
                if (PowerGetActiveScheme(IntPtr.Zero, out var schemePtr) != 0)
                {
                    return null;
                }

                try
                {
                    var scheme = Marshal.PtrToStructure<Guid>(schemePtr);
                    var subgroup = Subgroup;
                    var setting = Setting;
                    return PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out uint value) == 0 ? value != 0 : null;
                }
                finally
                {
                    LocalFree(schemePtr);
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return null;
            }
        }
    }

    public async Task<UsbPowerResult> DisableSelectiveSuspendOnAcAsync()
    {
        var start = new ProcessStartInfo("cmd.exe",
            $"/c powercfg /setacvalueindex SCHEME_CURRENT {SubgroupText} {SettingText} 0 && powercfg /setactive SCHEME_CURRENT")
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                Info?.Invoke(this, "USB selective suspend: powercfg did not start");
                return UsbPowerResult.Failed;
            }

            await process.WaitForExitAsync().ConfigureAwait(false);
            bool off = IsSelectiveSuspendOnAc == false;
            Info?.Invoke(this, $"USB selective suspend on mains power: powercfg exited with {process.ExitCode}, now {(off ? "off" : "still on")}");
            return off ? UsbPowerResult.Done : UsbPowerResult.Failed;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            Info?.Invoke(this, "USB selective suspend: administrator permission declined, nothing changed");
            return UsbPowerResult.Cancelled;
        }
        catch (Win32Exception ex)
        {
            Info?.Invoke(this, $"USB selective suspend: could not run powercfg ({ex.NativeErrorCode}: {ex.Message})");
            return UsbPowerResult.Failed;
        }
    }

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerReadACValueIndex(
        IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint acValueIndex);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr memory);
}
