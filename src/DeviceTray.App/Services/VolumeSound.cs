using System.IO;
using System.Media;
using System.Windows;

namespace DeviceTray.App.Services;

/// <summary>
/// The soft Kindtools volume sound (Assets\volume-soft.wav, the same sound as Volume Leveler's, made by its
/// tools\make-sound.py), played after the user changed the volume of the default playback device.
/// It plays in Quick Pair's own audio session on the default device at full session volume, so what you hear is
/// exactly the device volume you just set (silent at 0 %), like the Windows volume slider. UI thread only.
/// </summary>
public static class VolumeSound
{
    private static byte[]? _wav;
    private static SoundPlayer? _player;

    /// <summary>The user's setting (Settings → Flyout).</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>Plays the sound (asynchronously) if the setting is on.</summary>
    public static void Play()
    {
        if (!Enabled)
        {
            return;
        }

        try
        {
            if (_wav is null)
            {
                var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/volume-soft.wav"));
                if (info is null)
                {
                    return;
                }

                using var buffer = new MemoryStream();
                using (info.Stream)
                {
                    info.Stream.CopyTo(buffer);
                }

                _wav = buffer.ToArray();
            }

            _player?.Stop();
            _player?.Dispose();
            _player = new SoundPlayer(new MemoryStream(_wav, writable: false));
            _player.Play();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or TimeoutException or FormatException)
        {
            // No sound device or a broken resource: the feedback is optional, stay silent.
        }
    }
}
