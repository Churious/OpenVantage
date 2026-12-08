<p align="center">
  <img src="Assets/OpenVantage.svg" width="72" height="72" alt="OpenVantage">
</p>

<h1 align="center">OpenVantage</h1>

<p align="center">
  Open-source hardware control, tray utility, and widget suite for Lenovo ThinkBook laptops — without Lenovo Vantage.
</p>

<p align="center">
  <strong>English</strong> · <a href="README.ko.md">한국어</a> · <a href="README.zh-CN.md">简体中文</a>
</p>

<p align="center">
  <a href="https://github.com/Churious/OpenVantage/releases"><img src="https://img.shields.io/github/v/release/Churious/OpenVantage?style=flat-square&color=1A5CE0" alt="Latest release"></a>
  <a href="https://github.com/Churious/OpenVantage/actions/workflows/ci.yml"><img src="https://github.com/Churious/OpenVantage/actions/workflows/ci.yml/badge.svg" alt="CI status"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--3.0-334155?style=flat-square" alt="License: GPL-3.0"></a>
  <img src="https://img.shields.io/badge/languages-7-10b981?style=flat-square" alt="7 languages">
  <img src="https://img.shields.io/badge/elevation-non--admin-1E2430?style=flat-square" alt="Non-elevated by default">
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET_10-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/Windows_11_WPF_Fluent-0078D4?style=flat-square&logo=windows11&logoColor=white" alt="Windows 11 WPF Fluent">
  <img src="https://img.shields.io/badge/Linux_CLI_(sysfs)-1E2430?style=flat-square&logo=linux&logoColor=white" alt="Linux CLI (sysfs)">
  <img src="https://img.shields.io/badge/target-ThinkBook_14_G9_AHP_(21V0)-E2231A?style=flat-square" alt="Primary target: ThinkBook 14 G9 AHP (21V0)">
</p>

<p align="center">
  <img src="docs/media/showcase.png" alt="OpenVantage Quick Panel, Desktop Overlay, and Taskbar Monitor in Windows 11 Dark and Light themes" width="900">
</p>

OpenVantage is a native C# / `.NET 10` utility that talks directly to verified Lenovo ACPI drivers (`\\.\EnergyDrv`), Windows battery WMI, and Windows 11 power mode overlays. It runs as a standard non-elevated user process by default and avoids telemetry, background bloat, and fabricated readings.

> Not affiliated with Lenovo. Hardware writes are developed and verified primarily on **ThinkBook 14 G9 AHP (`21V0`)**; additional Lenovo models are supported through community-maintained JSON profiles.

## What it does

- **Verified hardware controls (non-elevated)**: Battery Conservation Mode, Rapid Charge, Always-On USB (`0x831020E8`), Lenovo Thermal / ITS Mode (`LenovoProcessManagement`), Windows Power Mode overlay (`powrprof.dll`), display refresh rate, panel brightness, and keyboard backlight (`Off` / `Low` / `High`).
- **Desktop Overlay**: Frameless Windows 11 Fluent telemetry widget with `Horizontal`, `Vertical`, and `Compact` layouts, tabular numerals, configurable corner radius (`0–24 px`), `0–100%` background opacity, corner/edge snap, lock, click-through (with tray/app escape hatch), fullscreen auto-hide, and multi-monitor / Per-Monitor DPI recovery.
- **Taskbar Monitor**: Non-injecting taskbar-aligned monitor placed in verified unoccupied taskbar space, with automatic Z-order recovery and fallback to the system tray icon when taskbar auto-hide, fullscreen apps, or crowded layouts prevent safe placement.
- **Quick Panel**: Windows 11 Quick Settings style flyout opened from the tray icon, Desktop Overlay, or Taskbar Monitor, exposing moving-average battery wattage/ETA and verified toggles only.
- **System management & localization**: Lenovo catalog update checks with SHA-256 verification, AC-checked BIOS update prompt, quick hardware diagnostics, AC/battery power automation, explicit UAC-elevated `LenovoVantageService` stop/re-enable helper, and live 7-language UI (`English`, `한국어`, `日本語`, `简体中文`, `繁體中文`, `Deutsch`, `Español`) with automatic OS locale detection.
- **CLI & Linux support**: Standalone `OpenVantage.Cli.exe` for scripting (`status --json`, toggles, `verify`) plus cross-platform `.NET 10` Linux CLI (`src/OpenVantage.LinuxCli`) backed by standard kernel `sysfs`.

## Verified hardware matrix (`21V0`)

| Feature | Backend / Interface | Privilege | Status |
| --- | --- | --- | --- |
| Battery Conservation Mode | `\\.\EnergyDrv` (`SBMC` / `GBMD`) | Non-admin | Read / Write |
| Rapid Charge | `\\.\EnergyDrv` (`SBMC` / `GBMD`) | Non-admin | Read / Write |
| Always-On USB | `\\.\EnergyDrv` (`0x831020E8`) | Non-admin | Read / Write |
| Lenovo Thermal / ITS Mode | `LenovoProcessManagement` SCM | Non-admin | Read / Write |
| Windows Power Mode | `powrprof.dll` overlay schemes | Non-admin | Read / Write |
| Display Refresh Rate & Brightness | Win32 Display / WMI | Non-admin | Read / Write |
| Keyboard Backlight | `\\.\EnergyDrv` (`Off` / `Low` / `High`) | Non-admin | Read / Write |
| Touchpad & Camera | `\\.\EnergyDrv` | Non-admin | Read-only |
| Fn Lock | `\\.\EnergyDrv` (`SALS 0x0F` ignored on `SQCN26WW`) | Non-admin | Read-only (gated) |

Adapter rated wattage (`0x8310215C`) and battery temperature are unavailable on `21V0` firmware and are omitted rather than fabricated. Details: [`docs/hardware-notes.md`](docs/hardware-notes.md).

## Download & install

Pre-built Windows (`OpenVantage-*-win-x64.zip`) and Linux CLI (`OpenVantage-*-linux-x64.tar.gz`) archives with `SHA256SUMS.txt` are published on [GitHub Releases](https://github.com/Churious/OpenVantage/releases).

For a local user-scope Windows install (`%LOCALAPPDATA%\OpenVantage\app`, Start Menu shortcut, optional auto-start) from a checkout:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\install-local.ps1
```

Uninstallation and deployment details are in [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md).

## Building & testing

From the repository root on Windows (`.NET 10 SDK`):

```powershell
dotnet build -c Release --nologo -warnaserror
dotnet build tests\HardwareVerificationChecks\HardwareVerificationChecks.csproj -c Release --nologo -warnaserror
.\tests\HardwareVerificationChecks\bin\Release\net10.0-windows\HardwareVerificationChecks.exe
dotnet run --project tests\CoreAndLinuxChecks\CoreAndLinuxChecks.csproj -c Release
```

## Linux support (CLI & `sysfs`)

`src/OpenVantage.Core` and `src/OpenVantage.LinuxCli` target cross-platform `net10.0` using standard Linux kernel `sysfs` paths (`ideapad_laptop`, `acpi/platform_profile`, `power_supply`, `leds`, `backlight`):

```bash
dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- status --json
dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- probe --json
```

See [`linux/README.md`](linux/README.md) and [`linux/99-openvantage.rules`](linux/99-openvantage.rules) for non-root `udev` permissions.

## Other Lenovo models & contributing

The primary maintainer owns only the ThinkBook 14 G9 AHP (`21V0`). Support for additional Lenovo laptops and Linux hardware verification is community-driven through declarative JSON model profiles in [`profiles/`](profiles/README.md) validated by CI ([`.github/workflows/ci.yml`](.github/workflows/ci.yml)).

Read [`CONTRIBUTING.md`](CONTRIBUTING.md) before opening a pull request or hardware profile submission.

## Documentation

- [Contributing & Model Support Guide](CONTRIBUTING.md) · [한국어](CONTRIBUTING.ko.md) · [简体中文](CONTRIBUTING.zh-CN.md)
- [Hardware Model Profiles](profiles/README.md)
- [Linux CLI & sysfs Guide](linux/README.md)
- [Specification](docs/SPEC.md)
- [Overhaul Completion Report](docs/OVERHAUL-REPORT.md)
- [Manual Verification Checklist](docs/MANUAL-VERIFICATION-CHECKLIST.md)
- [Deployment Guide](docs/DEPLOYMENT.md)
- [Hardware Notes](docs/hardware-notes.md)
- [Hardware Control Review](docs/hardware-control-review.md)
- [P3 Static Reverse Engineering Report](docs/research/p3-remaining-features.md)

## License

[GNU General Public License v3.0](LICENSE).

- **Allowed**: using, studying, modifying, and redistributing the code and binaries under GPL-3.0.
- **Required**: disclosing source code and preserving the GPL-3.0 license and copyright notices on distributed modifications.
- **Warranty**: provided as-is without warranty; hardware control writes are gated behind verified model capabilities.
