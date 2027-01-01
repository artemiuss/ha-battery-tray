# Changelog

## v0.8.3

- Suggest the load to cut when a heavy load leaves only a short runtime. Such a target is no longer called out of reach if reducing the load can cover it.
- Aim for the earliest occurrence of the target time that is still ahead when the clocks go back. When they go forward, say that a skipped target time does not exist instead of moving it by an hour.

[Compare with v0.8.2](https://github.com/artemiuss/ha-battery-tray/compare/v0.8.2...v0.8.3)

## v0.8.2

- Keep grid loss and restoration alerts working immediately after you change the low battery threshold.
- Show the time of the first missed poll throughout a connection failure. Keep the charge and forecast visible even when the grid status is long, and show a full battery only at 100%.
- Avoid recommending an extra appliance when the listed loads exactly cover the required reduction. Ignore readings that overflow during unit conversion.
- Fall back to the fixed target when the Electricity sensor is unknown or a stale schedule appears to cover the day after the next midnight.
- Use TLS 1.2 for HTTPS connections to Home Assistant even when .NET Framework defaults to older protocols.
- Restore the original autonomy settings if saving the protected profile fails. A failed first save no longer creates a settings file.

[Compare with v0.8.1](https://github.com/artemiuss/ha-battery-tray/compare/v0.8.1...v0.8.2)

## v0.8.1

- Fix manual and automatic update checks on Windows when .NET Framework defaults to older TLS versions. BatteryTray now uses TLS 1.2 for GitHub requests and leaves Home Assistant connections unchanged.
- If an older version cannot check for updates, download **BatteryTray.exe** from this release, exit BatteryTray and replace the executable once. Keep your settings files in place.

[Compare with v0.8.0](https://github.com/artemiuss/ha-battery-tray/compare/v0.8.0...v0.8.1)

## v0.8.0

- During an outage, optionally aim for the scheduled return of power from the Yasno Outages integration instead of the fixed time. Choose its Electricity sensor in **Settings**. The option is off by default.
- Keep the fixed time when the schedule is suspended, not published, past, unavailable or does not cover the outage. The tooltip, menu and window show which target is in use, and the window gives the reason.
- Read the schedule in the existing second request. Without the option, polling requests and advice are the same as in v0.7.0.
- Remove the heading inside the settings window so that it still fits a 768 px high screen.

[Compare with v0.7.0](https://github.com/artemiuss/ha-battery-tray/compare/v0.7.0...v0.8.0)

## v0.7.0

- Set an optional target time, such as 08:00, and see whether the battery should last until then. An existing time-only `input_datetime.grid_autonomy_target` helper is used automatically.
- Show how much load to cut in the outage tooltip, the tray menu and a new **Autonomy target** window. With the grid on, the menu and window show what would happen if it failed now.
- Optionally read house load, usable energy and the power of noncritical loads you list. W, kW, Wh and kWh are converted. Missing or unsuitable readings give no estimate.
- Keep the feature read-only. BatteryTray never switches devices and only names loads from your list.
- Store these options in `autonomy.ini`. The protected profile, `settings.ini` and the six-field reading are unchanged, so existing setups and rollback keep working.

[Compare with v0.6.0](https://github.com/artemiuss/ha-battery-tray/compare/v0.6.0...v0.7.0)

## v0.6.0

- Require fresh authorization for non-default legacy URLs. Test profile isolation, draft releases, duplicate assets and fallback preferences.
- Link to the [collection site](https://artemiuss.github.io/ha-power-suite/).
- Configure weekly Dependabot checks for the repository workflows.

[Compare with v0.5.0](https://github.com/artemiuss/ha-battery-tray/compare/v0.5.0...v0.6.0)

## v0.5.0

- Show local Windows alerts for grid loss, restoration and low charge.
- Combine simultaneous events and avoid repeat alerts near the threshold.
- Add menu controls, a test notification and checks for quiet startup and saved preferences.

[Compare with v0.4.0](https://github.com/artemiuss/ha-battery-tray/compare/v0.4.0...v0.5.0)

## v0.4.0

- Check stable GitHub releases manually or opt into automatic installation and restart.
- Verify asset hashes and assembly version, keep a backup and isolate update requests from Home Assistant credentials.
- Require usable grid and battery readings before saving new settings. Existing settings still load offline.
- Test malformed releases, damaged downloads, replacement and invalid readings in Windows CI.

[Compare with v0.3.0](https://github.com/artemiuss/ha-battery-tray/compare/v0.3.0...v0.4.0)

## v0.3.0

- Configure the server, dashboard, entities and sign-in shortcut from Windows.
- Test the connection and list entities without saving.
- Protect new profiles with Windows DPAPI and require token entry when switching servers.
- Keep existing file-based setups working and test both configuration paths in Windows CI.

[Compare with v0.2.0](https://github.com/artemiuss/ha-battery-tray/compare/v0.2.0...v0.3.0)

## v0.2.0

- Build the Windows executable on Windows Server 2022 and check its version against the tag.
- Test settings parsing, tooltip day changes, invalid readings, DPI-sized icons and preview rendering.
- Publish tested assets with SHA-256 checksums when a version tag passes CI.
- Document upgrades, rollback, contributions and private security reporting.

The executable reports 0.2.0.0. Configuration keys, token storage and polling behavior are unchanged.

[Compare with v0.1.0](https://github.com/artemiuss/ha-battery-tray/compare/v0.1.0...v0.2.0)

## v0.1.0

Windows tray icon, status tooltip and dashboard shortcut.

[Initial release](https://github.com/artemiuss/ha-battery-tray/releases/tag/v0.1.0)
