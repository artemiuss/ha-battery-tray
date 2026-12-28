# Changelog

## v0.6.0

- Require fresh authorization for non-default legacy URLs. Test profile isolation, draft releases, duplicate assets and fallback preferences.
- Add Russian documentation and the [collection site](https://artemiuss.github.io/ha-power-suite/).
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
