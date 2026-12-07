# OpenVantage

OpenVantage is a native Windows 11 system utility and tray/widget suite for Lenovo ThinkBook laptops, built primarily for the ThinkBook 14 G9 AHP (`21V0`). It uses C# and `.NET 10` WPF (`ThemeMode="System"`) and runs as a non-elevated user process by default.

## Features

- **Verified hardware controls (`21V0`, non-elevated)**: Battery Conservation Mode, Rapid Charge, Always-On USB (`0x831020E8`), Lenovo Thermal / ITS Mode (`LenovoProcessManagement` SCM `ControlService`), Windows Power Mode overlay (`powrprof.dll`), display refresh rate, panel brightness, and keyboard backlight (`Off`/`Low`/`High`).
- **Widget system**:
  - **Desktop Overlay**: Frameless Windows 11 Fluent overlay (`Horizontal`, `Vertical`, and `Compact` layouts, tabular numerals, configurable corner radius 0–24 px, 0–100% background opacity, corner/edge snap, lock, click-through with tray/app escape hatch, fullscreen auto-hide, multi-monitor/Per-Monitor DPI recovery).
  - **Taskbar Monitor**: Non-injecting taskbar-aligned overlay positioned in verified unoccupied taskbar space with automatic hiding and honest fallback to the official system tray icon when taskbar auto-hide, fullscreen apps, or crowded layouts prevent safe placement.
  - **Quick Panel**: Common Windows 11 Quick Settings style flyout opened from Desktop Overlay, Taskbar Monitor, or system tray, exposing verified telemetry, moving-average battery power/ETA, and verified controls only.
  - **Widgets settings & live preview**: Dedicated `Widgets` tab in the main window with immediate persistence (`%LOCALAPPDATA%\OpenVantage\widgets.json`, schema v1) and a live preview reflecting current layout, metrics, order, theme, opacity, and scale.
- **System management**: Lenovo catalog update checks with search/filter/sort, SHA-256 verification, AC-checked BIOS update dialog, quick hardware diagnostics, AC/battery power automation (including Thermal Mode), explicit UAC-elevated `LenovoVantageService` stop/re-enable helper, centralized `CapabilityRegistry`, live multi-language UI (`English`, `한국어`, `日本語`, `简体中文`, `繁體中文`, `Deutsch`, `Español`, automatic OS locale detection), and sanitized diagnostic logging (`%LOCALAPPDATA%\OpenVantage\app.log`).
- **CLI**: `OpenVantage.Cli.exe` supports `status`, `status --json` (schema v1), `usb`, `thermal`, `power`, `conservation`, `rapid`, `refresh`, `brightness`, `backlight`, `fnlock status`, `touchpad status`, `watch-e8`, and interactive `verify <feature>`.

Fn Lock write control remains gated (firmware ignores `SALS(0x0F)` on `SQCN26WW`); Touchpad and Camera remain read-only; adapter rated wattage (`0x8310215C`) and battery temperature are unavailable on `21V0` and are not fabricated.

## Download

Pre-built Windows (`OpenVantage-*-win-x64.zip`) and Linux CLI (`OpenVantage-*-linux-x64.tar.gz`) archives with `SHA256SUMS.txt` are published on [GitHub Releases](https://github.com/Churious/OpenVantage/releases).

## Build, test, and package

From the repository root:

```powershell
dotnet build --nologo
dotnet build tests\HardwareVerificationChecks\HardwareVerificationChecks.csproj --nologo
.\tests\HardwareVerificationChecks\bin\Debug\net10.0-windows\HardwareVerificationChecks.exe
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1
```

Published single-file binaries and `SHA256SUMS.txt` are written to `dist\OpenVantage-win-x64\`. See [Deployment guide](docs/DEPLOYMENT.md) for local user-scope installation (`scripts\install-local.ps1`), Start Menu shortcut updates, and uninstallation (`scripts\uninstall-local.ps1`).

## Linux Support (CLI & sysfs Backend)

`src/OpenVantage.Core` and `src/OpenVantage.LinuxCli` target cross-platform `.NET 10` (`net10.0`) using standard Linux kernel `sysfs` interfaces (`ideapad_laptop`, `acpi/platform_profile`, `power_supply`, `leds`, `backlight`).

```bash
dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- status --json
dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- probe --json
dotnet run --project tests/CoreAndLinuxChecks/CoreAndLinuxChecks.csproj -c Release
```

See [linux/README.md](linux/README.md) and `linux/99-openvantage.rules` for non-root `udev` configuration.

## Other Lenovo Models & Contributing

The primary maintainer only owns the ThinkBook 14 G9 AHP (`21V0`). Support for additional Lenovo laptops and Linux hardware verification is community-driven through declarative JSON model profiles in [profiles/](profiles/README.md) and automated CI validation (`.github/workflows/ci.yml`). See [CONTRIBUTING.md](CONTRIBUTING.md) before opening a pull request.

## Documentation

- [Contributing & Model Support Guide](CONTRIBUTING.md)
- [Hardware Model Profiles](profiles/README.md)
- [Linux CLI & sysfs Guide](linux/README.md)
- [Specification](docs/SPEC.md)
- [Overhaul completion report](docs/OVERHAUL-REPORT.md)
- [Manual verification checklist](docs/MANUAL-VERIFICATION-CHECKLIST.md)
- [Deployment guide](docs/DEPLOYMENT.md)
- [Hardware notes](docs/hardware-notes.md)
- [Hardware control review](docs/hardware-control-review.md)
- [P3 static reverse engineering report](docs/research/p3-remaining-features.md)
