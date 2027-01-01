# Kindtools Quick Pair – Privacy Policy

Last updated: 31 December 2026

Kindtools Quick Pair (formerly Device Tray) is a small Windows utility by Kindtools. It does not collect, store or send any personal data.
There are no accounts, no ads, no analytics and no telemetry.

## What stays on your computer

- **Settings** (favorite, hidden and renamed devices, hotkeys, theme, language and
  other options, including the Windows identifier of the monitor you choose for the mini bar) are saved in a `settings.json` file:
  - portable version (a `Data` folder next to `QuickPair.exe`, as in the portable zip): in that folder;
  - otherwise: in `%APPDATA%\DeviceTray` (Microsoft Store version: in the app's own data folder managed by Windows).
- **A log file** (`devicetray.log`) with technical messages, used only to diagnose problems. It may contain the names
  of your Bluetooth and audio devices. It stays in the same place as the settings (or `%LOCALAPPDATA%\DeviceTray`)
  and is never sent anywhere. You can open it from Settings → About.
- **Start with Windows**, when you turn it on: a value in `HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run`
  (Microsoft Store version: a startup task you can also manage in Task Manager → Startup apps).

The app reads the list of your paired Bluetooth devices and audio devices from Windows to show and switch them. This
information never leaves your computer.

## Kindtools Volume Leveler (on this computer only)

If Kindtools Volume Leveler is running, Quick Pair connects to it over a local named pipe to read the list of apps
playing sound and their leveling. This is not a network connection: Windows allows it only between programs of your
own account in your own Windows session, and Quick Pair checks that the other side really is `VolumeLeveler.exe`.
Quick Pair only reads this information to show it in the "Apps" section; nothing of it is stored or sent anywhere.
To offer "Start Volume Leveler", Quick Pair remembers where `VolumeLeveler.exe` is installed (in its `settings.json`).
You can hide the section in Quick Pair's Settings, or stop the sharing in Volume Leveler's Settings.

## The only internet connection: update check

The version downloaded from GitHub (exe and portable zip) checks for a newer version **once a day**. It sends one
anonymous request to the GitHub API (`api.github.com/repos/kindtools-app/quick-pair/releases/latest`) and reads the
version number of the latest release. The request contains nothing about you or your devices; like any web request,
GitHub sees your IP address and the app's name and version (for example `QuickPair/1.2.0`). GitHub's handling of this is
described in the [GitHub Privacy Statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).

If a newer version exists, the app shows a notice. Nothing is downloaded or installed until you click **Install and
restart**. Then the app downloads the new exe and its checksum file (`SHA256SUMS.txt`) from the app's own release on
GitHub, again as anonymous requests, checks that the exe is exactly the published file (SHA-256) before replacing
itself, and restarts. You can also download the new version yourself from the release page.

You can turn the check off in **Settings → General → Check for updates automatically**. The Microsoft Store version
does not check at all: the Store updates it.

## Links

Links in the app (Ko-fi, GitHub, the Kindtools website) open in your web browser. What those sites collect is covered
by their own privacy policies.

## Children

The app collects no data from anyone, including children.

## Changes and contact

Changes to this policy are published with new versions of the app and on GitHub. Questions:
<https://github.com/kindtools-app/quick-pair/issues>.
