using DeviceTray.Core.Models;

namespace DeviceTray.Core.ViewModels;

/// <summary>Icon glyphs from "Segoe Fluent Icons" (Windows 11) / "Segoe MDL2 Assets" (Windows 10); same code points in both.</summary>
public static class DeviceGlyphs
{
    public const string Bluetooth = "";
    public const string Settings = "";
    public const string Star = "";
    public const string StarFilled = "";
    public const string Check = "";
    public const string Volume = "";
    public const string Mute = "";
    public const string MicOff = "";
    public const string Rename = "";
    public const string Hide = "";
    public const string Show = "";
    public const string Phone = "";

    public static string For(DeviceKind kind) => kind switch
    {
        DeviceKind.Headphones => "",
        DeviceKind.Headset => "",
        DeviceKind.Speaker => "",
        DeviceKind.Microphone => "",
        DeviceKind.Mouse => "",
        DeviceKind.Keyboard => "",
        DeviceKind.Gamepad => "",
        DeviceKind.Pen => "",
        DeviceKind.Phone => "",
        DeviceKind.Computer => "",
        DeviceKind.Watch => "",
        DeviceKind.Car => "",
        DeviceKind.Display => "",
        _ => Bluetooth,
    };

    /// <summary>Battery glyph for a percentage: Battery0..Battery9 are U+E850..U+E859, Battery10 (full) is U+E83F.</summary>
    public static string Battery(int percent)
    {
        int level = (int)Math.Round(Math.Clamp(percent, 0, 100) / 10.0, MidpointRounding.AwayFromZero);
        return level >= 10 ? "" : ((char)(0xE850 + level)).ToString();
    }
}
