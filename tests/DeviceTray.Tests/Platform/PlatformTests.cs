using Kindtools.Common.Windows.Startup;
using System.Reflection;
using System.Runtime.InteropServices;
using DeviceTray.Core.Models;
using DeviceTray.Platform;
using DeviceTray.Platform.Bluetooth;
using DeviceTray.Platform.Interop;
using Microsoft.Win32;

namespace DeviceTray.Tests.Platform;

/// <summary>Guards the COM contracts: a wrong IID, struct size or vtable slot fails silently or corrupts memory at runtime.</summary>
public sealed class InteropContractTests
{
    [Theory]
    [InlineData(typeof(IMMDeviceEnumerator), "A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InlineData(typeof(IMMDevice), "D666063F-1587-4E43-81F1-B948E807363F")]
    [InlineData(typeof(IMMDeviceCollection), "0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InlineData(typeof(IMMNotificationClient), "7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
    [InlineData(typeof(IPropertyStore), "886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InlineData(typeof(IAudioEndpointVolume), "5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InlineData(typeof(IAudioEndpointVolumeCallback), "657804FA-D6AD-4496-8A60-352752AF4F89")]
    [InlineData(typeof(IDeviceTopology), "2A07407E-6497-4A18-9787-32F79BD0D98F")]
    [InlineData(typeof(IConnector), "9C2C4058-23F5-41DE-877A-DF3AF236A09E")]
    [InlineData(typeof(IKsControl), "28F54685-06FD-11D2-B27A-00A0C9223196")]
    [InlineData(typeof(IPolicyConfig), "F8679F50-850A-41CF-9C72-430F290290C8")]
    [InlineData(typeof(PolicyConfigClientCoClass), "870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    [InlineData(typeof(MMDeviceEnumeratorCoClass), "BCDE0395-E52F-467C-8E3D-C4579291692E")]
    public void Guids_match_the_windows_sdk(Type type, string guid)
    {
        Assert.Equal(new Guid(guid), type.GUID);
    }

    [Theory]
    [InlineData(typeof(IPolicyConfig), "SetDefaultEndpoint", 10)]
    [InlineData(typeof(IPolicyConfig), "SetEndpointVisibility", 11)]
    [InlineData(typeof(IKsControl), "KsProperty", 0)]
    [InlineData(typeof(IConnector), "GetDeviceIdConnectedTo", 7)]
    [InlineData(typeof(IDeviceTopology), "GetConnector", 1)]
    [InlineData(typeof(IAudioEndpointVolume), "SetMasterVolumeLevelScalar", 4)]
    [InlineData(typeof(IAudioEndpointVolume), "SetMute", 11)]
    [InlineData(typeof(IAudioEndpointVolume), "GetVolumeRange", 17)]
    [InlineData(typeof(IMMDeviceEnumerator), "RegisterEndpointNotificationCallback", 3)]
    [InlineData(typeof(IMMDevice), "GetId", 2)]
    public void Vtable_slots_are_in_sdk_order(Type type, string method, int slot)
    {
        // For [ComImport] interfaces the vtable follows declaration (metadata) order, after IUnknown.
        var ordered = type.GetMethods().OrderBy(m => m.MetadataToken).Select(m => m.Name).ToList();
        Assert.Equal(slot, ordered.IndexOf(method));
    }

    [Fact]
    public void Struct_layouts_match_native_sizes()
    {
        Assert.Equal(IntPtr.Size == 8 ? 24 : 16, Marshal.SizeOf<PropVariant>());
        Assert.Equal(24, Marshal.SizeOf<KsProperty>());
        Assert.Equal(20, Marshal.SizeOf<PropertyKey>());
        Assert.Equal(28, Marshal.SizeOf<AudioVolumeNotificationData>());
    }

    [Fact]
    public void Bluetooth_audio_property_set_is_correct()
    {
        Assert.Equal(new Guid("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D"), KsConstants.KSPROPSETID_BtAudio);
        Assert.Equal(0u, KsConstants.KSPROPERTY_ONESHOT_RECONNECT);
        Assert.Equal(1u, KsConstants.KSPROPERTY_ONESHOT_DISCONNECT);
    }

    [Fact]
    public void PropVariant_reads_strings_ints_and_guids()
    {
        var text = Marshal.StringToCoTaskMemUni("Słuchawki");
        var guid = Guid.NewGuid();
        var guidPtr = Marshal.AllocCoTaskMem(16);
        Marshal.StructureToPtr(guid, guidPtr, false);
        try
        {
            Assert.Equal("Słuchawki", new PropVariant { VarType = PropVariant.VT_LPWSTR, Value = text }.AsString());
            Assert.Equal(3, new PropVariant { VarType = PropVariant.VT_UI4, Value = new IntPtr(3) }.AsInt());
            Assert.Equal(guid, new PropVariant { VarType = PropVariant.VT_CLSID, Value = guidPtr }.AsGuid());
            Assert.Null(new PropVariant { VarType = PropVariant.VT_EMPTY }.AsString());
            Assert.Null(new PropVariant { VarType = PropVariant.VT_LPWSTR, Value = text }.AsInt());
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
            Marshal.FreeCoTaskMem(guidPtr);
        }
    }

    [Fact]
    public void Callback_classes_are_visible_to_com()
    {
        var nested = typeof(DeviceTray.Platform.Audio.CoreAudioService).GetNestedTypes(BindingFlags.NonPublic);
        Assert.All(
            nested.Where(t => t.GetInterfaces().Any(i => i.IsImport)),
            t => Assert.True(t.GetCustomAttribute<ComVisibleAttribute>()?.Value));
    }
}

public sealed class AepPropertiesTests
{
    private static readonly Guid Container = new("f8ca085a-a67b-5a35-8855-8705d337aeda");

    [Fact]
    public void Classic_headset_with_audio_endpoints()
    {
        var props = new Dictionary<string, object?>
        {
            [AepProperties.IsConnected] = true,
            [AepProperties.ContainerId] = Container,
            [AepProperties.CodMajor] = (uint)4,
            [AepProperties.CodMinor] = (uint)1,
        };

        var info = AepProperties.ToInfo("Bluetooth#Bluetoothb0:a4-64:68", "EDIFIER W820NB", props, new HashSet<Guid> { Container }, 50);

        Assert.Equal(BluetoothTransport.Classic, info.Transport);
        Assert.Equal(DeviceKind.Headset, info.Kind);
        Assert.True(info.IsConnected);
        Assert.True(info.HasAudio);
        Assert.True(info.CanConnect);
        Assert.Equal(50, info.BatteryPercent);
        Assert.Equal(Container, info.ContainerId);
    }

    [Fact]
    public void Audio_class_device_without_endpoints_can_still_try_to_connect()
    {
        var props = new Dictionary<string, object?>
        {
            [AepProperties.ContainerId] = Container,
            [AepProperties.CodMajor] = 4,
            [AepProperties.CodMinor] = 6,
        };

        var info = AepProperties.ToInfo("Bluetooth#x", "Buds", props, new HashSet<Guid>(), null);

        Assert.False(info.HasAudio);
        Assert.True(info.CanConnect);
        Assert.False(info.IsConnected);
    }

    [Fact]
    public void Classic_keyboard_cannot_be_connected_by_apps()
    {
        var props = new Dictionary<string, object?> { [AepProperties.ContainerId] = Container, [AepProperties.CodMajor] = 5, [AepProperties.CodMinor] = 0x10 };

        var info = AepProperties.ToInfo("Bluetooth#kbd", "Keyboard", props, new HashSet<Guid>(), null);

        Assert.Equal(DeviceKind.Keyboard, info.Kind);
        Assert.False(info.CanConnect);
    }

    [Fact]
    public void Le_mouse_uses_appearance_and_is_connectable()
    {
        var props = new Dictionary<string, object?>
        {
            [AepProperties.LeAppearanceCategory] = (ushort)15,
            [AepProperties.LeAppearanceSubcategory] = (ushort)2,
            [AepProperties.ContainerId] = "ffe2a365-77c0-5849-b8d4-6d3c6c9f8119",
        };

        var info = AepProperties.ToInfo("BluetoothLE#BluetoothLEb0:a4-d7:07", "LIFT", props, new HashSet<Guid>(), 95);

        Assert.Equal(BluetoothTransport.LowEnergy, info.Transport);
        Assert.Equal(DeviceKind.Mouse, info.Kind);
        Assert.True(info.CanConnect);
        Assert.Equal(new Guid("ffe2a365-77c0-5849-b8d4-6d3c6c9f8119"), info.ContainerId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Missing_name_falls_back_to_address(string? name)
    {
        var props = new Dictionary<string, object?> { [AepProperties.DeviceAddress] = "12:34:56:ab:cd:ef" };

        Assert.Equal("12:34:56:ab:cd:ef", AepProperties.ToInfo("Bluetooth#x", name, props, new HashSet<Guid>(), null).Name);
        Assert.Equal("Unknown device", AepProperties.ToInfo("Bluetooth#x", name, new Dictionary<string, object?>(), new HashSet<Guid>(), null).Name);
    }

    [Theory]
    [InlineData("12:34:56:ab:cd:ef", 0x123456abcdefUL)]
    [InlineData("12-34-56-AB-CD-EF", 0x123456abcdefUL)]
    [InlineData("00:00:00:00:00:00", null)]
    [InlineData("12:34:56:ab:cd", null)]
    [InlineData("zz:68:76:d8:78:95", null)]
    [InlineData(null, null)]
    public void Device_address_parses_to_bth_addr(string? text, ulong? expected)
    {
        Assert.Equal(expected, AepProperties.ParseAddress(text));
    }

    [Theory]
    [InlineData(101)]
    [InlineData(-1)]
    [InlineData(255)]
    public void Out_of_range_battery_is_dropped(int battery)
    {
        Assert.Null(AepProperties.ToInfo("Bluetooth#x", "x", new Dictionary<string, object?>(), new HashSet<Guid>(), battery).BatteryPercent);
    }

    [Fact]
    public void Empty_container_guid_is_treated_as_missing()
    {
        Assert.Null(AepProperties.AsGuid(Guid.Empty));
        Assert.Null(AepProperties.AsGuid("not a guid"));
        Assert.Equal((int?)200, AepProperties.AsInt((byte)200));
        Assert.Null(AepProperties.AsInt(uint.MaxValue));
        Assert.Null(AepProperties.AsInt("5"));
    }
}

public sealed class StartupRegistrationTests : IDisposable
{
    private readonly string _key = @"Software\DeviceTray.Tests\Run-" + Guid.NewGuid().ToString("N");

    [Fact]
    public void Enable_writes_quoted_unicode_path_with_background_flag_and_disable_removes_it()
    {
        const string exe = @"C:\Users\Zażółć\Programy\Device Tray\DeviceTray.exe";
        var startup = new RunKeyStartupRegistration(exe, "DeviceTray", "--background", key => key, _key);
        Assert.False(startup.IsEnabled);

        startup.SetEnabled(true);
        using (var key = Registry.CurrentUser.OpenSubKey(_key))
        {
            Assert.Equal($"\"{exe}\" --background", key!.GetValue("DeviceTray"));
        }

        Assert.True(startup.IsEnabled);
        Assert.False(startup.IsStale);

        startup.SetEnabled(false);
        startup.SetEnabled(false); // idempotent
        Assert.False(startup.IsEnabled);
    }

    [Fact]
    public void Repair_repoints_a_moved_exe()
    {
        new RunKeyStartupRegistration(@"C:\Old\DeviceTray.exe", "DeviceTray", "--background", key => key, _key).SetEnabled(true);
        var current = new RunKeyStartupRegistration(@"D:\New place\DeviceTray.exe", "DeviceTray", "--background", key => key, _key);
        Assert.True(current.IsStale);

        current.Repair();

        Assert.False(current.IsStale);
        Assert.True(current.IsEnabled);
    }

    [Fact]
    public void Repair_does_not_enable_when_disabled()
    {
        var startup = new RunKeyStartupRegistration(@"C:\x.exe", "DeviceTray", "--background", key => key, _key);
        startup.Repair();
        Assert.False(startup.IsEnabled);
    }

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(@"Software\DeviceTray.Tests", false);
}
