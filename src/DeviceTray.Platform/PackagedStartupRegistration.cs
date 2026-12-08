using DeviceTray.Core.Localization;
using DeviceTray.Core.Services;
using Windows.ApplicationModel;

namespace DeviceTray.Platform;

/// <summary>
/// "Start with Windows" for the Store (MSIX) build. Packaged apps can't use the Run key; they declare a
/// <c>windows.startupTask</c> extension in the manifest (TaskId <see cref="TaskId"/>) and switch it with
/// <see cref="StartupTask"/>. The user can also turn it off in Task Manager → Startup apps; then only the user can
/// turn it back on there.
/// </summary>
public sealed class PackagedStartupRegistration : IStartupRegistration
{
    public const string TaskId = "DeviceTrayStartup";

    public bool IsEnabled
    {
        get
        {
            var state = GetTask()?.State;
            return state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
        }
    }

    public void SetEnabled(bool enabled)
    {
        var task = GetTask() ?? throw new InvalidOperationException(Strings.Get("Startup_TaskMissing"));
        if (!enabled)
        {
            if (task.State == StartupTaskState.EnabledByPolicy)
            {
                throw new InvalidOperationException(Strings.Get("Startup_ByPolicy"));
            }

            task.Disable();
            return;
        }

        switch (task.State)
        {
            case StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy:
                return;
            case StartupTaskState.DisabledByUser:
                throw new InvalidOperationException(Strings.Get("Startup_DisabledByUser"));
            case StartupTaskState.DisabledByPolicy:
                throw new InvalidOperationException(Strings.Get("Startup_ByPolicy"));
        }

        var state = task.RequestEnableAsync().AsTask().GetAwaiter().GetResult();
        if (state is not (StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy))
        {
            throw new InvalidOperationException(Strings.Get("Startup_DisabledByUser"));
        }
    }

    private static StartupTask? GetTask()
    {
        try
        {
            return StartupTask.GetAsync(TaskId).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null; // not packaged, or the manifest lacks the startup task
        }
    }
}
