# Hardware Control Review — ThinkBook 14 G9 AHP (21V0)

Evidence reviewed: `AGENTS.md`, `docs/hardware-notes.md`, `docs/SPEC.md`, current backend implementation, and public Windows/Lenovo-related implementations. A command being implemented is not treated as a real-device write verification unless the hardware notes or an observed device run records its readback.

| Feature | Read interface | Write interface | Readback | Status | Limitations |
| --- | --- | --- | --- | --- | --- |
| Battery status, cycles, full/design capacity, voltage, charge/discharge rate | `root\\WMI` BatteryStatus, BatteryCycleCount, BatteryFullChargedCapacity, optional BatteryStaticData | None | N/A | Read-only | Hardware telemetry; instantaneous rates may be zero. |
| Conservation Mode | EnergyDrv `0x831020F8`, input `FF`, bit `0x20` | Same IOCTL, one-byte `03`/`05` | Immediate GBMD bit check | Write verified per `docs/SPEC.md`; implementation present | Capability bit is checked by status but write path should still be treated as model-specific. |
| Rapid Charge | EnergyDrv `0x831020F8`, bit `0x04` | Same IOCTL, one-byte `07`/`08` | Immediate GBMD bit check | Write verified on 21V0 | 2026-12-02 round trip: Off `0x10860200` -> On `0x10860204` -> Off `0x10860200`; AC connected and Conservation Off. |
| Windows Power Mode overlay | `powrprof.dll` `PowerGetEffectiveOverlayScheme` | `PowerSetActiveOverlayScheme` | Get after set | Write implemented / unverified | Windows overlay mode synchronized by LenovoProcessManagement; does not directly set a Lenovo thermal/fan mode. |
| Display refresh rate | `EnumDisplaySettings` | `ChangeDisplaySettingsEx` | Current refresh read after change and restore | Write verified on 21V0 | 2026-12-02: 60 -> 48 -> 60 Hz at 2880x1800; both readbacks matched. |
| Panel brightness | `root\\WMI` WmiMonitorBrightness | WmiMonitorBrightnessMethods.WmiSetBrightness | Poll `CurrentBrightness` until requested value or 2-second timeout | Write verified on 21V0 | 2026-12-02: 9 -> 8 -> 9%. Provider can return no method output and update telemetry asynchronously; live readback is authoritative. |
| Keyboard backlight | EnergyDrv `0x83102144`, input `1` capability and `0x22` current state | Same IOCTL with `(level << 16) | 0x23` | Level extracted from current-state response | Write verified on 21V0 | 2026-12-02: Off -> Low (`0x1` -> `0x3`) -> Off. Capability and maximum level are checked. |
| Touchpad | Read-only `Win32_PnPEntity` status | None; PnP toggle retired | Read current `ConfigManagerErrorCode` | Read-only | Two historical attempts failed; no supported non-elevated setter contract is established. |
| Camera status | EnergyDrv Info `0x831020C4`, input `0x07` | No write enabled | N/A | Read-only | EControl ID alone does not establish the write payload. |
| Fn Lock | EnergyDrv ALS `0x831020E8`, input `2`; capability bit 9, enabled bit 10 per installed Lenovo addin IL | 4-byte uint32 `0x0E` OFF / `0x0F` ON | Poll input `2`, confirm bit 10 | Write failed / control gated | Approved Off -> On did not change `0x0000CBD0`; restore readback confirmed Off. No retry. The prior run did not retain response DWORD/byte count; future authorized diagnostics now include both in the mismatch exception and JSONL. |
| Always-On USB | EnergyDrv `0x831020E8`, DWORD input `2`; capability bit 6/state bit 7 | `0x0A` ON / `0x0B` OFF | `0x0000CBD0` -> `0x0000CB50` -> `0x0000CBD0` | Write verified on 21V0 | 2026-12-04 approved non-elevated round trip; controls are enabled. |
| Custom battery threshold / night charging | No verified 21V0 read interface | None | None | Unknown | Lenovo add-in names alone do not define a supported `21V0` request contract. |
| Lenovo thermal/cooling mode | `LenovoProcessManagement` PowerSlider registry and service status | Custom SCM controls 163/164/165 | Intelligent (raw 0; capability `0x1A`; dispatcher `0x2001`) -> BatterySaving (raw 1; same capability/dispatcher) -> Intelligent (raw 0) | Write verified on 21V0 | 2026-12-04 approved non-elevated round trip; Windows Power Mode overlay remains separate. |

## Public references consulted

- [Microsoft WmiMonitorBrightnessMethods](https://learn.microsoft.com/en-us/windows/win32/wmicoreprov/wmimonitorbrightnessmethods) documents the standard WMI brightness control class.
- [Microsoft WmiSetBrightness method](https://learn.microsoft.com/en-us/windows/win32/wmicoreprov/wmisetbrightness-method-in-class-wmimonitorbrightnessmethods) documents timeout and brightness parameters and the return status.
- [KeyboardBacklightForLenovo](https://github.com/SaltwaterC/KeyboardBacklightForLenovo) documents EnergyDrv as the ThinkBook/IdeaPad transport and explicitly notes that the vendor driver contract is undocumented and model-dependent. The repository's 21V0-specific notes remain the authority for this target.
- [ThinkBook Toolkit](https://github.com/lhzlhz419/ThinkBookToolkit) is a public ThinkBook control utility; its broad feature support is model-specific and is not assumed to apply to the 21V0.

## Interactive verification harness

- Run one feature per CLI process: `OpenVantage.exe verify rapid|backlight|power|refresh|brightness`.
- The harness reads current state and capability before asking. It requires the exact text `VERIFY <feature>` before any write. Missing or declined approval is logged as `SKIPPED`.
- The Settings page contains the same single-feature tests under a collapsed **Hardware Verification (Developer)** expander. Each button opens an explicit Yes/No approval dialog.
- The verifier requires a changed readback and a successful readback of the original value after restoration for `PASS`. A failed restoration is reported as `FAIL` with `CRITICAL` in the message.
- Results are appended as JSON Lines to `%LOCALAPPDATA%\\OpenVantage\\hardware-verification.jsonl`. Log write failure converts the result to `FAIL` because the requested audit record could not be saved.
- A synchronous vendor IOCTL cannot be cancelled by managed code. The verifier reports an 8 second response target but waits for a timed-out synchronous call to finish before attempting restoration; this avoids racing a restore against an in-flight write. A driver call that never returns cannot be safely recovered by this process.
- Always-On USB remains excluded from writes. Fn Lock is available only through the explicit developer verifier until a PASS is recorded. Unsupported and initially unreadable states are not written.

## Console entry point

The WPF project uses `OutputType=WinExe`, so launching its executable does not guarantee a console or inherited standard handles. The `OpenVantage.Cli` console host references the WPF assembly and calls the same public `CommandLine.Run` implementation and hardware backend. A root `dotnet build` builds both the GUI and `bin/<Configuration>/net10.0-windows/OpenVantage.Cli.exe`. The GUI's legacy argument path also attaches to the parent console when possible.

Use `OpenVantage.Cli.exe status`, `OpenVantage.Cli.exe verify --help`, or an existing command such as `OpenVantage.Cli.exe power balanced`. If standard input is redirected, `verify` prints the plan, records `SKIPPED`, and exits without waiting or writing. Interactive approval requires typing `VERIFY <feature>`.

## Verification performed for this harness change

- `dotnet build`: passed, zero warnings and errors.
- `dotnet run --project tests/HardwareVerificationChecks/HardwareVerificationChecks.csproj`: passed 7 mock checks covering read-only prepare, approval decline, write/readback/restore pass, unsupported state, initial read failure, write/readback mismatch, and critical restore failure.
- Read-only `OpenVantage.exe status`: passed on the target. It reported battery `68.0%`, 12 cycles, full charge capacity `64000 mWh`, `Balanced` power mode, `60 Hz`, brightness `69%`, Fn Lock raw `0x0000CBD0`, and live EnergyDrv data. No write verification command was run during this change.
- Console-host `verify --help`: passed with visible output. Console-host `status`: passed with visible output. Redirected-input `verify power` with `NO`: showed current state and proposed change, reported `SKIPPED`, and exited with code 2 without running a write. Legacy WPF-host `verify --help` also displayed help after attaching to the parent console.
- Actual writes on 21V0 remain unverified here except Conservation Mode, which remains marked verified only because `docs/SPEC.md` records the observed transition `0x10860200` ↔ `0x10860020`.

## Automated hardware verification dry-run — 2026-12-02

No hardware write was approved or executed. The noninteractive `verify` command was run once per feature, in the requested order; redirected input forced `SKIPPED` and did not wait for approval.

### Preflight

- Machine identity: Lenovo `21V0`, ThinkBook 14 G9 AHP; BIOS `SQCN26WW`, dated 2026-08-21.
- Read-only status succeeded before and after planning. Baseline was Power Mode `Balanced`, brightness `69%`, refresh `60 Hz` at `2880x1800`, keyboard backlight `Off` (state `0x00000001`, capability `0x00000005`), and Rapid Charge `Off` with GBMD `0x10860200` and capability bit `0x00020000` present.
- `%LOCALAPPDATA%\\OpenVantage\\settings.json` was absent; `AutomationEngine` therefore uses disabled AC/Battery profiles. The GUI process was running. Its periodic state refresh is read-only; automation has no configured write actions.
- `ACPIVPC`, `LenovoProcessManagement`, and `LenovoVantageService` were running; `LenovoFnAndFunctionKeys` was running. The vendor services may synchronize or change power-related state, so write contention cannot be ruled out. No service was stopped and no competing app state was changed.
- Each verifier path reads the original state, writes only after explicit approval, reads the requested state, then attempts to restore and read the original state. The CLI wrapper did not get past approval, so none of those write or restore calls ran.

### Planned individual changes and dry-run outcomes

| Order | Feature | Current | Proposed temporary value | Planned restore | Outcome |
| --- | --- | --- | --- | --- | --- |
| 1 | Windows Power Mode | Balanced | Performance | Balanced | SKIPPED — approval absent |
| 2 | Display Brightness | 69% | 70% | 69% | SKIPPED — approval absent |
| 3 | Display Refresh Rate | 60 Hz at 2880x1800 | 48 Hz | 60 Hz | SKIPPED — approval absent |
| 4 | Keyboard Backlight | Off | Low | Off | SKIPPED — approval absent |
| 5 | Rapid Charge | Off | On | Off | SKIPPED — approval absent |

Per-feature JSONL entries were appended to `%LOCALAPPDATA%\\OpenVantage\\hardware-verification.jsonl` at 2026-12-02 02:12 +09:00. Each is `Skipped` with message `User approval was not granted`; the `Observed` and `Restored` fields contain the unchanged baseline from dry-run, not post-write readbacks. They are not PASS results.

Before an actual run, obtain approval for the exact temporary values above. Because the Lenovo services and GUI were active during preflight, recheck they are still in the same state immediately before running; if the GUI or AC/Battery automation is enabled, or any feature baseline changes, abort and prepare a new plan. A failure or critical restoration error must stop the remaining sequence.

## Explicitly approved hardware run — 2026-12-02

The user explicitly approved the five dry-run values and the fixed order. The new `verify-sequence --approved-this-run` path rechecked machine/BIOS, automation, GUI/service state, and all five current states before the first write. All baselines and proposed values matched. Automation was disabled; the GUI and Lenovo services remained active and were monitored. The sequence stopped at the first failure as required.

| Order | Feature | Before | Requested | Post-write readback | Restore readback | Result |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | Windows Power Mode | Balanced | Performance | Performance | Balanced | PASS |
| 2 | Display Brightness | 69% | 70% | Not read by verifier | Verifier readback failed | FAIL; critical restoration warning |
| 3 | Display Refresh Rate | 60 Hz | 48 Hz | Not attempted | Not attempted | SKIPPED; stopped after brightness failure |
| 4 | Keyboard Backlight | Off | Low | Not attempted | Not attempted | SKIPPED; stopped after brightness failure |
| 5 | Rapid Charge | Off | On | Not attempted | Not attempted | SKIPPED; stopped after brightness failure |

The Power Mode log records Performance readback followed by Balanced restoration readback. The brightness WMI call failed because the code used the `InvokeMethod(string, object[])` overload but expected a `ManagementBaseObject`; it returned no object, so both the set attempt and the restore attempt raised before the verifier could read back. The immediate independent read-only `status` query then showed the original baseline still present: Balanced, 69%, 60 Hz, backlight Off, and Rapid Charge Off. This independent observation is recorded as evidence that state was unchanged after the abort, but it does not change the brightness result from FAIL because the requested 70% readback and in-flow restoration readback were not obtained.

`Hardware/DisplayControl.cs` now uses the named-parameter `InvokeMethod` overload for `WmiSetBrightness` (`Timeout` and `Brightness`) and reads `ReturnValue` from its output object. This correction compiled and passed the hardware-free mock suite, but was not exercised on the hardware after the sequence failure. No subsequent hardware writes were run. The three later features remain unverified in this approved run; a new explicit authorization is required before retrying brightness or continuing the sequence.

The execution log is `%LOCALAPPDATA%\\OpenVantage\\hardware-verification.jsonl`: Power Mode PASS at 2026-12-02 02:24:31 +09:00 and Brightness FAIL at 02:24:31 +09:00. The three aborted feature plans are described here but have no execution records for this run; their earlier 02:12 dry-run entries are SKIPPED planning records only.

After the abort, read-only `OpenVantage.Cli.exe status` confirmed the original values remained visible: Power Mode Balanced, brightness 69%, refresh 60 Hz, keyboard backlight state `0x00000001` (Off), Rapid Charge Off / GBMD `0x10860200`. No Fn Lock, Always-On USB, BIOS, driver, or other unapproved write was attempted.

## Follow-up approved hardware verification — 2026-12-02

The user approved the exact follow-up order and values: Brightness `69% -> 70% -> 69%`, Refresh Rate `60 Hz -> 48 Hz -> 60 Hz`, Keyboard Backlight `Off -> Low -> Off`, and Rapid Charge `Off -> On -> Off`. Power Mode was excluded because it had already passed.

Preflight confirmed Lenovo `21V0` / ThinkBook 14 G9 AHP and BIOS `SQCN26WW`. Automation settings were absent (automation disabled); the OpenVantage GUI and Lenovo control services were running. The read-only CLI status reported Brightness `34%`, Refresh Rate `60 Hz`, Keyboard Backlight `Off` (`0x00000001`), and Rapid Charge `Off` (`GBMD 0x10860200`). The approved brightness baseline was `69%`, so it no longer matched. Per the user's stop conditions, no hardware write was attempted and no later test was started.

| Order | Feature | Approved baseline | Live preflight | Write | Restore | Result |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | Brightness | 69% | 34% | Not attempted | Not applicable | INCONCLUSIVE — baseline drift; stopped |
| 2 | Refresh Rate | 60 Hz | Not rechecked for execution | Not attempted | Not applicable | SKIPPED — stopped after preflight mismatch |
| 3 | Keyboard Backlight | Off | Not rechecked for execution | Not attempted | Not applicable | SKIPPED — stopped after preflight mismatch |
| 4 | Rapid Charge | Off | Not rechecked for execution | Not attempted | Not applicable | SKIPPED — stopped after preflight mismatch |

A JSONL record was added for Brightness with the observed `34%`, approved request `70%`, and an explicit no-write reason. No records claiming a test or restoration were created for the later features. No hardware writes were performed during this follow-up. The previous Power Mode PASS remains unchanged. The corrected `WmiSetBrightness` path remains unverified on hardware because the changed baseline prevented a safe test.

## Dynamic verification baselines — 2026-12-02

Verification plans now read each feature when that feature starts and store that reading as the one-test restoration baseline. Immediately before the write, the verifier rereads the value and its safety context; any value/context drift stops without writing. A test never requires the state observed during an earlier test. The sequence command no longer pins stale values such as Balanced, 69%, or 60 Hz; it prepares each feature immediately before running it and still stops at the first non-PASS result.

- Display refresh plans use only refresh rates enumerated for the current resolution, choose the closest supported alternate, and guard the resolution through post-write and restoration readback.
- Brightness plans use the monitor's reported levels. On this device the WMI provider reports `Levels=101`, treated as its verified 0..100 level range. The candidate is the nearest supported value 1..5 points from the current brightness, bounded to 0..100; no candidate means the test is skipped.
- Keyboard backlight plans derive available levels from the EnergyDrv capability response and choose the nearest different supported level. The setter still performs its own capability check and status readback.
- Rapid Charge plans record GBMD, Conservation Mode, and AC state. The test is blocked as INCONCLUSIVE when Conservation Mode is active or AC is disconnected. AC and policy context are checked again before the write and after the transition.
- Real hardware verification paths validate `LENOVO 21V0` / BIOS `SQCN26WW` and refuse to run while AC/Battery automation is enabled. Mock adapters remain isolated from machine checks.

### Read-only plan check

No writes were authorized or executed during this change. The CLI was run with redirected input for each feature, so eligible plans ended as `SKIPPED` and were logged without writes. Current read-only values were brightness `0%`, refresh `60 Hz` at `2880x1800`, keyboard backlight `Off` (`state 0x00000001`, capability `0x00000005`), and Rapid Charge `Off` (`GBMD 0x10860200`). The machine was on battery, Conservation Mode was off, automation settings were absent, and target identity matched.

| Feature | Dynamic candidate | Restore value | Plan outcome |
| --- | --- | --- | --- |
| Brightness | 1% | 0% | SKIPPED — redirected input; plan supported |
| Refresh Rate | 48 Hz | 60 Hz at 2880x1800 | SKIPPED — redirected input; plan supported |
| Keyboard Backlight | Low | Off | SKIPPED — redirected input; plan supported |
| Rapid Charge | On (opposite of Off) | Off | INCONCLUSIVE — requires AC; no write |

The JSONL file contains these no-write planning outcomes. Existing prior PASS/FAIL records were not modified. Hardware writes remain unverified for the new dynamic plans; an explicit approval is still required to execute them.

### Mock checks added

Mock coverage now includes a fresh baseline after an earlier state change, state drift between prepare and write, display-context drift, brightness minimum/maximum selection, no supported alternate, nearest capability-reported backlight step, blocked Rapid Charge candidate logging without a write, and failed restoration readback. The existing unsupported, unreadable, write mismatch, approval decline, and successful restore cases remain covered. All 16 hardware-free checks passed.

## Hardware control expansion — 2026-12-02

### Control readiness

| Feature | State | Interface / evidence | User control |
| --- | --- | --- | --- |
| Conservation Mode | Verified | 21V0 GBMD bit 5; prior observed ON/OFF transitions in `docs/SPEC.md` | Existing UI and CLI |
| Rapid Charge | WriteImplemented | 21V0 GBMD capability/state bits and existing `SBMC` setter/readback | Existing UI and CLI; this change did not exercise it |
| Windows Power Mode | Verified | `powrprof.dll` overlay scheme; prior dynamic verification PASS | Existing UI and CLI |
| Brightness | WriteImplemented | `root\WMI` WmiSetBrightness; last run failed before observing transition; corrected overload not yet hardware tested | Existing UI and CLI |
| Refresh Rate | WriteImplemented | Enumerated current-resolution modes and `ChangeDisplaySettingsEx`; no write test in this change | Existing UI and CLI |
| Keyboard Backlight | WriteImplemented | 21V0 capability/current state and set command on `0x83102144`; not yet passed independent hardware verifier | Existing UI and CLI |
| Fn Lock | WriteImplemented but failed verification | Installed Lenovo IL: `0x831020E8`, uint32 command `0x0E` OFF / `0x0F` ON; input `2` status, capability bit 9 and enabled bit 10. Failed On response echoed `0x0F`, state remained Off. | Developer verifier only; UI and direct CLI remain gated |
| Always-On USB | Verified write on 21V0 | `0x831020E8`, input DWORD `2`, `0x0A` ON / `0x0B` OFF; PASS Enabled `0x0000CBD0` -> Disabled `0x0000CB50` -> Enabled `0x0000CBD0` | Controls enabled after 2026-12-04 approved round trip |
| Touchpad | Read-only status | Prior PnP toggle failed twice. Touchpad PnP toggle retired; EnergyDrv C0 contract remains unverified. | Read-only; no setter |
| Camera privacy | ReadOnly | `0x831020C4` info `0x07` read confirmed. No verified 21V0 software power/privacy setter; a physical shutter remains physical | Read-only |
| Lenovo ITS / Thermal | Verified write on 21V0 | SCM controls 163/164/165; PASS Intelligent (raw 0; capability `0x1A`; dispatcher `0x2001`) -> BatterySaving (raw 1; same capability/dispatcher) -> Intelligent (raw 0) | 2026-12-04 approved non-elevated round trip; Windows Power Mode remains separate |
| Backlight Auto / timeout | Unknown | Installed Lenovo addin contains auto-dim/reserve methods, but the private service contract and 21V0 support/readback are not established | Not exposed |
| Charge threshold / Night Charge | Unknown | `IdeaBatteryAgent.dll` contains native charging/night-charge methods, but no verified callable interface, target capability result, or parameter contract was established | Not exposed |

### Local Lenovo inspection and public references

- Read-only reflection and IL inspection was performed against the installed `IdeaNotebookAddin.dll` and `PowerBattery.dll` from Lenovo Vantage Service 5.1.2610.82 / IdeaNotebookAddin 1.0.13.151. No Lenovo method was invoked and no binary was modified. The Fn Lock setter body maps the XML Boolean `False` to `0x0E` and `True` to `0x0F`, passes uint32 input/output to `0x831020E8`, and checks capability bit `0x200` plus state bit `0x400`. This reverses the old note's command labels; `docs/hardware-notes.md` now reflects the installed implementation.
- The installed addin exposes USB Charging and ITS service methods, but they depend on private Lenovo service/native code. Their existence is not treated as a supported direct API or proof that a guessed IOCTL is safe.
- Windows camera privacy is a separate OS access policy from Lenovo's camera status. Microsoft documents [camera privacy access](https://learn.microsoft.com/en-us/windows/apps/develop/camera/camera-privacy-setting) and says `KSPROPERTY_CAMERACONTROL_PRIVACY` Set is disallowed on Windows 11 ([driver property](https://learn.microsoft.com/en-us/windows-hardware/drivers/stream/ksproperty-cameracontrol-privacy)); no software write is added as a substitute for a physical shutter.
- Windows Configuration Manager can [disable/enable a PnP devnode](https://learn.microsoft.com/en-us/windows/win32/api/cfgmgr32/nf-cfgmgr32-cm_disable_devnode), but that changes the device's OS PnP state, does not establish Lenovo ACPI semantics, and may require permissions or a recovery route outside this app. It was not used as a Touchpad toggle.
- Linux `ideapad-laptop` source documents generic touchpad, Fn Lock, camera power, USB charging and platform-profile attributes, but these are kernel-mediated ACPI methods and do not establish the Windows `21V0` EnergyDrv payload ([kernel driver](https://codebrowser.dev/linux/linux/drivers/platform/x86/lenovo/ideapad-laptop.c.html), [ABI](https://git.zx2c4.com/linux-rng/tree/Documentation/ABI/testing/sysfs-platform-ideapad-laptop)).
- [OpenLenovoSettings](https://github.com/dantmnf/OpenLenovoSettings) targets consumer IdeaPad/Yoga/XiaoXin compatibility and lists USB/Fn Lock support without proving the `21V0` Windows contract. [KeyboardBacklightForLenovo](https://github.com/SaltwaterC/KeyboardBacklightForLenovo) says EnergyDrv is undocumented/model-dependent and lists ThinkBook 14 G2 ARE, not 21V0; it is MIT licensed. [Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit/LenovoLegionToolkit) is GPL-3.0 and Legion-focused; its documentation distinguishes Windows Power Mode from Legion thermal modes. No external source code was copied into OpenVantage.

No hardware write was run for Fn Lock, touchpad, camera, keyboard auto mode, charge thresholds, or Night Charge. Fn Lock actual verification must be performed through `verify fnlock`; UI/CLI state-changing paths remain gated until that test logs PASS with restored readback.

The installed-target read-only check after implementation reported BIOS `SQCN26WW`, Fn Lock `Off` / raw `0x0000CBD0` (capability bit 9 present, state bit 10 clear), Rapid Charge `Off`, Conservation Mode `Off`, and AC connected. `verify fnlock` printed the plan `Off -> On -> restore Off`; redirected input returned `SKIPPED` and performed no write. `fnlock on` was not run.

The final read-only `status` check reported BIOS `SQCN26WW`, Balanced power mode, 60 Hz, brightness 9%, Fn Lock Off (`0x0000CBD0`), Rapid Charge Off, Conservation Mode Off, and AC connected/charging. A redirected-input `verify rapid` showed `Off -> On -> restore Off` and returned SKIPPED without a write. The direct `fnlock on` command was exercised only to confirm the verification gate; it refused before the IOCTL because no Fn Lock PASS record exists.

## Additional verification records — 2026-12-02

The read-only review of `%LOCALAPPDATA%\OpenVantage\hardware-verification.jsonl` found these additional outcomes:

| Timestamp (+09:00) | Feature | Result and recorded evidence |
| --- | --- | --- |
| 13:50:09 | Fn Lock | FAIL. Command response `0x0000000F`, `bytesReturned=4`; last raw state remained `0x0000CBD0` and restoration confirmed `0x0000CBD0` (Off). |
| 13:50:16 | Touchpad | FAIL. `HID\ELAN06FA&COL03\4&58D0B36&0&0002` remained Enabled; `Operation is not valid due to the current state of the object`. |
| 15:01:08 | Touchpad | FAIL. Same device remained Enabled with the same error. |

Touchpad control is implemented in `Hardware/TouchpadControl.cs` and gated behind `verify touchpad`; both real-device runs failed, so no normal UI/CLI toggle is available. For Always-On USB, static analysis in `docs/research/always-on-usb.md` identifies `0x831020E8` with input byte `2`, capability bit 6, state bit 7, and candidate write bytes `0x0A`/`0x0B`. This supersedes the earlier `0x831020F8` candidate note. The finding is not a 21V0 write verification; stage read-only status/observation before any write test, and keep the write unexposed.

Build passed with zero warnings/errors and 19 hardware-free mock checks passed. The previous Power Mode, brightness, refresh and backlight implementations were not modified by this expansion.

## Explicit hardware verification run — 2026-12-02

The user approved Fn Lock, Brightness, Refresh Rate, Keyboard Backlight, and Rapid Charge in that order. The sequence preflight confirmed Lenovo `21V0` / BIOS `SQCN26WW`, disabled automation, unchanged running Lenovo service state, and a running GUI with read-only periodic refresh. Read-only status immediately before the sequence showed AC connected, Conservation Mode Off, Rapid Charge Off, Power Mode Balanced, brightness 9%, refresh 60 Hz, backlight Off, and Fn Lock Off.

| Order | Feature | Before | Requested | Write readback | Restore readback | Result |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | Fn Lock | Off (`0x0000CBD0`) | On | Off (`0x0000CBD0`); requested bit did not change | Off (`0x0000CBD0`) | FAIL; original state confirmed |
| 2 | Brightness | 9% | Not run | Not run | Not run | Not run; sequence stopped |
| 3 | Refresh Rate | 60 Hz (`2880x1800`) | Not run | Not run | Not run | Not run; sequence stopped |
| 4 | Keyboard Backlight | Off | Not run | Not run | Not run | Not run; sequence stopped |
| 5 | Rapid Charge | Off (AC connected; Conservation Off) | Not run | Not run | Not run | Not run; sequence stopped |

The verifier's 2026-12-02 07:38:34 +09:00 JSONL record is `Fail`, with `Original=Off (raw 0x0000CBD0)`, `Requested=On`, `Observed=Not read`, `Restored=Off (raw 0x0000CBD0)`, and message `Fn Lock readback did not confirm On; last raw state 0x0000CBD0.` The subsequent read-only `fnlock status` and `status` both confirmed Fn Lock Off. The sequence stopped immediately after this failed write/readback; none of the other four approved tests wrote hardware.

Because there is no Fn Lock PASS record, the general Device UI toggle and direct `fnlock on|off` CLI remain gated. The physical Fn-row behavior and any indicator behavior were not tested. The setter contract derived from installed Lenovo IL (uint32 `0x0F` to enable, `0x0E` to disable) is not validated by the observed 21V0 result; do not retry or alter the payload without new read-only contract evidence. The earlier five-feature JSONL dry-run entries remain SKIPPED and are not results from this run.

Brightness, Refresh Rate, Keyboard Backlight, and Rapid Charge were not tested in that first sequence. No USB, Touchpad, Camera, Thermal Mode, or other unverified command was executed.

## Independent feature verification — 2026-12-02

The user separately approved Brightness, Refresh Rate, Keyboard Backlight, and Rapid Charge with dynamic baselines and per-feature restoration. The first brightness attempt changed 9% to 8%, but `WmiSetBrightness` returned no output object and the immediate restore readback was not confirmed; the sequence stopped. A following read-only status showed 9%. A second bounded-readback attempt found telemetry stale at 8% during restore, so it also stopped before later writes. `SetBrightness` now polls the actual `CurrentBrightness` value for up to two seconds. A null WMI output is accepted only when readback reaches the requested value.

| Feature | Baseline | Temporary value | Temporary readback | Restored readback | Result |
| --- | --- | --- | --- | --- | --- |
| Brightness | 9% | 8% | 8% | 9% | PASS |
| Refresh Rate | 60 Hz at 2880x1800 | 48 Hz | 48 Hz at 2880x1800 | 60 Hz at 2880x1800 | PASS |
| Keyboard Backlight | Off (`0x00000001`) | Low | Low (`0x00000003`) | Off (`0x00000001`) | PASS |
| Rapid Charge | Off (`GBMD 0x10860200`; AC connected; Conservation Off) | On | On (`GBMD 0x10860204`) | Off (`GBMD 0x10860200`) | PASS |

The passing JSONL records were appended at 2026-12-02 07:56:20 +09:00 to `%LOCALAPPDATA%\\OpenVantage\\hardware-verification.jsonl`. Two earlier Brightness records remain FAIL and are not overwritten; the later Brightness PASS record contains the requested-state and restore readbacks. Final read-only status showed Brightness 9%, Refresh Rate 60 Hz, Keyboard Backlight Off, Rapid Charge Off, AC connected, and Conservation Off.

The approved sequence now contains only these four features. A feature-local unsupported or blocked precondition is logged and skipped. A write mismatch can be isolated only if a supported read confirms the baseline, restoration readback matches it, and the error describes a state/readback mismatch. IOCTL errors, timeouts, unreadable state, context drift, or restoration failure stop the sequence. Mock coverage was extended for recording post-failure and restoration reads. Build passed with zero warnings/errors; 20 hardware-free checks passed.

### Fn Lock failure analysis (no retry)

Reflection against `IdeaNotebookAddin.dll` 1.0.13.151 (SHA-256 `46890e2e04f86c76dc0b930985d0a0873f2527bc1d4895dc8d5b323c152a46c2`, MVID `e1d227b5-10b1-4c0c-bf89-8058de49c00c`) resolved `0x040002C9`=`KeyboardHandler.keyboard`, `0x0600008C`=`IKeyboard.GetFnLockStatus`, and `0x0600008E`=`IKeyboard.SetFnLockStatus`. The wrapper IL is `ldsfld; callvirt; ret` (setter also loads its Boolean argument). Implementations are `IdeaNotebookAgent.GetFnLockStatus` (`0x06000067`) and `SetFnLockStatus` (`0x06000069`). Getter loads `lnvVpcHandle`, E8 (`0x831020E8`), and `uint32` input/output locals into `NativeHelper.DoDeviceIoControl<UInt32,UInt32>`; setter uses the same four-byte request and response types, chooses `0x0E` when false and `0x0F` when true, checks capability/state, then polls the state bit up to 10 times with 50 ms sleeps. Thus the failed OpenVantage `0x0F` had neither wrong width nor wrong polarity relative to Lenovo. The command response echo does not establish that the driver changed the state; the final native-helper implementation and AcpiVpc command handler mapping remain unresolved. No hardware command was sent in Phase 3.

The live `sc.exe sdshow LenovoProcessManagement` DACL is `D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)`. The `IU` and `SU` tokens decode as `CC|LC|SW|LO|CR|RC`; both include `CR` (`SERVICE_USER_DEFINED_CONTROL`, `0x0100`). The DACL therefore permits an interactive non-elevated client to request `SERVICE_USER_DEFINED_CONTROL | SERVICE_QUERY_STATUS` and send custom controls. The read path and gated `verify thermal` implementation are in Phase 3; live mode change, readback, and restoration have not been verified. Current PowerSlider values and raw-to-enum mapping are listed in the readiness table above.

- Lenovo IL sends a 4-byte uint32 command input (`0x0F` ON / `0x0E` OFF) and uses a 4-byte output; status reads use uint32 input `2` and a 4-byte output. The matching command width and polarity rule out those fields as the cause of the failed transition.
- The failed attempt reached the polling loop, so `DeviceIoControl` reported success and at least four returned bytes; the prior implementation discarded the exact count and response value, which cannot be reconstructed. No Win32 error code exists for a successful call. The state read remained `0x0000CBD0` through 10 polls at 50 ms and a final read on a new handle. The setter now retains the response DWORD and byte count in any future failure detail, without changing the payload or issuing another command.
- The implementation reads initial state on one handle, opens another for the command and polls, then uses a new handle for the final diagnostic read. No call is made to `LenovoProcessManagement`, `LenovoVantageService`, or `LenovoFnAndFunctionKeys`; no service dependency or initialization prerequisite is evidenced. The output returned by the command should be captured on any future authorized diagnostic run, but the command must not be retried solely to obtain it.
- A safe physical-key observation can sample the read-only `in=2` status before and after the user presses the physical Fn shortcut. No physical key or indicator test was performed. Fn Lock remains WriteImplemented but gated in general UI/CLI because it has no PASS record.

### Expansion blockers

No hardware write was performed in this Phase 3 read-only research. USB gated verification and Thermal gated verification await their explicitly planned live runs; Touchpad remains read-only. The Fn Lock command is transport-accepted but the cause of the missing state transition remains downstream of the managed Lenovo caller. Windows Power Mode stays distinct from Lenovo Thermal Mode.


## Approved Always-On USB and Thermal/ITS verification — 2026-12-04

Both approved verifier runs completed on ThinkBook 14 G9 AHP (21V0, BIOS SQCN26WW) as a non-elevated user and recorded Pass with exit code 0. Always-On USB used EnergyDrv  x831020E8, DWORD input 2, with capability bit 6 and state bit 7; the run changed Enabled ( x0000CBD0) to Disabled ( x0000CB50) and restored Enabled ( x0000CBD0). The exact JSONL timestamp is 2026-12-04T23:20:49.0574692+09:00.

Lenovo Thermal / ITS used LenovoProcessManagement ControlService (163 Intelligent / 164 BatterySaving / 165 ExtremePerformance) with PowerSlider readback; it changed Intelligent (raw 0, capability  x1A, dispatcher  x2001) to BatterySaving (raw 1, capability  x1A, dispatcher  x2001) and restored Intelligent (raw 0, capability  x1A, dispatcher  x2001). The exact JSONL timestamp is 2026-12-04T23:21:51.6812232+09:00. Both records have empty Message; the Bios field is empty in the log, while target identity was confirmed as 21V0 / SQCN26WW for this verification session.
