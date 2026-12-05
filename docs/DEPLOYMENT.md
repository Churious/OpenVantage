# Deployment

## Requirements

- Windows 11 x64.
- .NET 10 Desktop Runtime. The Release package is framework-dependent.
- Lenovo `ACPIVPC` / `AcpiVpc.sys` driver for supported Lenovo hardware controls.
- `LenovoProcessManagement` for ITS Thermal Mode.

OpenVantage runs non-elevated by default. UAC is used only for optional operations that stop or enable `LenovoVantageService`, or when launching driver installers that require elevation.

## Publish

From the repository root, run:

```powershell
./scripts/publish.ps1 -Version 1.1.0
```

The Release package is written to `dist/OpenVantage-win-x64`. The script builds Release output first unless `-SkipBinReleaseSync` is supplied, then publishes the GUI and CLI executables and includes the local install and uninstall scripts, this guide, and the README. `SHA256SUMS.txt` contains SHA-256 hashes for both executables. Verify them with:

```powershell
Get-FileHash .\dist\OpenVantage-win-x64\OpenVantage.exe -Algorithm SHA256
Get-FileHash .\dist\OpenVantage-win-x64\OpenVantage.Cli.exe -Algorithm SHA256
```

Compare each hash with the corresponding line in `SHA256SUMS.txt`.

## Install and upgrade

Run `install-local.ps1` from the package directory to install for the current user. It installs to `%LOCALAPPDATA%\OpenVantage\app` without administrator rights and creates or updates the Start Menu shortcut. Use `-WhatIf` to preview supported changes, `-SkipShortcut` to omit the shortcut, or `-SourceDir` and `-InstallDir` to choose package and installation locations.

Close OpenVantage before installing an upgrade. The installer replaces application files in the `app` directory and preserves user data under `%LOCALAPPDATA%\OpenVantage`, including `settings.json`, `widgets.json`, and `hardware-verification.jsonl`. If OpenVantage is running, the installer exits; pass `-StopRunning` only when you want the installer to stop it. The installer does not configure Windows auto-start; use the application's Settings for that option.

## Uninstall

Run `uninstall-local.ps1` to remove the Start Menu shortcut, any OpenVantage auto-start registry value, and the installed `app` directory. User settings, logs, downloads, and hardware verification history remain under `%LOCALAPPDATA%\OpenVantage`. Pass `-RemoveUserData` to also remove that data and `HKCU\Software\OpenVantage`.
