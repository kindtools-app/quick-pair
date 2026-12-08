using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;
using DeviceTray.App.Native;
using DeviceTray.Core.Hotkeys;
using DeviceTray.Core.Services;

namespace DeviceTray.App.Services;

/// <summary>
/// Tiny append-only log, devicetray.log (rotated at 1 MB): in the portable Data folder or %LOCALAPPDATA%\DeviceTray,
/// see <see cref="DeviceTray.Core.Settings.DataLocation"/>.
/// </summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static string FilePath { get; private set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeviceTray", "devicetray.log");

    /// <summary>Call once at start-up, before the first message.</summary>
    public static void SetDirectory(string directory) => FilePath = Path.Combine(directory, "devicetray.log");

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex is null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 1_000_000)
                {
                    File.Move(FilePath, FilePath + ".old", overwrite: true);
                }

                File.AppendAllText(
                    FilePath,
                    $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} {level} {message}{Environment.NewLine}",
                    Encoding.UTF8);
            }
        }
        catch (IOException)
        {
            // Logging must never take the app down.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Opens web pages and folders with the user's default handler.</summary>
internal static class Shell
{
    public static void Open(string target)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error("Opening " + target, ex);
        }
    }
}

internal sealed class WpfDispatcher(Dispatcher dispatcher) : IUiDispatcher
{
    public bool CheckAccess() => dispatcher.CheckAccess();

    public void Post(Action action)
    {
        if (dispatcher.HasShutdownStarted)
        {
            return;
        }

        dispatcher.BeginInvoke(DispatcherPriority.Normal, action);
    }
}

/// <summary>RegisterHotKey on a message-only window. Must be created on the UI thread.</summary>
internal sealed class HotkeyRegistrar : IHotkeyRegistrar, IDisposable
{
    private readonly HwndSource _source;

    /// <summary>What the app wants registered (kept while suspended).</summary>
    private readonly Dictionary<HotkeyAction, Hotkey> _desired = [];

    /// <summary>What is registered with Windows right now.</summary>
    private readonly HashSet<HotkeyAction> _active = [];
    private bool _suspended;

    public HotkeyRegistrar()
    {
        var parameters = new HwndSourceParameters("DeviceTrayHotkeys")
        {
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE
            WindowStyle = 0,
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    public event EventHandler<HotkeyAction>? Pressed;

    public HotkeyRegistrationResult Register(HotkeyAction action, Hotkey hotkey)
    {
        Unregister(action);

        // Always really register: that is how conflicts with other apps are detected, even while suspended.
        var result = RegisterWithWindows(action, hotkey);
        if (result == HotkeyRegistrationResult.Registered)
        {
            _desired[action] = hotkey;
            if (_suspended)
            {
                UnregisterFromWindows(action);
            }
        }

        return result;
    }

    public void Unregister(HotkeyAction action)
    {
        _desired.Remove(action);
        UnregisterFromWindows(action);
    }

    /// <summary>
    /// While the user records a new hotkey our own registrations must be released: RegisterHotKey swallows the
    /// keystrokes system-wide, so the recording box would never see an already-assigned combination.
    /// </summary>
    public void Suspend(bool suspended)
    {
        if (_suspended == suspended)
        {
            return;
        }

        _suspended = suspended;
        foreach (var (action, hotkey) in _desired.ToList())
        {
            if (suspended)
            {
                UnregisterFromWindows(action);
            }
            else if (RegisterWithWindows(action, hotkey) != HotkeyRegistrationResult.Registered)
            {
                _desired.Remove(action); // grabbed by another app meanwhile
            }
        }
    }

    public void Dispose()
    {
        foreach (var action in _active.ToList())
        {
            UnregisterFromWindows(action);
        }

        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            handled = true;
            if (!_suspended && Enum.IsDefined(typeof(HotkeyAction), wParam.ToInt32()))
            {
                Pressed?.Invoke(this, (HotkeyAction)wParam.ToInt32());
            }
        }

        return IntPtr.Zero;
    }

    private HotkeyRegistrationResult RegisterWithWindows(HotkeyAction action, Hotkey hotkey)
    {
        if (NativeMethods.RegisterHotKey(_source.Handle, (int)action, (uint)hotkey.Modifiers | NativeMethods.MOD_NOREPEAT, (uint)hotkey.VirtualKey))
        {
            _active.Add(action);
            return HotkeyRegistrationResult.Registered;
        }

        int error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
        Log.Info($"RegisterHotKey({hotkey}) failed with {error}");
        return error == NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED ? HotkeyRegistrationResult.InUse : HotkeyRegistrationResult.Failed;
    }

    private void UnregisterFromWindows(HotkeyAction action)
    {
        if (_active.Remove(action))
        {
            NativeMethods.UnregisterHotKey(_source.Handle, (int)action);
        }
    }
}

/// <summary>
/// One instance per user session. A second launch signals the first one (which opens the flyout) and exits.
/// Names are per-session ("Local\") so fast user switching / RDP users each get their own instance.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string Id = "DeviceTray-6F1C2A7E-3B9D-4C55-9E0A-8D7B21F4C3A1";
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _signal;
    private readonly bool _owned;
    private RegisteredWaitHandle? _wait;

    /// <param name="suffix">Keeps a <c>--demo</c> instance apart from the normal one.</param>
    public SingleInstance(string suffix)
    {
        _mutex = new Mutex(initiallyOwned: true, $@"Local\{Id}{suffix}.Mutex", out _owned);
        _signal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{Id}{suffix}.Show");
    }

    public bool IsFirstInstance => _owned;

    /// <summary>Called in the first instance whenever another launch happens (on a pool thread).</summary>
    public void ListenForActivation(Action onActivate)
    {
        _wait = ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) => onActivate(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Second instance: let the first one take focus, then wake it.</summary>
    public void SignalFirstInstance()
    {
        NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
        _signal.Set();
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        if (_owned)
        {
            _mutex.ReleaseMutex();
        }

        _mutex.Dispose();
        _signal.Dispose();
    }
}
