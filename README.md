# Battery Tray

See the state of your home battery while working on Windows. The number is the charge percentage. Green means the grid is available, red means an outage and grey means the application cannot currently read the inverter.

[![CI](https://github.com/artemiuss/ha-battery-tray/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/artemiuss/ha-battery-tray/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/artemiuss/ha-battery-tray)](https://github.com/artemiuss/ha-battery-tray/releases/latest)

[Download the latest release](https://github.com/artemiuss/ha-battery-tray/releases/latest) · [Changelog](CHANGELOG.md) · [MIT license](LICENSE)

![Battery Tray with simulated readings](docs/preview.png)

## Quick start

1. Download **BatteryTray.exe** from the release. Check its SHA-256 against the release checksum. This is an unsigned Windows build for .NET Framework 4.8.
2. Place the app in a folder only trusted users can write to. Start it and enter your Home Assistant URL. Prefer HTTPS. Plain HTTP exposes credentials on the network.
3. Select **Create a token** and create a long-lived access token in a dedicated Home Assistant profile with the minimum access required. Paste it in the settings window.
4. Select **Test connection** to load the entity lists. Pick a grid entity reporting on/off and a numeric battery percentage. You can also type IDs directly. Leave optional fields blank if you lack a sensor.
5. Enter the dashboard path (for example '/energy'), optionally enable sign-in startup, then click **Save settings**. Left-click the tray icon to visit the dashboard. Right-click → **Settings** to make changes without restarting.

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

Until you save in the new window, v0.3 reads the original **settings.ini**, **url.txt** and encrypted **token.dat**. Saving creates a separate profile that takes precedence on subsequent starts. Older versions only read the original files. Keep them private. Revoke old tokens if you retire that configuration.

Exit BatteryTray. Keep a copy of the old executable and leave `settings.ini` and `url.txt` in place. Compare `Get-FileHash .\BatteryTray.exe -Algorithm SHA256` with the matching line of `SHA256SUMS.txt`. Replace only the executable and reopen the application. Check the grid indicator and tooltip. To revert, exit the app and restore your saved executable.

## Verification

CI checks encrypted profile replacement, server changes, settings window rendering, settings parsing, tooltip day changes, invalid readings, DPI-sized icons and preview rendering. See [local test instructions](CONTRIBUTING.md) and [private security reporting](SECURITY.md).

## Home Assistant Power

**Battery Tray** · [Battery Forecast](https://github.com/artemiuss/ha-battery-forecast) · [Grid Load Manager](https://github.com/artemiuss/ha-grid-load-manager) · [Power-Aware Updates](https://github.com/artemiuss/ha-power-aware-updates) · [Plug Monitoring](https://github.com/artemiuss/ha-plug-monitoring)

[Browse the collection](https://github.com/search?q=user%3Aartemiuss+topic%3Aha-power-suite&type=repositories)
