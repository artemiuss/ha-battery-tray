# Battery Tray

See the state of your home battery while working on Windows. The number is the charge percentage. Green means the grid is available, red means an outage and grey means the application cannot currently read the inverter.

[Download v0.1.0](https://github.com/artemiuss/ha-battery-tray/releases/tag/v0.1.0) · [MIT license](LICENSE)

![Battery Tray with simulated readings](docs/preview.png)

## Quick start

1. Download **BatteryTray.exe** from the release. Check its SHA-256 against the release checksum. This is an unsigned x64 Windows build for .NET Framework 4.8.
2. Use a folder you control. Create **url.txt** next to the executable with your Home Assistant base URL. Prefer HTTPS. The local default is `http://homeassistant:8123`. Plain HTTP sends credentials over the network without encryption.
3. Copy [settings.example.ini](settings.example.ini) to **settings.ini**. Set `grid` to an entity reporting on or off and `soc` to a numeric charge percentage. Set `dashboard` to a path beginning with a slash. Restart the application after edits.
4. Start BatteryTray and enter a Home Assistant long-lived access token from your profile. Use a dedicated account with only the access required. The token is stored under your Windows profile in `%LOCALAPPDATA%\BatteryTray\token.dat` using DPAPI. Keep the URL and settings files private and writable only by trusted users.
5. Click the icon to open your dashboard. Right-click to refresh, replace the token or exit. To start on login, put a shortcut in `shell:startup`.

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
BatteryTray.exe --render off 72 outage.png 32
```

The preview uses the application's icon painter and tooltip formatter with synthetic readings. It also checks the rollover to tomorrow. It is a rendered preview, not a capture of a personal desktop.

To uninstall, exit the app, remove the shortcut and program folder, revoke its token and remove the local token file.

## Home Assistant Power

**Battery Tray** · [Battery Forecast](https://github.com/artemiuss/ha-battery-forecast) · [Grid Load Manager](https://github.com/artemiuss/ha-grid-load-manager) · [Power-Aware Updates](https://github.com/artemiuss/ha-power-aware-updates) · [Plug Monitoring](https://github.com/artemiuss/ha-plug-monitoring)

[Browse the collection](https://github.com/artemiuss?tab=repositories&q=topic%3Aha-power-suite)
