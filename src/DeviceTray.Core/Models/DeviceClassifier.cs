namespace DeviceTray.Core.Models;

/// <summary>Maps Bluetooth class-of-device / LE appearance / audio form factor values to a <see cref="DeviceKind"/>.</summary>
public static class DeviceClassifier
{
    /// <summary>Classic Bluetooth Class of Device (major/minor device class, Bluetooth Assigned Numbers).</summary>
    public static DeviceKind FromClassOfDevice(int? major, int? minor)
    {
        if (major is null)
        {
            return DeviceKind.Unknown;
        }

        int m = minor ?? 0;
        switch (major.Value)
        {
            case 1:
                return DeviceKind.Computer;
            case 2:
                return DeviceKind.Phone;
            case 4: // Audio/Video
                return m switch
                {
                    1 or 2 => DeviceKind.Headset, // wearable headset, hands-free
                    4 => DeviceKind.Microphone,
                    5 or 7 or 10 => DeviceKind.Speaker, // loudspeaker, portable audio, hifi
                    6 => DeviceKind.Headphones,
                    8 => DeviceKind.Car,
                    >= 11 and <= 17 => DeviceKind.Display, // camera / video / display / tv
                    _ => DeviceKind.Speaker,
                };
            case 5: // Peripheral: bits 5-4 keyboard/pointer, bits 3-0 sub type
                {
                    int upper = (m >> 4) & 0x3;
                    int lower = m & 0xF;
                    if (lower is 1 or 2)
                    {
                        return DeviceKind.Gamepad; // joystick / gamepad
                    }

                    if (lower == 5)
                    {
                        return DeviceKind.Pen; // digitizer tablet
                    }

                    return upper switch
                    {
                        1 or 3 => DeviceKind.Keyboard, // keyboard / combo
                        2 => DeviceKind.Mouse,
                        _ => DeviceKind.Unknown,
                    };
                }

            case 7:
                return DeviceKind.Watch;
            default:
                return DeviceKind.Unknown;
        }
    }

    /// <summary>Bluetooth LE GAP Appearance category / subcategory.</summary>
    public static DeviceKind FromLeAppearance(int? category, int? subcategory)
    {
        if (category is null)
        {
            return DeviceKind.Unknown;
        }

        int sub = subcategory ?? 0;
        return category.Value switch
        {
            1 => DeviceKind.Phone,
            2 => DeviceKind.Computer,
            3 => DeviceKind.Watch,
            15 => sub switch // HID
            {
                1 => DeviceKind.Keyboard,
                2 => DeviceKind.Mouse,
                3 or 4 => DeviceKind.Gamepad,
                5 or 7 => DeviceKind.Pen,
                _ => DeviceKind.Unknown,
            },
            33 => DeviceKind.Speaker, // audio sink
            34 => DeviceKind.Microphone, // audio source
            37 => sub == 2 ? DeviceKind.Headset : DeviceKind.Headphones, // wearable audio device
            41 => DeviceKind.Headphones, // hearing aid
            _ => DeviceKind.Unknown,
        };
    }

    /// <summary>Core Audio EndpointFormFactor (PKEY_AudioEndpoint_FormFactor).</summary>
    public static DeviceKind FromAudioFormFactor(int? formFactor, AudioFlow flow) => formFactor switch
    {
        1 => DeviceKind.Speaker,
        3 => DeviceKind.Headphones,
        4 => DeviceKind.Microphone,
        5 => DeviceKind.Headset,
        9 => DeviceKind.Display, // HDMI / DisplayPort audio
        _ => flow == AudioFlow.Capture ? DeviceKind.Microphone : DeviceKind.Speaker,
    };

    public static bool IsAudioKind(DeviceKind kind) =>
        kind is DeviceKind.Headphones or DeviceKind.Headset or DeviceKind.Speaker or DeviceKind.Microphone or DeviceKind.Car;
}
