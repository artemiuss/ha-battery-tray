# Contributing

For a bug report, include Windows edition and build, display scaling, Home Assistant version and the tray version. Replace private names and addresses with fictional examples. Follow [the security policy](SECURITY.md) for sensitive issues.

## Local tests

On Windows, use Windows PowerShell 5.1 and the .NET Framework compiler. Run from the repository root.

```powershell
.\build.cmd
.\tests\Test-Tray.ps1
```

The test uses a temporary settings folder and never starts the normal polling client.

## Pull requests

1. Start a branch from `main` and keep the change focused.
2. Add a regression case and update the examples or documentation if behavior changes.
3. Run the checks above. Describe the expected behavior, the result and any remaining manual checks.

## Maintainer releases

1. Add a `## vX.Y.Z` heading and release notes to [the changelog](CHANGELOG.md). Update both version attributes in `BatteryTray.cs` to the matching four-part version.
2. Wait for CI to pass on the intended `main` commit. Create a new tag such as `v0.3.0` on that commit and push the tag.
3. The tag workflow reruns the tests and publishes the tested files and `SHA256SUMS.txt`. Confirm that the published files match the checksums. If a published release needs a correction, issue a new version.

Release publishing runs only on version tag pushes. Pull requests and manual test runs have read-only repository permissions.
