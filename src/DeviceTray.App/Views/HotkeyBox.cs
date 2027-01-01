using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DeviceTray.App.Native;
using DeviceTray.Core.Hotkeys;
using DeviceTray.Core.Localization;

namespace DeviceTray.App.Views;

/// <summary>
/// Read-only text box that records a key combination. Shows modifiers live ("Win+Shift+…"), raises
/// <see cref="HotkeyRecorded"/> when a non-modifier key is pressed, Backspace/Delete alone clears, Esc/Tab leave.
/// </summary>
public sealed class HotkeyBox : TextBox
{
    public static readonly DependencyProperty HotkeyTextProperty = DependencyProperty.Register(
        nameof(HotkeyText), typeof(string), typeof(HotkeyBox), new PropertyMetadata(string.Empty, (d, _) => ((HotkeyBox)d).ShowCurrent()));

    private readonly HotkeyRecorder _recorder = new();

    public HotkeyBox()
    {
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        IsUndoEnabled = false;
        ContextMenu = null;
        Cursor = Cursors.Hand;
        GotKeyboardFocus += (_, _) =>
        {
            _recorder.Reset();
            RecordingChanged?.Invoke(this, true);
            Text = Strings.Get("HotkeyBox_Press");
        };
        LostKeyboardFocus += (_, _) =>
        {
            RecordingChanged?.Invoke(this, false);
            ShowCurrent();
        };
    }

    /// <summary>Raised with the formatted hotkey ("Win+Shift+B") or null when cleared.</summary>
    public event EventHandler<string?>? HotkeyRecorded;

    /// <summary>True while focused: the app suspends its own hotkeys so they can be re-recorded.</summary>
    public event EventHandler<bool>? RecordingChanged;

    public string HotkeyText
    {
        get => (string)GetValue(HotkeyTextProperty);
        set => SetValue(HotkeyTextProperty, value);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var key = RealKey(e);
        _recorder.KeyDown(KeyInterop.VirtualKeyFromKey(key), CurrentModifiers());

        if (key == Key.Tab || (key == Key.Escape && CurrentModifiers() == HotkeyModifiers.None))
        {
            base.OnPreviewKeyDown(e); // allow leaving the box
            if (key == Key.Escape)
            {
                MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                e.Handled = true;
            }

            return;
        }

        e.Handled = true;
        var modifiers = CurrentModifiers();
        int vk = KeyInterop.VirtualKeyFromKey(key);
        if ((key is Key.Back or Key.Delete) && modifiers == HotkeyModifiers.None)
        {
            HotkeyRecorded?.Invoke(this, null);
            return;
        }

        if (Hotkey.IsModifierKey(vk) || vk == 0)
        {
            Text = new Hotkey(modifiers, 0).ToString().Replace("0x00", "…", StringComparison.Ordinal);
            return;
        }

        HotkeyRecorded?.Invoke(this, new Hotkey(modifiers, vk).ToString());
        Text = Strings.Get("HotkeyBox_Press");
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        e.Handled = true;
        if (IsKeyboardFocused && _recorder.KeyUp(KeyInterop.VirtualKeyFromKey(RealKey(e)), CurrentModifiers()) is { } taken)
        {
            HotkeyRecorded?.Invoke(this, taken.ToString()); // trying to register it tells the user it is in use
        }

        if (IsKeyboardFocused && CurrentModifiers() == HotkeyModifiers.None)
        {
            Text = Strings.Get("HotkeyBox_Press");
        }
    }

    private static Key RealKey(KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey,
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.DeadCharProcessed => e.DeadCharProcessedKey,
        _ => e.Key,
    };

    private static HotkeyModifiers CurrentModifiers()
    {
        var m = HotkeyModifiers.None;
        var k = Keyboard.Modifiers;
        if (k.HasFlag(ModifierKeys.Control))
        {
            m |= HotkeyModifiers.Control;
        }

        if (k.HasFlag(ModifierKeys.Alt))
        {
            m |= HotkeyModifiers.Alt;
        }

        if (k.HasFlag(ModifierKeys.Shift))
        {
            m |= HotkeyModifiers.Shift;
        }

        if (k.HasFlag(ModifierKeys.Windows) || NativeMethods.IsKeyDown(0x5B) || NativeMethods.IsKeyDown(0x5C))
        {
            m |= HotkeyModifiers.Win;
        }

        return m;
    }

    private void ShowCurrent()
    {
        if (!IsKeyboardFocused)
        {
            Text = HotkeyText;
        }
    }
}
