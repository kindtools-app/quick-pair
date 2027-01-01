using DeviceTray.Core.Localization;
namespace DeviceTray.Core.Hotkeys;

public enum HotkeyAction
{
    OpenFlyout = 1,
    CycleOutput = 2,
    MuteMicrophone = 3,
}

public enum HotkeyRegistrationResult
{
    Registered,

    /// <summary>Another application (or Windows itself) already owns this combination.</summary>
    InUse,

    Failed,
}

/// <summary>Registers system-wide hotkeys (RegisterHotKey on Windows).</summary>
public interface IHotkeyRegistrar
{
    event EventHandler<HotkeyAction>? Pressed;

    HotkeyRegistrationResult Register(HotkeyAction action, Hotkey hotkey);

    void Unregister(HotkeyAction action);
}

/// <summary>Applies the configured hotkeys and reports problems per action.</summary>
public sealed class HotkeyBinder(IHotkeyRegistrar registrar)
{
    private readonly IHotkeyRegistrar _registrar = registrar;

    /// <summary>
    /// Registers each non-empty hotkey. Returns an error message per action that could not be registered.
    /// Duplicate combinations inside the app are reported as conflicts instead of being registered twice.
    /// </summary>
    public IReadOnlyDictionary<HotkeyAction, string> Apply(IReadOnlyDictionary<HotkeyAction, string?> configured)
    {
        var errors = new Dictionary<HotkeyAction, string>();
        var used = new Dictionary<Hotkey, HotkeyAction>();
        foreach (var (action, text) in configured.OrderBy(kv => kv.Key))
        {
            _registrar.Unregister(action);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue; // disabled
            }

            if (!Hotkey.TryParse(text, out var hotkey, out var parseError))
            {
                errors[action] = parseError;
                continue;
            }

            if (used.TryGetValue(hotkey, out var other))
            {
                errors[action] = Strings.Format("Hotkey_UsedFor", hotkey, Describe(other));
                continue;
            }

            switch (_registrar.Register(action, hotkey))
            {
                case HotkeyRegistrationResult.Registered:
                    used[hotkey] = action;
                    break;
                case HotkeyRegistrationResult.InUse:
                    errors[action] = Strings.Format("Hotkey_InUse", hotkey);
                    break;
                default:
                    errors[action] = Strings.Format("Hotkey_RegisterFailed", hotkey);
                    break;
            }
        }

        return errors;
    }

    public static string Describe(HotkeyAction action) => action switch
    {
        HotkeyAction.OpenFlyout => Strings.Get("Action_OpenFlyout"),
        HotkeyAction.CycleOutput => Strings.Get("Action_CycleOutput"),
        HotkeyAction.MuteMicrophone => Strings.Get("Settings_MuteMicrophone"),
        _ => action.ToString(),
    };
}
