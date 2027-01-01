using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using DeviceTray.App.Native;
using DeviceTray.Core.ViewModels;
using Forms = System.Windows.Forms;

namespace DeviceTray.App.Services;

/// <summary>
/// Notification-area icon. The Quick Pair mark is rendered at the taskbar's DPI in white or black to match the taskbar theme,
/// with an accent dot while any Bluetooth device is connected and a red one while the microphone is muted. WinForms re-adds the icon after Explorer restarts.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private Icon? _icon;
    private IntPtr _iconHandle;
    private bool _lightTaskbar;
    private bool _connected;
    private bool _microphoneMuted;
    private Action? _balloonAction;

    public TrayIcon()
    {
        _notifyIcon = new Forms.NotifyIcon { Text = "Quick Pair" };
        _notifyIcon.MouseUp += OnMouseUp;
        _notifyIcon.BalloonTipClicked += (_, _) => TakeBalloonAction()?.Invoke();
        _notifyIcon.BalloonTipClosed += (_, _) => TakeBalloonAction();
        _lightTaskbar = ThemeManager.IsTaskbarLight;
        Render();
    }

    /// <summary>Left click (or keyboard activation). Argument: cursor position in physical pixels.</summary>
    public event EventHandler<System.Drawing.Point>? LeftClick;

    public event EventHandler<System.Drawing.Point>? RightClick;

    public void Show() => _notifyIcon.Visible = true;

    public void SetTooltip(string text)
    {
        // Shell limit is 128 chars including the terminator.
        _notifyIcon.Text = text.Length > 127 ? text[..127] : text;
    }

    public void SetState(bool lightTaskbar, bool anyConnected, bool microphoneMuted)
    {
        if (lightTaskbar == _lightTaskbar && anyConnected == _connected && microphoneMuted == _microphoneMuted)
        {
            return;
        }

        _lightTaskbar = lightTaskbar;
        _connected = anyConnected;
        _microphoneMuted = microphoneMuted;
        Render();
    }

    public void Rerender() => Render();

    /// <param name="onClick">Runs when the user clicks the notification (not when it times out or is closed).</param>
    public void ShowBalloon(string title, string text, Action? onClick = null)
    {
        _balloonAction = onClick;
        // Windows cuts notification text at 255 characters (some translations get close).
        _notifyIcon.ShowBalloonTip(5000, title, text.Length > 255 ? text[..254] + "…" : text, Forms.ToolTipIcon.None);
    }

    private Action? TakeBalloonAction()
    {
        var action = _balloonAction;
        _balloonAction = null;
        return action;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        ReleaseIcon();
    }

    private void OnMouseUp(object? sender, Forms.MouseEventArgs e)
    {
        NativeMethods.GetCursorPos(out var p);
        var point = new System.Drawing.Point(p.X, p.Y);
        if (e.Button == Forms.MouseButtons.Left)
        {
            LeftClick?.Invoke(this, point);
        }
        else if (e.Button == Forms.MouseButtons.Right)
        {
            RightClick?.Invoke(this, point);
        }
    }

    private void Render()
    {
        // Small icon size for the primary monitor's DPI (taskbar lives there in the common case).
        var (_, _, dpi) = NativeMethods.GetMonitorFromPoint(0, 0);
        int size = Math.Max(16, (int)Math.Round(16 * dpi / 96.0));
        var color = _lightTaskbar ? Color.FromArgb(0x1A, 0x1A, 0x1A) : Color.White;
        Color? dot = _microphoneMuted ? (_lightTaskbar ? Color.FromArgb(0xC4, 0x2B, 0x1C) : Color.FromArgb(0xFF, 0x5F, 0x5F))
            : _connected ? (_lightTaskbar ? Color.FromArgb(0x00, 0x5F, 0xB8) : Color.FromArgb(0x60, 0xCD, 0xFF)) : null;
        using var bitmap = QuickPairGlyph.Render(size, color, dot);

        // Swap first, then free the old HICON (the shell may still be drawing it).
        var oldIcon = _icon;
        var oldHandle = _iconHandle;
        _iconHandle = bitmap.GetHicon();
        _icon = Icon.FromHandle(_iconHandle);
        _notifyIcon.Icon = _icon;
        oldIcon?.Dispose();
        if (oldHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(oldHandle);
        }
    }

    private void ReleaseIcon()
    {
        _icon?.Dispose();
        _icon = null;
        if (_iconHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_iconHandle);
            _iconHandle = IntPtr.Zero;
        }
    }
}
