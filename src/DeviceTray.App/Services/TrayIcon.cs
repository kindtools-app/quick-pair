using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using DeviceTray.App.Native;
using DeviceTray.Core.ViewModels;
using Forms = System.Windows.Forms;

namespace DeviceTray.App.Services;

/// <summary>
/// Notification-area icon. The glyph is rendered at the taskbar's DPI in white or black to match the taskbar theme,
/// with an accent dot while any Bluetooth device is connected. WinForms re-adds the icon after Explorer restarts.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private Icon? _icon;
    private IntPtr _iconHandle;
    private bool _lightTaskbar;
    private bool _connected;
    private Action? _balloonAction;

    public TrayIcon()
    {
        _notifyIcon = new Forms.NotifyIcon { Text = "Device Tray" };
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

    public void SetState(bool lightTaskbar, bool anyConnected)
    {
        if (lightTaskbar == _lightTaskbar && anyConnected == _connected)
        {
            return;
        }

        _lightTaskbar = lightTaskbar;
        _connected = anyConnected;
        Render();
    }

    public void Rerender() => Render();

    /// <param name="onClick">Runs when the user clicks the notification (not when it times out or is closed).</param>
    public void ShowBalloon(string title, string text, Action? onClick = null)
    {
        _balloonAction = onClick;
        _notifyIcon.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.None);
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
        using var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var color = _lightTaskbar ? Color.FromArgb(0x1A, 0x1A, 0x1A) : Color.White;
            using var font = CreateIconFont(size * 0.78f);
            using var brush = new SolidBrush(color);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(DeviceGlyphs.Bluetooth, font, brush, new RectangleF(0, 0, size, size), format);
            if (_connected)
            {
                float dot = size * 0.34f;
                using var accent = new SolidBrush(_lightTaskbar ? Color.FromArgb(0x00, 0x5F, 0xB8) : Color.FromArgb(0x60, 0xCD, 0xFF));
                g.FillEllipse(accent, size - dot, size - dot, dot, dot);
            }
        }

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

    private static Font CreateIconFont(float pixelSize)
    {
        foreach (var family in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
        {
            var font = new Font(family, pixelSize, FontStyle.Regular, GraphicsUnit.Pixel);
            if (string.Equals(font.Name, family, StringComparison.OrdinalIgnoreCase))
            {
                return font;
            }

            font.Dispose();
        }

        return new Font(SystemFonts.IconTitleFont!.FontFamily, pixelSize, GraphicsUnit.Pixel);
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
