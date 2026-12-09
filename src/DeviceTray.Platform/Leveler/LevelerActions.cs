using System.Diagnostics;
using System.Runtime.InteropServices;
using DeviceTray.Core.Services;
using DeviceTray.Core.Settings;
using Kindtools.Common;
using Kindtools.Common.Interop;
using Kindtools.Common.Windows;
using Microsoft.Win32;

namespace DeviceTray.Platform.Leveler;

/// <summary>Starts or shows Kindtools Volume Leveler for the flyout's "Apps" section.</summary>
public sealed partial class LevelerActions(SettingsManager settings, LevelerLink link, Action<string> log) : ILevelerActions
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "VolumeLeveler";

    public bool CanStart => Target() is not null;

    public bool Start()
    {
        var target = Target();
        if (target is null) return false;
        AllowSetForegroundWindow(AsfwAny); // the Leveler may bring its window to the front
        if (LevelerLaunch.IsPackageTarget(target)) return Shell.Open(target);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(target)!,
            });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            log($"Starting Volume Leveler failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> ShowAsync()
    {
        AllowSetForegroundWindow(AsfwAny);
        return await link.TrySendAsync(LevelerPipe.ShowWindow).ConfigureAwait(true) || Start();
    }

    public void OpenDownloadPage() => Shell.Open(KindtoolsLinks.Releases("volume-leveler"));

    /// <summary>Called with the exe path of a Leveler that passed the pipe check; remembers how to start it.</summary>
    public void Remember(string serverPath)
    {
        var target = LevelerLaunch.FromServerPath(serverPath);
        if (target is not null && !string.Equals(target, settings.Current.LevelerLaunchTarget, StringComparison.OrdinalIgnoreCase))
            settings.Update(s => s.LevelerLaunchTarget = target);
    }

    private string? Target()
    {
        var remembered = settings.Current.LevelerLaunchTarget;
        if (LevelerLaunch.IsValid(remembered) && (LevelerLaunch.IsPackageTarget(remembered!) || File.Exists(remembered))) return remembered;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            var fromRun = LevelerLaunch.FromRunValue(key?.GetValue(RunValueName) as string);
            return fromRun is not null && File.Exists(fromRun) ? fromRun : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private const int AsfwAny = -1;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
