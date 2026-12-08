using DeviceTray.Core.Services;
using Microsoft.Win32;

namespace DeviceTray.Platform;

/// <summary>"Start with Windows" via HKCU\Software\Microsoft\Windows\CurrentVersion\Run (per-user, no admin).</summary>
public sealed class StartupRegistration : IStartupRegistration
{
    public const string DefaultRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string BackgroundArgument = "--background";

    private readonly string _runKeyPath;
    private readonly string _valueName;
    private readonly string _executablePath;

    public StartupRegistration(string executablePath, string valueName = "DeviceTray", string runKeyPath = DefaultRunKey)
    {
        _executablePath = executablePath;
        _valueName = valueName;
        _runKeyPath = runKeyPath;
    }

    /// <summary>Command line stored in the registry: quoted path (spaces / unicode safe) plus the background flag.</summary>
    public string Command => $"\"{_executablePath}\" {BackgroundArgument}";

    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath);
            return key?.GetValue(_valueName) is string value && value.Length > 0;
        }
    }

    /// <summary>True when registered but pointing at another exe (e.g. the app was moved). Fixed by <see cref="Repair"/>.</summary>
    public bool IsStale
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath);
            return key?.GetValue(_valueName) is string value && !string.Equals(value, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_runKeyPath, writable: true);
        if (enabled)
        {
            key.SetValue(_valueName, Command, RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(_valueName, throwOnMissingValue: false);
        }
    }

    /// <summary>Re-points an existing registration to the current exe.</summary>
    public void Repair()
    {
        if (IsStale)
        {
            SetEnabled(true);
        }
    }
}
