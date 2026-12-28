# Changelog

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
