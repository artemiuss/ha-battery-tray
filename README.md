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
2. Place the app in a folder only trusted users can write to. Start it and enter your Home Assistant URL. Use HTTPS with TLS 1.2 when available. Plain HTTP exposes credentials on the network.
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

The defaults match Battery Forecast. Leave any optional value empty to exclude it. The client reads one Home Assistant template every ten seconds. The optional [autonomy target](#autonomy-target) adds a second one. Two consecutive failed polls clear the display and show when the first poll failed. A stale value still being reported by an integration can look valid. The tooltip uses your Windows clock and omits long status text to keep the charge and forecast within 63 characters.

## Autonomy target

Set a time the battery should last until, for example 08:00, and BatteryTray tells you whether it is likely to and how much load to cut if not. The feature is optional and read-only. It never switches a device.

If Home Assistant has a time-only helper named **input_datetime.grid_autonomy_target**, it is used automatically. Otherwise open **Settings** and choose another time-only helper or type a time such as `08:00`. Clear the field to turn the feature off. The next occurrence of the time is used, in Home Assistant's time zone. The app displays it in Windows local time.

When the clocks go back, a time in the repeated hour comes twice and the earliest one still ahead is used. When the clocks go forward, a time in the skipped hour does not exist. During the day before, the menu and window say so and give no advice for it. Choose a different time until the change has passed.

| Setting | Value |
|---|---|
| Target time or helper | `HH:MM`, a time-only `input_datetime` helper or a `time` entity |
| Yasno Outages sensor | Optional. The **Electricity** sensor of your address. See [outage schedule](#outage-schedule) |
| House load | Current house consumption in W or kW |
| Usable energy | Energy left above the cutoff, in Wh or kWh. Do not use the total battery capacity |
| Noncritical loads | Up to 20 power sensors in W or kW, separated by commas |

Where the advice appears:

- **Tooltip:** during an outage, a shortfall replaces the end time, for example `≈6h 00m left · cut 200 W for 08:00`. The usual text stays if the advice does not fit.
- **Menu:** right-click the tray icon to see a summary such as `Until 08:00: cut 200 W`.
- **Window:** select that menu item for the forecast, the average load limit and suggestions. It updates while open.

With the grid on, the menu and window describe what would happen if the grid failed now.

![Autonomy target window with simulated readings](docs/autonomy.png)

### Outage schedule

If you use the [Yasno Outages](https://github.com/denysdovhan/ha-yasno-outages) integration, BatteryTray can aim for the scheduled return of power instead of the fixed time. This is off by default.

Open **Settings**, select **Test connection** and choose the **Electricity** sensor of your address under **Yasno Outages sensor**. BatteryTray finds the other schedule sensors on the same device, so keep them enabled. Clear the field to turn this off. If you leave the target time empty, only the schedule is used.

The schedule is used only during an outage that it covers. The fixed time stays in use in all other cases:

- The grid is on, or no outage is scheduled now.
- Emergency shutdowns suspend the schedule, or today's schedule is not published yet.
- The scheduled return time has passed.
- The outage reaches or passes midnight in Kyiv and the schedule for the next day is not confirmed.
- Tomorrow's schedule is not confirmed and the sensors may still describe yesterday. During the first 30 minutes after midnight in Kyiv, or while the current slot still belongs to yesterday, the app ignores return times at or beyond the next midnight.
- A schedule sensor is missing or unavailable.

With this option on, you can see which target is in use:

| Place | Schedule | Fixed time |
|---|---|---|
| Tooltip | `cut 200 W, due 18:00` | `cut 200 W for 08:00` |
| Menu | `Until scheduled return 18:00: cut 200 W` | `Until 08:00: cut 200 W` |
| Window | `Source: outage schedule.` | `Source: fixed time.` and the reason |

If the scheduled return is 24 hours or more away, its day is shown too, for example `Until scheduled return tomorrow 22:00`.

A schedule is not a promise. Power may return earlier, later or not at all as planned. The integration refreshes every 15 minutes by default, so changes appear with a delay. If Yasno cannot be reached, the integration keeps its last schedule and BatteryTray cannot detect that. If this lasts past midnight in Kyiv, yesterday's status can be taken for today's and the scheduled time may be wrong.

### Calculation

How the numbers are calculated:

- The **runtime** sensor is compared with the time left until the target. Without a usable runtime, usable energy divided by the load is used instead. That estimate ignores conversion losses.
- During an outage the load is the **battery power** reading, which already accounts for solar. With the grid on it is the house load. Without either, the advice is a percentage.
- If the house uses noticeably more than the battery supplies during an outage, another source such as solar covers the rest. The advice then limits battery discharge, names the part covered by other sources and shows the cut as a minimum. The tooltip keeps the end time.
- With usable energy, the limit is that energy spread over the remaining time. Without it, the current load is scaled by the forecast. This is less accurate if your runtime sensor uses average consumption and the current load is unusual.
- The target is **out of reach** only if that limit is below 10 W. With neither usable energy nor a load reading, it is out of reach if the runtime covers less than 2% of the remaining time.
- The estimate assumes that the battery keeps discharging at a steady rate. It does not predict solar output or grid charging. Treat it as guidance and leave a margin.

List only loads you are comfortable switching off yourself, and only ones powered by the inverter. Avoid listing both a circuit and a device on it, because their savings would be counted twice. BatteryTray names only loads from your list and never guesses which are critical.

An unavailable reading or unexpected unit gives **no estimate**. A power sensor without a unit is read as watts and a runtime without a unit as hours. Energy must have a unit. The optional readings and the schedule use a second read-only template request, so a problem with them does not affect the icon. If there is no target or that request fails, BatteryTray tries again after a minute.

These options are stored in **%LOCALAPPDATA%\BatteryTray\autonomy.ini**. The file contains entity IDs and the time, never the token. The ID of a Yasno Outages sensor can include your address, so remove it before you share the file or a screenshot.

## Build and reproduce the preview

Run these commands in a Windows command prompt in the source folder.

```bat
build.cmd
BatteryTray.exe --preview preview.png
BatteryTray.exe --settings-preview settings.png
BatteryTray.exe --autonomy-preview autonomy.png
BatteryTray.exe --render off 72 outage.png 32
```

The preview uses the application's icon painter and tooltip formatter with synthetic readings. It also checks the rollover to tomorrow. It is a rendered preview, not a capture of a personal desktop.

To uninstall, exit the app, remove the shortcut and program folder, revoke its token and remove the local BatteryTray profile folder.

## Upgrade and rollback

Versions 0.7 and 0.8 need no migration, and you can go back without changing your settings. Versions before 0.7 ignore **autonomy.ini**. Version 0.7.0 ignores the Yasno Outages sensor and removes it when you save settings.

Since version 0.6, the app only reuses legacy **token.dat** with the original default server. If you use a custom **url.txt**, verify the address and enter your token once in Settings. Saving binds the server and token in the protected profile. Existing **profile.dat** files take precedence. Keep all legacy files private.

Exit BatteryTray. Keep a copy of the old executable and leave `settings.ini` and `url.txt` in place. Compare `Get-FileHash .\BatteryTray.exe -Algorithm SHA256` with the matching line of `SHA256SUMS.txt`. Replace only the executable and reopen the application. Check the grid indicator and tooltip. To revert, exit the app and restore your saved executable.

## Verification

CI checks HTTPS client settings, profile replacement and rollback, server changes, settings parsing, grid and battery alerts, failed polls, tooltip length and day changes, autonomy advice, target times around clock changes, outage schedules, unit conversion, invalid readings, DPI-sized icons and window rendering. See [local test instructions](CONTRIBUTING.md) and [private security reporting](SECURITY.md).

## Home Assistant Power

**Battery Tray** · [Battery Forecast](https://github.com/artemiuss/ha-battery-forecast) · [Grid Load Manager](https://github.com/artemiuss/ha-grid-load-manager) · [Power-Aware Updates](https://github.com/artemiuss/ha-power-aware-updates) · [Plug Monitoring](https://github.com/artemiuss/ha-plug-monitoring)

[Browse the collection](https://github.com/search?q=user%3Aartemiuss+topic%3Aha-power-suite&type=repositories)
