# ThinkBook 14 G9 AHP (21V0) Hardware Notes

Verified directly on target hardware (2026-12-01).

## Target Machine
- Manufacturer: `LENOVO`
- Model / ProductName: `21V0`
- SystemFamily / ProductVersion: `ThinkBook 14 G9 AHP`
- BIOS: `SQCN26WW` (2026-08-21)

## Architecture Summary (Important)
- **Do NOT use `LENOVO_GAMEZONE_DATA`, `LENOVO_CAPABILITY_DATA_00`, or `Lenovo_BiosSetting`.** Elevated `scripts/probe-admin.ps1` confirmed `0` live instances on `21V0` (see `docs/hardware-admin-dump.txt`).
- ThinkBook 14 G9 AHP (`21V0`) uses Lenovo's **IdeaNotebook** ACPI driver (`ACPIVPC` / `AcpiVpc.sys`, exposing `\\.\EnergyDrv`) plus `LenovoProcessManagement` (`LNVDispatcherService`) for power slider/ITS sync.
- **No administrator privileges required** for `BatteryWmi` reads or `\\.\EnergyDrv` IOCTLs!

## Installed Lenovo Drivers & Services
- Driver `ACPIVPC` (`AcpiVpc.sys`, Lenovo Virtual Power Controller Driver): **Running**
  - Exposes `\\.\EnergyDrv`
  - Opens cleanly from **non-elevated userland** (`CreateFile(@"\\.\EnergyDrv", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, ..., OPEN_EXISTING, ...)`).
- Service `LenovoFnAndFunctionKeys` (`LenovoUtilityService.exe`): Running (Auto)
- Service `LenovoProcessManagement` (`LNVDispatcherService.exe`): Running (Auto)
- Service `LenovoVantageService` (`LenovoVantageService.exe` v5.1.2610.82): Running (Auto) — addin used on this model is `IdeaNotebookAddin` (`PowerBattery.dll` + `IdeaNotebookAddin.dll`).

## Verified Read-Only Telemetry (`root\WMI`, No Admin Required)
- `BatteryStatus`: live verified (`RemainingCapacity=63760`, `Voltage=17595`, `PowerOnline=True`, `Charging=False`, `Discharging=False`, `ChargeRate=0`, `DischargeRate=0`, `Critical=False`)
- `BatteryFullChargedCapacity`: live verified (`FullChargedCapacity=64000` mWh)
- `BatteryCycleCount`: live verified (`CycleCount=12`)

## Verified `\\.\EnergyDrv` IOCTLs (`AcpiVpc.sys`, No Admin Required)

All IOCTL codes below were extracted directly from `IdeaNotebookAddin.dll` / `PowerBattery.dll` on this machine (`FILE_DEVICE_ENERGYDRV = 0x8310`, `METHOD_BUFFERED = 0`, `FILE_ANY_ACCESS = 0`) and tested read-only on `21V0`:

### 1. Battery Mode Read (`IOCTL_GBMD` / `IoctlPmdrvBatcontrol` = `0x831020F8`)
- **Verified live read**: `in = byte 0xFF` (`nInBufferSize = 1`), `out = uint32` (`nOutBufferSize = 4`)
- **Live response on `21V0`**: `0x10860200` (`00010000 10000110 00000010 00000000`, `bytesReturned = 4`)
- Standard Lenovo `ACPIVPC` `GBMD` status bitmask & `SBMC` write commands via `0x831020F8` (**Stage 1 CLI must verify each write command with an immediate `GBMD` readback on `21V0` before enabling in UI**):
  - `GBMD` status bits:
    - Bit 5 (`0x00000020`): Conservation Mode active (`0` currently)
    - Bit 2 (`0x00000004`): Rapid Charge active (`0` currently)
    - Bit 17 (`0x00020000`): Rapid Charge capability (`1` on `21V0`)
    - Bit 28 (`0x10000000`): Conservation Mode capability (`1` on `21V0`)
  - Candidate `SBMC` write commands (`0x831020F8`, `uint32` 4-byte or `byte` 1-byte input — verify via Stage 1 CLI readback):
    - `0x03` = Conservation Mode ON / `0x05` = Conservation Mode OFF
    - `0x07` = Rapid Charge ON / `0x08` = Rapid Charge OFF
    - `0x0A` = Always-On USB ON / `0x0B` = Always-On USB OFF

### 2. EnergyDrv Info (`IoctlEnergydrvInfo` = `0x831020C4`) & Control (`IoctlEnergydrvControl` = `0x831020C0`)
- **Verified live reads** (`in = uint32 EInfoType`, `out = uint32`, `bytesReturned = 4`):
  - `EInfoTouchPad` (`0x06`) => `0x00000001`
  - `EInfoCamera` (`0x07`) => `0x00000001`
  - `EInfoQuietMode` (`0x11`) => `0x00000000`
  - `EInfoBatadpt` (`0x14`) => `0x00000025`
  - `EInfoBatteryMode` (`0x15`) => `0x00000004`
- Corresponding `EControlType` enum values (from `IdeaNotebookAddin.dll`): `EControlTouchPad = 0x05`, `EControlCamera = 0x07`, `EControlQuietMode = 0x10`. (Verify write payload/readback in Stage 1 CLI before exposing in UI.)

### 3. Device Capabilities & Other Verified Read-Only IOCTLs
- `IoctlEnergydrvDevinfo` (`0x831020DC`): `in = null`, `out = uint32` => `0xF77D0012`
- `IoctlPmdrvBatteryversion` (`0x83102120`): `in = null`, `out = 20 bytes` => `0C-00-00-00-07-00-A8-0B-01-01-05-00-02-00-08-00-00-00-00-00`
- `IoctlEnergydrvKblccontrol` (`0x83102144`): `in = uint32 0x01`, `out = uint32` => `0x00000005` (keyboard backlight supported)
- `IoctlEnergydrvAlscontrol` (`0x831020E8`): `in = uint32 0x10` => `0x00000010`; `in = uint32 0x11` => `0x00000011`

## Power / Thermal Mode Notes (`LenovoProcessManagement`)
- Registry path observed live: `HKLM\SYSTEM\CurrentControlSet\Services\LenovoProcessManagement\Performance\PowerSlider`
  - `Enable = 1`, `Policy_ModernITS = 1`, `Policy_FNSyncPowerMode = 1`, `PowerSlider = 2`, `ITS_CurrentSetting = 0`, `ITS_SE_VantageSetting = 1`, `Vantage_DefaultMode = 3`, `ITS_FanMode = 4`
- Because `Policy_FNSyncPowerMode = 1` and `PowerSlider` mirrors Windows 11 Power Mode, Windows native `powrprof.dll` overlay schemes (`PowerGetEffectiveOverlayScheme` / `PowerSetActiveOverlayScheme` for Better Battery / Balanced / Best Performance) can be used cleanly without admin privileges or Lenovo Vantage.

## Additional Verified Interfaces for v1.0 (2026-12-02)

### Display Refresh Rate (Win32 `user32.dll`, No Admin Required)
- Verified via `EnumDisplaySettings` on `21V0`:
  - Current mode: `2880x1800 @ 60Hz`
  - Supported refresh rates at native `2880x1800`: `48, 60, 75, 100, 120` Hz
  - Switch cleanly via `ChangeDisplaySettingsEx` keeping current resolution/bit depth.

### Display Brightness (`root\WMI`, No Admin Required)
- Verified live: `WmiMonitorBrightness` (`CurrentBrightness = 34`, `Levels = 0..100`)
- Set brightness via `WmiMonitorBrightnessMethods.WmiSetBrightness(Timeout=1, Brightness=0..100)`.

### Keyboard Backlight (`\\.\EnergyDrv` `IoctlEnergydrvKblccontrol` = `0x83102144`, No Admin Required)
- Verified from `IdeaNotebookAddin.IdeaNotebookAgent` IL + live test on `21V0`:
  - Query capability & levels: `in = uint32 0x01`, `out = uint32` -> `0x00000005` (`supported = (out & 1) == 1`, `levels = out >> 1` => `2` levels: Off / Low / High).
  - Query current state: `in = uint32 0x22`, `out = uint32` -> `0x00000001` (`supported = (out & 1) == 1`, level in upper bits; verify readback when testing set command `0x00023` / `0x10023` / `0x20023`).

### Fn Lock (`\\.\EnergyDrv` `IoctlEnergydrvAlscontrol` = `0x831020E8`, No Admin Required)
- Verified read path and write contract by read-only IL inspection of the installed `IdeaNotebookAddin.dll` (`1.0.13.151`) on this `21V0`:
  - Query status: `in = uint32 0x02`, `out = uint32`; this device reported `0x0000CBD0`.
  - Bit 9 (`0x200`) is the capability marker; bit 10 (`0x400`) is the enabled state.
  - Lenovo `SetFnLockStatus` sends a 4-byte uint32 through `0x831020E8`: `0x0E` for OFF and `0x0F` for ON. The installed addin confirms by polling the `in=2` status up to 10 times at 50 ms intervals and checking bit 10.
  - The command direction above is taken from the installed Lenovo method body; earlier notes had the ON/OFF labels reversed. The write has not yet been exercised by OpenVantage on hardware. Its UI control is gated until `verify fnlock` passes.

### Always-On USB (`\\.\EnergyDrv` `0x831020F8`)
- Lenovo addin exposes `GetUSBChargingMode` / `SetUSBChargingMode`, but the request contract routes through internal `PowerAgent` / native `PowerBattery.dll`. Candidate SBMC commands remain `0x0A`/`0x0B`; this machine's GBMD USB state bit and transition are not identified. No OpenVantage write is implemented.

### Touchpad & Camera (`\\.\EnergyDrv` `0x831020C4` / `0x831020C0`)
- Verified live reads (`0x831020C4`): `EInfoTouchPad = 0x06` (`0x01`), `EInfoCamera = 0x07` (`0x01`).
- Corresponding `EControlType` (`0x831020C0`): `EControlTouchPad = 0x05`, `EControlCamera = 0x07`; verify readback against `0x831020C4` on toggle.

### Lenovo System Update
- Verified executable path on this machine: `C:\Program Files (x86)\Lenovo\System Update\tvsu.exe`
- `LenovoVantageService` status can be queried read-only via `ServiceController("LenovoVantageService")`.
