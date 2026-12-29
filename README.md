# Battery Tray

[Project catalog](https://artemiuss.github.io/ha-power-suite/) · [Installation diagnostics](https://github.com/artemiuss/ha-power-suite/blob/main/docs/diagnostics.md)

See the state of your home battery while working on Windows. The number is the charge percentage. Green means the grid is available, red means an outage and grey means the application cannot currently read the inverter.

[![CI](https://github.com/artemiuss/ha-battery-tray/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/artemiuss/ha-battery-tray/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/artemiuss/ha-battery-tray)](https://github.com/artemiuss/ha-battery-tray/releases/latest)

[Download the latest release](https://github.com/artemiuss/ha-battery-tray/releases/latest) · [Changelog](CHANGELOG.md) · [MIT license](LICENSE)

![Battery Tray with simulated readings](docs/preview.png)

## Windows notifications

Right-click the tray icon → **Notifications**. Grid loss and restoration alerts are enabled by default. The low battery threshold defaults to 20%. You can change it or switch either alert off independently. **Test notification** sends a local sample without changing your devices.

The first valid reading after startup or a profile change sets the baseline silently. A low alert fires when charge reaches or drops below the threshold and resets after charging five percentage points above it. Losing grid power while already low also warns you. Simultaneous alerts share one notification. Missing readings are ignored. Windows notification settings and Do Not Disturb may suppress the banner.

Preferences live in **%LOCALAPPDATA%\\BatteryTray\\alerts.txt**. The token and server settings stay separate.

## Stable updates

Right-click the tray icon and choose **Check for updates** to review a newer stable GitHub release and restart. **Automatically install stable updates** is off by default. Enabling it allows unattended installation at startup and daily while running. Enable this only if you trust the publisher, the release workflow and the folder permissions. Turn it off from the same menu.

The updater uses a separate unauthenticated client, checks the GitHub asset digests, the release checksum file and the embedded version, and keeps a copy named **BatteryTray.exe.*.bak** next to the program. The release is unsigned. Checksums detect corruption but cannot protect against a compromised publishing account. Only the EXE is replaced. The folder must be writable and allow renaming a running executable.

To revert, disable automatic installation, exit, move the new EXE aside and rename the saved backup to **BatteryTray.exe**. If the app cannot start, remove the **automatic-updates** file under the local BatteryTray profile folder before starting the previous version. Existing profile and startup files stay in place.

## Quick start

1. Download **BatteryTray.exe** from the release. Check its SHA-256 against the release checksum. This is an unsigned Windows build for .NET Framework 4.8.
2. Place the app in a folder only trusted users can write to. Start it and enter your Home Assistant URL. Prefer HTTPS. Plain HTTP exposes credentials on the network.
3. Select **Create a token** and create a long-lived access token in a dedicated Home Assistant profile with the minimum access required. Paste it in the settings window.
4. Select **Test connection** to load the entity lists. Pick a grid entity reporting on/off and a numeric battery percentage. You can also type IDs directly. Leave optional fields blank if you lack a sensor.
5. Enter the dashboard path (for example '/energy'), optionally enable sign-in startup, then click **Save settings**. Saving requires a successful read of the grid and charge values. Left-click the tray icon to visit the dashboard. Right-click → **Settings** to make changes without restarting.

![Windows settings window with example entities](docs/settings.png)

The connection test reads entity IDs from Home Assistant. Verify the units and readings yourself. Leave the token field blank to reuse a saved token for the same server. Changing the server requires a new token entry. The app stores the profile under your Windows account in **%LOCALAPPDATA%\BatteryTray\profile.dat** using DPAPI.

## Optional values

| Key | Value |
|---|---|
| runtime | Estimated hours until cutoff |
| charge | Estimated minutes until full |
| power | Battery watts, negative while charging |
| status | Grid text beginning with On or Off |

The defaults match Battery Forecast. Leave any optional value empty to exclude it. The client reads one Home Assistant template every ten seconds. Two consecutive failed polls clear the display. A stale value still being reported by an integration can look valid. The tooltip uses your Windows clock and is limited to 63 characters.

## Build and reproduce the preview

Run these commands in a Windows command prompt in the source folder.

```bat
build.cmd
BatteryTray.exe --preview preview.png
BatteryTray.exe --settings-preview settings.png
BatteryTray.exe --render off 72 outage.png 32
```

The preview uses the application's icon painter and tooltip formatter with synthetic readings. It also checks the rollover to tomorrow. It is a rendered preview, not a capture of a personal desktop.

To uninstall, exit the app, remove the shortcut and program folder, revoke its token and remove the local BatteryTray profile folder.

## Upgrade and rollback

Version 0.6 only reuses legacy **token.dat** with the original default server. If you use a custom **url.txt**, verify the address and enter your token once in Settings. Saving binds the server and token in the protected profile. Existing **profile.dat** files take precedence. Keep all legacy files private.

Exit BatteryTray. Keep a copy of the old executable and leave `settings.ini` and `url.txt` in place. Compare `Get-FileHash .\BatteryTray.exe -Algorithm SHA256` with the matching line of `SHA256SUMS.txt`. Replace only the executable and reopen the application. Check the grid indicator and tooltip. To revert, exit the app and restore your saved executable.

## Verification

CI checks encrypted profile replacement, server changes, settings window rendering, settings parsing, tooltip day changes, invalid readings, DPI-sized icons and preview rendering. See [local test instructions](CONTRIBUTING.md) and [private security reporting](SECURITY.md).

## Home Assistant Power

**Battery Tray** · [Battery Forecast](https://github.com/artemiuss/ha-battery-forecast) · [Grid Load Manager](https://github.com/artemiuss/ha-grid-load-manager) · [Power-Aware Updates](https://github.com/artemiuss/ha-power-aware-updates) · [Plug Monitoring](https://github.com/artemiuss/ha-plug-monitoring)

[Browse the collection](https://github.com/search?q=user%3Aartemiuss+topic%3Aha-power-suite&type=repositories)
