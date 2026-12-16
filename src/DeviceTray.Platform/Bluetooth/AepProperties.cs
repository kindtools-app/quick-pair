using DeviceTray.Core.Models;

namespace DeviceTray.Platform.Bluetooth;

/// <summary>Association-endpoint property names and conversion of a property bag into a device snapshot.</summary>
internal static class AepProperties
{
    public const string IsConnected = "System.Devices.Aep.IsConnected";
    public const string ContainerId = "System.Devices.Aep.ContainerId";
    public const string DeviceAddress = "System.Devices.Aep.DeviceAddress";
    public const string CodMajor = "System.Devices.Aep.Bluetooth.Cod.Major";
    public const string CodMinor = "System.Devices.Aep.Bluetooth.Cod.Minor";
    public const string LeAppearanceCategory = "System.Devices.Aep.Bluetooth.Le.Appearance.Category";
    public const string LeAppearanceSubcategory = "System.Devices.Aep.Bluetooth.Le.Appearance.Subcategory";

    /// <summary>
    /// Battery level (byte, percent) that the Bluetooth stack stores on the device node: reported by hands-free
    /// headsets (HFP AT+IPHONEACCEV / HF indicators) and by LE devices with a Battery Service (DEVPKEY_Bluetooth_Battery).
    /// </summary>
    public const string BatteryLevel = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";

    public const string DeviceContainerId = "System.Devices.ContainerId";

    public static readonly string[] Requested =
    [
        IsConnected, ContainerId, DeviceAddress, CodMajor, CodMinor, LeAppearanceCategory, LeAppearanceSubcategory,
    ];

    public static bool IsLowEnergyId(string id) => id.StartsWith("BluetoothLE#", StringComparison.OrdinalIgnoreCase);

    /// <summary>Pure conversion, unit tested with plain dictionaries.</summary>
    public static BluetoothDeviceInfo ToInfo(
        string id,
        string? name,
        IReadOnlyDictionary<string, object?> properties,
        IReadOnlySet<Guid> audioContainers,
        int? battery)
    {
        var transport = IsLowEnergyId(id) ? BluetoothTransport.LowEnergy : BluetoothTransport.Classic;
        bool connected = properties.TryGetValue(IsConnected, out var c) && c is true;
        Guid? container = properties.TryGetValue(ContainerId, out var g) ? AsGuid(g) : null;
        var kind = transport == BluetoothTransport.Classic
            ? DeviceClassifier.FromClassOfDevice(AsInt(properties.GetValueOrDefault(CodMajor)), AsInt(properties.GetValueOrDefault(CodMinor)))
            : DeviceClassifier.FromLeAppearance(AsInt(properties.GetValueOrDefault(LeAppearanceCategory)), AsInt(properties.GetValueOrDefault(LeAppearanceSubcategory)));

        bool hasAudio = container is { } cid && audioContainers.Contains(cid);
        // Audio-class devices get a connect attempt even before Windows created their endpoints (the KS path reports why it failed).
        bool canConnect = hasAudio || transport == BluetoothTransport.LowEnergy || (container is not null && DeviceClassifier.IsAudioKind(kind));
        string displayName = string.IsNullOrWhiteSpace(name)
            ? (properties.GetValueOrDefault(DeviceAddress) as string ?? "Unknown device")
            : name.Trim();
        int? level = battery is >= 0 and <= 100 ? battery : null;
        return new BluetoothDeviceInfo(id, displayName, kind, transport, connected, level, hasAudio, canConnect, container);
    }

    /// <summary>"12:34:56:ab:cd:ef" (AEP device address) -> 48-bit BTH_ADDR; null when it isn't one.</summary>
    public static ulong? ParseAddress(object? value)
    {
        if (value is not string text)
        {
            return null;
        }

        var hex = text.Replace(":", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        return hex.Length == 12 && ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var address) && address != 0
            ? address
            : null;
    }

    public static int? AsInt(object? value) => value switch
    {
        byte b => b,
        sbyte sb => sb,
        short s => s,
        ushort us => us,
        int i => i,
        uint ui => ui <= int.MaxValue ? (int)ui : null,
        long l => l is >= int.MinValue and <= int.MaxValue ? (int)l : null,
        _ => null,
    };

    public static Guid? AsGuid(object? value) => value switch
    {
        Guid guid when guid != Guid.Empty => guid,
        string s when Guid.TryParse(s, out var parsed) && parsed != Guid.Empty => parsed,
        _ => null,
    };
}
