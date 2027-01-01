# Kindtools Quick Pair

*Formerly Device Tray. Settings, the log and the start-with-Windows entry keep the old `DeviceTray` name, so updating loses nothing.*

A small, fast notification-area utility that brings back the quick Bluetooth flyout Windows 11 removed — and adds one-click audio switching.

Free, no ads, no tracking. By [Kindtools](https://kindtools-app.github.io) · [Support on Ko-fi](https://ko-fi.com/kindtools) · [Report a problem](https://github.com/kindtools-app/quick-pair/issues)

| Dark | Light |
|---|---|
| ![Flyout, dark theme](docs/flyout-dark.png) | ![Flyout, light theme](docs/flyout-light.png) |

The mini bar: folded, expanded and pinned.

![Mini bar: folded, expanded, pinned](docs/minibar-preview.png)

## Features

- **Tray flyout** – left-click the Quick Pair icon (a "Q") in the notification area (or press **Win+Shift+B**). It opens next to the tray on whichever edge the taskbar is on, on the monitor you clicked, at that monitor's DPI. It follows the Windows light/dark theme and accent color, and high-contrast mode.
- **Foldable sections** – click the *Bluetooth*, *Playback*, *Apps* or *Recording* heading to fold that section. The heading keeps a one-line summary (such as the default device and its volume), and the app remembers what is folded.
- **Bluetooth devices** – every paired device with a type icon, its connection state and **battery %** when Windows knows it. The list updates live. **Click a device to connect or disconnect it.**
  - Audio devices (headphones, headsets, speakers) connect the same way the Sound control panel's *Connect* does. The app sends `KSPROPERTY_ONESHOT_RECONNECT` / `DISCONNECT` through `IKsControl` to the Bluetooth audio driver's kernel-streaming filters. If a headset still stays connected after that (some keep another profile open), the app drops the whole Bluetooth link with `IOCTL_BTH_DISCONNECT_DEVICE`, like *Disconnect* in Windows Settings.
  - Bluetooth LE devices: the app opens a GATT session with *maintain connection*. Disconnecting closes that session; an LE mouse or keyboard that Windows itself keeps connected can't be disconnected by any app, so the row says *Can't disconnect* and explains why.
  - The row shows *Connecting… / Couldn't connect* (the reason is in a tooltip) and recovers by itself.
  - When Bluetooth is off the flyout says so and offers an on/off switch. It also tells you when there is no adapter, or when airplane mode or a hardware switch blocks Bluetooth.
  - If the adapter stops responding (Device Manager shows it in error, often after the PC wakes from sleep), the flyout says so instead of blaming airplane mode. It offers to turn off *USB selective suspend* on mains power, the usual cause; the same button is in Settings → Devices. Windows asks for administrator permission (`powercfg`), battery settings stay as they are.
- **Mini bar** (Settings → Panel, or the tray menu) – a slim bar at the right or left screen edge with the Bluetooth switch, your paired devices (lit when connected; click to connect or disconnect) and a **volume knob** for the default playback device: turn it with the mouse wheel or drag it, click it to mute. Below it, a **microphone button** mutes or unmutes the default recording device (red when muted). It folds into a small tab until you point at it; the pin keeps it open. Click the Q at the top to open the full panel, drag it to move the bar up or down. With more than one monitor you choose which one it appears on; while that monitor is disconnected, the bar moves to the main one. It comes back by itself after the screen was off or changed.
- **Wi-Fi switch** – turns the Wi-Fi radio on or off, like the tile in Windows quick settings. Shown only when the PC has Wi-Fi; Settings can hide it.
- **Audio** – lists active playback and recording devices and ticks the default.
  - **Click a device to make it the default for all roles** (console, multimedia, communications). This uses the same `IPolicyConfig` interface Windows itself uses.
  - Each device has a volume slider (the mouse wheel works on it) and a mute button. Moving the slider of a muted playback device turns its sound back on; a muted microphone stays muted until you unmute it yourself. Scrolling the panel doesn't change a volume the pointer happens to pass over.
  - **Link the sliders**: the chain button next to *Playback* or *Recording* links that section's sliders, so moving one moves the others by the same amount. Click it again to move them separately.
  - *Switch to this device when it connects*: right-click a playback device to turn it on. Your headset then becomes the default output as soon as it shows up.
- **Hotkeys** (configurable, with conflict detection):
  - **Win+Shift+B** opens the flyout.
  - **Win+Shift+O** switches to the next playback device and shows a short on-screen notice.
  - **Mute or unmute the microphone** (not set by default; choose one in Settings, for example Win+Alt+A). It mutes the default recording device and the one Windows uses for calls. While the microphone is muted, the tray icon has a red dot.
  - When another app already uses one of the hotkeys, a notification says so at start.
- **Per-device customization** (right-click any device):
  - Add to favorites (pinned to the top).
  - Rename (inline).
  - Hide (a *Show hidden devices* link appears under the Bluetooth, Playback or Recording list while that list hides something).
- **Soft volume sound** – after you change the volume of the default playback device (slider or knob), a short, quiet sound plays at the volume you just set, the same sound as Kindtools Volume Leveler's. It replaces the Windows "ping" and can be turned off in Settings → Panel.
- **Settings** (gear icon or right-click the tray icon): start with Windows, theme, language, update check, battery display, volume sliders, the mini bar, the Wi-Fi switch, the cycle notice, hotkeys, and resetting hidden devices and names.
- **Languages:** English, Polish, German, French, Spanish and Italian. The Windows display language is used by default; Settings → Language switches immediately.
- **About window** (tray menu → *About Quick Pair*): version and edition, update check, Ko-fi, license and privacy policy (both readable offline).
- **Where settings live** (`settings.json`, and the log `devicetray.log`):
  - portable: the `Data` folder next to `QuickPair.exe`, when that folder exists and can be written (the portable zip includes it; create an empty `Data` folder to make the plain exe portable). The first portable start copies existing settings from `%APPDATA%\DeviceTray` (nothing is deleted);
  - exe in a read-only folder (e.g. Program Files): `%APPDATA%\DeviceTray` (log in `%LOCALAPPDATA%\DeviceTray`);
  - Microsoft Store version: the app's own data folder managed by Windows;
  - `DEVICETRAY_DATA=<folder>` overrides all of the above (a separate test profile).
- **Update check** (exe / portable only): once a day an anonymous request to the GitHub releases API. A newer version shows a notice; nothing is downloaded until you click **Install and restart**, which downloads the release's exe from GitHub, checks its SHA-256 against `SHA256SUMS.txt` and GitHub's digest, replaces the exe and restarts the app (if the folder can't be written to, e.g. Program Files, use the release page). Turn it off in Settings. The Store version doesn't check, the Store updates it. Details: [PRIVACY.md](PRIVACY.md).
- Only one copy runs at a time. Launching it again just opens the flyout.

Works on Windows 10 (1809+) and Windows 11, x64.

## Install / run

- **Microsoft Store** (recommended): [Get it from Microsoft Store](https://apps.microsoft.com/detail/9MTWZ31TKXH9). Signed, updates itself.
- **Portable zip** from GitHub Releases: unzip the `Quick Pair` folder anywhere (also a USB stick); settings stay in its `Data` folder. Windows SmartScreen may warn on first start because the exe isn't code-signed: *More info → Run anyway*. Compare the file with `SHA256SUMS.txt` from the release.

1. Copy `QuickPair.exe` anywhere (it is self-contained: no .NET installation needed).
2. Run it. On first start a notification shows where the icon is; clicking it opens the Windows setting that keeps the icon on the taskbar.
   - **Windows 11:** new tray icons start hidden in the overflow (^). Drag the icon onto the taskbar, or turn it on in *Settings → Personalization → Taskbar → Other system tray icons*.
3. Optional: right-click the icon → **Start with Windows** (off by default). The exe writes to `HKCU\…\Run` with `--background`, so it starts quietly; if you move the exe, the entry follows it on the next start. Running from a USB stick, leave it off. The Store version uses a Windows startup task instead (Task Manager → Startup apps).

Command-line options:

| Option | Meaning |
|---|---|
| `--background` | Start without opening the flyout (used by autostart). |
| `--render-flyout <file.png>` | Store screenshots only (build with `-p:Screenshots=true`, not in released builds): load devices, save a PNG of the flyout, exit. Changes nothing. |
| `--render-settings <file.png>`, `--render-about <file.png>` | The same for the Settings and About windows (screenshot builds only). |
| `--demo` | Made-up devices instead of the real ones (for screenshots). Runs next to a normal instance and doesn't touch autostart or hotkeys. Combine with the `DEVICETRAY_DATA` environment variable to use a separate settings folder. |

To remove the app: turn off *Start with Windows* (or delete the `DeviceTray` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`), exit it, and delete the exe with its `Data` folder (or `%APPDATA%\DeviceTray` and `%LOCALAPPDATA%\DeviceTray`). The Store version uninstalls like any Store app.

## Build

Requires the .NET 10 SDK.

```powershell
git submodule update --init   # shared Kindtools code in external/kindtools-common
dotnet build
dotnet test tests/DeviceTray.Tests             # 409 tests; "Hardware" ones are read-only
dotnet test tests/DeviceTray.Tests --filter "Category!=Hardware"
./publish.ps1                                  # tests + dist\<version>\: exe, portable zip, MSIX, SHA256SUMS.txt
```

## Architecture

```
src/DeviceTray.Core       net10.0, no Windows APIs: models, view-models, connect state machine, list merging,
                          hotkey parsing/validation, settings (JSON, debounced atomic save), flyout placement math
src/DeviceTray.Platform   Windows implementations behind Core interfaces:
                          WinRtBluetoothService (DeviceWatcher ×2, Radio, battery), BluetoothAudioConnector (IKsControl),
                          CoreAudioService (MMDevice, IAudioEndpointVolume, IPolicyConfig), StartupRegistration
src/DeviceTray.App        WPF shell: tray icon, flyout/settings/OSD windows, RegisterHotKey, theme, single instance
tests/DeviceTray.Tests    xUnit: view-models with fake services and FakeTimeProvider, settings on unicode paths,
                          placement for every taskbar edge/DPI/negative-coordinate monitors, COM contract checks
                          (IIDs, vtable slot order, struct sizes), read-only hardware smoke tests
```

Some implementation notes:

- **Threading.** WinRT watcher callbacks and Core Audio notifications arrive on thread-pool / MTA threads.
  - Services only raise snapshot events. The view-model marshals them to the UI thread through `IUiDispatcher`.
  - All Core Audio COM calls run on MTA threads. Notification callbacks never take the service lock, because `Unregister*Callback` waits for in-flight callbacks and taking the lock there could deadlock.
- **Connect state machine.** The stack only *accepts* a connect request; the real result is what the device watcher reports afterwards.
  - A row goes *Connecting → Connected* when the watcher reports the device connected.
  - It goes *Connecting → Failed* when the request is rejected or nothing happens within 20 s. A failure clears itself after 6 s.
  - If the device reaches the target state early, the request completes early.
  - If the device is unpaired mid-request, the request is cancelled quietly.
- **DeviceWatcher lifecycle.** When a watcher aborts (Bluetooth stack restart, adapter unplugged) it is restarted. Devices it reported stay listed until the new run has finished enumerating, so the list doesn't flicker empty.
- **Hotkeys.** `RegisterHotKey` with `MOD_NOREPEAT` detects conflicts with other apps and between the app's own hotkeys. Ctrl+Alt+letter is rejected because Ctrl+Alt acts as AltGr on Polish, German and other layouts and would block typing ą, ł, @…. Our own hotkeys are really unregistered while you record a new one.

## Verified vs. not verified

Verified on the development machine (Windows 10 Pro 22H2 19045):

- Everything in the test suite.
- Audio enumeration, defaults, volume reading and topology→KS-filter resolution against real hardware (read-only).
- The Bluetooth watchers listing 3 paired devices (classic headset, classic speaker, BLE mouse), with types and battery read correctly.
- Rendering in dark and light themes, the published single-file exe, and single-instance hand-off.
- Switching the default playback device through `IPolicyConfig`, using an opt-in test you run with `DEVICETRAY_ALLOW_DEFAULT_SWITCH=1`.
  - All three roles changed.
  - The change notification updated the list.
  - The original default for each role was restored afterwards.

**Not verified on real hardware.** The Bluetooth adapter on the development machine was absent or disabled during development, and the dev rules said not to change the default device or disconnect anything without asking. So these were never exercised end-to-end:

- an actual connect/disconnect through `IKsControl`;
- the radio on/off switch;

- auto-switch firing on a real headset;
- the flyout with a vertical or top taskbar and on a mixed-DPI multi-monitor setup (covered by unit tests of the pixel math only);
- Windows 11.

## Known limitations

- **Classic (non-LE) keyboards, mice and gamepads can't be connected or disconnected by apps.** Windows exposes no API for that. They reconnect by themselves when switched on. The row is still listed with its battery level.
- **BLE disconnect** only drops the link if nothing else holds it. HID devices (mice, keyboards) are kept connected by Windows, and Windows has no app API to drop an LE link (`IOCTL_BTH_DISCONNECT_DEVICE` answers "not connected" for LE); the row then shows *Can't disconnect* with the reason. Windows Settings itself only offers *Remove device* for them. They disconnect when switched off.
- **Battery %** appears only for devices that report it to Windows (hands-free headsets, LE devices with a Battery Service), and only while connected.
- **`IPolicyConfig` is undocumented.** It has been stable from Windows 7 to 11, but Microsoft could change it.
- If the Bluetooth radio switch is controlled by policy (MDM, airplane mode), the toggle is hidden and the flyout explains why.
- The tray icon is the monochrome Quick Pair mark (an open ring with a tail, so it is not mistaken for the Windows Bluetooth icon) with an accent dot while any device is connected. Its size is chosen from the primary monitor's DPI.

## Releasing

1. Bump `<Version>` in `Directory.Build.props` (`publish.ps1` refuses to overwrite an existing `dist\<version>`).
2. `./publish.ps1` → `dist\<version>\`.
3. **GitHub** (`kindtools-app/quick-pair`): push the commit, then the tag: `git tag v<version>; git push origin v<version>`. The *Release* workflow builds `QuickPair.exe` and `KindtoolsQuickPair-<version>-portable.zip` on GitHub, attests their origin and creates a **draft** release with them and `SHA256SUMS.txt`; check it and press *Publish release*. The update check reads the latest non-prerelease release's tag; "Install and restart" needs the exe and `SHA256SUMS.txt` attached under exactly these names. Anyone can verify a download with `gh attestation verify QuickPair.exe --repo kindtools-app/quick-pair`. (Without Actions: attach the files from `dist\<version>\` by hand, as before.)
4. **Microsoft Store:** fill `packaging\store-identity.json` with the three values from Partner Center → Product identity, run `publish.ps1` again for the new version, and upload `KindtoolsQuickPair-<version>.msix`. Privacy policy URL for the listing: the published PRIVACY.md.
   - Local test of the package: turn on Developer Mode, unzip the .msix (it's a zip) and run `Add-AppxPackage -Register <folder>\AppxManifest.xml`; or sign it with a test certificate.

## License

Source code: [PolyForm Strict 1.0.0](LICENSE), with an additional permission to use official builds for any purpose, including at work. Redistribution is not allowed; please link to the official downloads.
