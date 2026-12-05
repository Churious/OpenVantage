# OpenVantage — Widget Redesign, System Integration & Production Readiness 완료 보고서

작성일: 2026-12-05  
대상 하드웨어: Lenovo ThinkBook 14 G9 AHP (`21V0`, BIOS `SQCN26WW`, Windows 11 Build `26200`)  
실행 방식: 무인 자율 실행 (`/goal`), 무인 안전 제한 100% 준수 (하드웨어 쓰기, 서비스 중지/변경, Explorer 재시작, 호스트 자동 시작 등록, 원격 Git push 일체 미실행)

---

## 1. 상태 분류 기준 및 구현 현황 총괄

| 영역 / 기능 | 상태 | 근거 및 비고 |
| --- | --- | --- |
| **Desktop Overlay (가로/세로/초소형, 28-36 DIP, 드래그/스냅/잠금/클릭통과/전체화면 숨김)** | 구현 완료, 실물 검증 필요 | `DesktopWidgetWindow.xaml/.cs`, `UI/MonitorHelper.cs` 구현; 오프스크린 Light/Dark/200% DPI PNG 렌더링 및 단위 테스트 PASS; 실제 멀티모니터·전체화면 앱 인터랙션은 수동 체크리스트 분리 |
| **Taskbar Monitor (비인젝션 작업 표시줄 정렬 오버레이 + 공식 트레이 폴백)** | 구현 완료, 실물 검증 필요 | `TaskbarMonitorWindow.xaml/.cs`, `docs/research/taskbar-integration.md` 기반 물리 픽셀 갭 배치 구현; Light/Dark 렌더링 및 갭 계산 단위 테스트 PASS; 실제 Explorer 재시작/자동 숨김/혼잡 작업 표시줄은 수동 체크리스트 분리 |
| **Quick Panel (공통 제어 패널, 348 DIP Fluent, 고정 모드, 쓰기 잠금/롤백)** | 구현 완료, 실물 검증 필요 | `FlyoutWindow.xaml/.cs` 전면 재설계; Light/Dark PNG 렌더링·OneWay 바인딩·팝업 앵커 클램프 테스트 PASS; 실제 외부 클릭/ESC/고정 조작은 수동 확인 |
| **위젯 관리 페이지 (`Widgets` 탭 + 실시간 미리보기 + 설정 v1 마이그레이션)** | 구현 및 검증 완료 | `MainWindow.xaml/.cs`, `State/WidgetSettings.cs` 구현; 스키마 v1 라운드트립/정규화/초기화/동적 주기 테스트 및 0경고 빌드 PASS |
| **공통 상태 서비스 (`AppState` 컨슈머 리스, 타임아웃, 오류 격리, 스냅샷, staleness)** | 구현 및 검증 완료 | `State/AppState.cs` 통합, `MainWindow`/`Overlay`/`Taskbar`/`QuickPanel`/`Tray` 중복 타이머 제거, `cfgmgr32.dll` 터치패드 조회 전환으로 warm CLI `692 ms -> 349 ms` |
| **EnergyDrv 이벤트 구독 (`0x831020D4`)** | 차단됨 (안전 폴백 구현 완료) | `docs/research/energydrv-events.md` 정적 분석 결과 공유 전역 테이블 변이 및 파괴적 비트 초기화 확인(`CONTRACT_INCOMPLETE_USE_FALLBACK`); `Hardware/EnergyDrvEventMonitor.cs`에서 OS 전원/복귀/디스플레이 이벤트 + 적응형 폴링으로 안전 구현 |
| **글로벌 진단 로거 (`%LOCALAPPDATA%\OpenVantage\app.log`)** | 구현 및 검증 완료 | `State/AppLogger.cs` + `App.xaml.cs` 글로벌 예외 훅 + `Settings` 진단 내보내기; 로테이션/스팸 억제/PII 마스킹/오류 내성 단위 테스트 PASS |
| **CLI `status --json` (스키마 v1)** | 구현 및 검증 완료 | `Cli/CommandLine.cs`; 실기 읽기 전용 실행 `EXIT=0` (`418 ms`), 순수 JSON 파싱, `schemaVersion=1`, `capabilities=13`, `errors=0`, 단위 테스트 PASS |
| **Capability Registry 중앙화 (6단계 상태, 모델 스코프)** | 구현 및 검증 완료 | `State/CapabilityRegistry.cs`; 6단계 상태 및 비-21V0 모델 쓰기 차단 단위 테스트 PASS |
| **배터리 상세 정보 (`BatteryStaticData`) & 이동 평균 전력/예상 시간** | 구현 및 검증 완료 | `Hardware/BatteryWmi.cs` (`Sunwoda / L25D4PE1 / 64,000 mWh / Li-ion` 실기 확인, `0xFFFFFFFF` 센티널 차단), `State/BatteryPowerEstimator.cs` (보존 모드 ETA 억제, AC 전환 시 버퍼 초기화, 3표본 미만 보류) 단위 테스트 PASS |
| **충전 어댑터 정격 전력 (`0x8310215C`) 및 배터리 온도** | 미지원 | `docs/research/adapter-battery-details.md`: `PowerBattery.GetAdapterWattage`는 `-1` 스텁, `0x8310215C` 실기 `ERROR_FILE_NOT_FOUND(2)`, `BatteryTemperature` 인스턴스 0개 → 가짜 값 없이 정직하게 미지원 표기 |
| **Updates 탭 (업데이트 필요만 보기, 상태 필터, 정렬, 검색)** | 구현 및 검증 완료 | `MainWindow.xaml/.cs` `FilterAndSortUpdates` 순수 함수 및 UI 툴바 구현 + 전 조합 단위 테스트 PASS |
| **메인 UI 일관성 점검 & XAML `OneWay` 바인딩 전수 감사** | 구현 및 검증 완료 | 4개 창(`MainWindow`, `DesktopWidgetWindow`, `TaskbarMonitorWindow`, `FlyoutWindow`) 전수 `Mode=OneWay` 감사 + 이모지 0건 자동 검증 PASS |
| **설치 및 배포 (`publish.ps1`, `install-local.ps1`, `uninstall-local.ps1`, `DEPLOYMENT.md`)** | 구현 및 검증 완료 (호스트 미설치) | `scripts/publish.ps1 -SkipBinReleaseSync` 실제 실행 및 SHA-256 검증 PASS; 설치/제거 스크립트 AST 검증 완료(무인 제약에 따라 호스트 미실행) |
| **P3 잔여 기능 6종 정적 역분석** | 정적 분석 완료 | `docs/research/p3-remaining-features.md` 완료 (아래 7절 참조) |

---

## 2. 변경 및 신규 생성 주요 파일

- **신규 상태/진단/아키텍처**:
  - `State/AppLogger.cs`, `State/CapabilityRegistry.cs`, `State/BatteryPowerEstimator.cs`, `State/WidgetSettings.cs`
  - `Hardware/EnergyDrvEventMonitor.cs`, `UI/MonitorHelper.cs`
  - `TaskbarMonitorWindow.xaml`, `TaskbarMonitorWindow.xaml.cs`
- **전면 개편/통합**:
  - `State/AppState.cs`, `Hardware/BatteryWmi.cs`, `Hardware/TouchpadControl.cs` (`cfgmgr32.dll` 전환)
  - `DesktopWidgetWindow.xaml`, `DesktopWidgetWindow.xaml.cs`
  - `FlyoutWindow.xaml`, `FlyoutWindow.xaml.cs`
  - `MainWindow.xaml`, `MainWindow.xaml.cs` (`Widgets` 탭 + 라이브 미리보기 + `Updates` 필터/정렬/검색 + 진단 내보내기)
  - `App.xaml`, `App.xaml.cs`, `UI/WindowChrome.cs`, `Cli/CommandLine.cs` (`status --json`)
- **배포/테스트/문서**:
  - `scripts/publish.ps1`, `scripts/install-local.ps1`, `scripts/uninstall-local.ps1`
  - `tests/HardwareVerificationChecks/Program.cs` (299 단위 체크 + 36 오프스크린 렌더링 체크)
  - `docs/research/taskbar-integration.md`, `docs/research/energydrv-events.md`, `docs/research/adapter-battery-details.md`, `docs/research/p3-remaining-features.md`
  - `docs/DEPLOYMENT.md`, `docs/OVERHAUL-REPORT.md`, `docs/MANUAL-VERIFICATION-CHECKLIST.md`, `README.md`, `docs/SPEC.md`

---

## 3. 위젯 디자인 및 동작 설명

1. **Desktop Overlay (`DesktopWidgetWindow`)**:
   - 앱 제목·헤더·중첩 카드·불필요한 여백을 제거한 경량 Windows 11 Fluent 오버레이.
   - `Horizontal` (기본 ~32 DIP 높이, 탭/고정폭 숫자 `Tabular`), `Vertical` (행별 3px 진행 막대 포함), `Compact` (배터리 % + 전력 W 중심) 3종 레이아웃 지원.
   - 드래그 이동(4 DIP 임계값으로 클릭과 구분), 화면 가장자리 스냅, 위치 잠금, `WS_EX_TRANSPARENT` 클릭 통과(트레이 메뉴 `오버레이 클릭 통과 해제` 및 `Widgets` 탭 해제 경로 상시 보장), 전체 화면 자동 숨김, 클릭 시 Quick Panel 앵커 호출, 호버 요약 툴팁, 멀티 모니터/DPI 복구.
2. **Taskbar Monitor (`TaskbarMonitorWindow`)**:
   - Explorer 인젝션·`SetParent`·바이너리 패치 없이 `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` + `WM_MOUSEACTIVATE -> MA_NOACTIVATE` 독립 창으로 작업 표시줄 빈 영역을 물리 픽셀 단위로 계산해 배치.
   - 투명 배경·무테두리로 라이트/다크 작업 표시줄에 자연스럽게 동화되며, `ABS_AUTOHIDE`·전체 화면·안전 갭 미확보 시 즉시 숨기고 공식 트레이 아이콘으로 폴백(UI에 폴백 상태를 정직하게 표시).
   - `TaskbarCreated` 브로드캐스트 수신 시 지연 재탐색으로 Explorer 재시작 자동 복구.
3. **Quick Panel (`FlyoutWindow`)**:
   - 348 DIP 너비, 콘텐츠 기반 자동 높이, 라이트/다크 Fluent 2 스타일, 호출 위젯/트레이 기준 모니터 작업 영역 내 앵커 배치.
   - 검증 완료된 8종 하드웨어 제어만 활성 컨트롤로 제공하며 Windows 전원 모드와 Lenovo 성능 모드(ITS)를 명확히 분리. 외부 클릭/ESC 닫기, 고정 모드, 쓰기 진행 중 중복 입력 방지(`IsBusyWriting`), 실패 시 상태 복구 및 오류 배너 표시.

---

## 4. UI 오프스크린 렌더링 검증 결과

단일 STA 스레드에서 실제 WPF `App.xaml` 리소스·테마 브러시·실기 `21V0` 읽기 전용 스냅샷을 적용해 `RenderTargetBitmap`으로 12개 PNG를 생성하고 모든 이미지를 직접 시각 검수했습니다 (클리핑·겹침·한글 깨짐·저대비 0건 확인).

렌더링 산출물: `HardwareVerificationChecks.exe --render-previews <outputDir>` 명령으로 동일하게 재생성할 수 있습니다.

| 파일명 | 해상도 | 크기 | 검수 결과 |
| --- | --- | ---: | --- |
| `overlay-horizontal-light.png` / `dark.png` | 264×62 px | 4.3 KB | 가로형 ~32 DIP 필, 고정폭 숫자, 라이트/다크 대비 양호 |
| `overlay-horizontal-200dpi.png` | 528×124 px | 10.3 KB | 192 DPI(200%) 선명한 벡터/텍스트 스케일링 확인 |
| `overlay-vertical-light.png` / `dark.png` | 212×153 px | 6.0 KB | 행별 3px 진행 막대 및 정렬 양호 |
| `overlay-compact-light.png` / `dark.png` | 130×60 px | 2.3 KB | 초소형 배터리+전력 필 확인 |
| `taskbar-monitor-light.png` / `dark.png` | 316×48 px | 4.1 KB | 48 DIP 라이트/다크 작업 표시줄 배경 합성 대비 양호 |
| `quick-panel-light.png` / `dark.png` | 380×538 px | 37.5 KB | 2×2 Fluent 타일, 밝기 슬라이더, 전원/ITS 분리, 클리핑 없음 |
| `tray-icons-grid.png` | 800×296 px | 13.5 KB | 0/42/82(충전)/80(보존)/100/기본 아이콘 1x·2x 라이트/다크 선명 |

---

## 5. 빌드 · 테스트 · 성능 측정 결과

### 빌드 및 테스트
- `dotnet build --nologo` (Debug): **경고 0 / 오류 0** (`OpenVantage`, `OpenVantage.Cli`)
- `dotnet build tests\HardwareVerificationChecks\HardwareVerificationChecks.csproj --nologo`: **경고 0 / 오류 0**
- `HardwareVerificationChecks.exe`: **299/299 PASS**
- `HardwareVerificationChecks.exe --render-previews ...`: **299 + 36 = 335/335 PASS**
- `scripts/publish.ps1 -SkipBinReleaseSync`: **성공** (초기 `Get-FileHash` 모듈 누락 버그 발견 및 `.NET SHA256` 직접 계산으로 수정 후 통과)

### 성능 측정 및 한계
| 측정 항목 | 개선 전 | 개선 후 | 비고 |
| --- | ---: | ---: | --- |
| Warm CLI `status` (텍스트) | 692 ms | **349 ms** | `TouchpadControl` WMI `Win32_PnPEntity` → `cfgmgr32.dll` 전환 (~50% 단축) |
| Warm CLI `status --json` | N/A | **418 ms** | 13개 capability 평가 + 순수 JSON 직렬화 포함 (`EXIT=0`, `errors=0`) |
| Cold 신규 빌드 직후 최초 실행 | ~49 s | ~48 s | Windows Defender가 방금 컴파일된 미서명 바이너리를 최초 1회 스캔하는 OS 비용으로 앱 내부 병목과 별개 |
| 유휴 타이머 구조 | 창별 개별 `DispatcherTimer` | **`AppState` 단일 컨슈머 리스** | 숨김 시 폴링 정지, 전원/정책별 동적 주기 (`PowerSaver`/`Balanced`/`Responsive`) |

*측정 한계*: 무인 안전 제한에 따라 호스트 데스크톱에서 신규 GUI 프로세스를 실행하지 않았으므로(사용자 기존 PID 42332 보존), 장시간 GUI 상주 CPU/핸들/배터리 소모 프로파일링은 수동 검증 체크리스트에서 실측해야 합니다.

---

## 6. 하드웨어 기능별 검증 수준 (`21V0` / `SQCN26WW`)

- **실기 쓰기/복원 검증 완료 (8종)**: 배터리 보존 모드, 급속 충전, Always-On USB (`0x831020E8`), Lenovo Thermal/ITS 모드 (`ControlService 163/164/165`), Windows 전원 모드 오버레이, 화면 주사율, 내장 밝기, 키보드 백라이트 (`Off`/`Low`/`High`).
- **읽기 전용 확인 (4종)**: 배터리 상세 (`Sunwoda / L25D4PE1 / 64,000 mWh / Li-ion` + 전압/전력/사이클), 터치패드 (`cfgmgr32.dll`), 카메라 (`0x831020C4` `0x07`), Fn Lock 읽기 비트 (`0x831020E8` `in=2` bit 10).
- **쓰기 실패 / 잠금 (1종)**: Fn Lock (`0x831020E8` `0x0F` 전송 시 `SQCN26WW` 펌웨어 `SALS`가 상태 미변경).
- **미지원 확정 (8종)**: 어댑터 정격 와트 (`0x8310215C`), 배터리 온도, 키보드 백라이트 Auto 모드 (`levels == 2`), 배터리 게이지 리셋, 커스텀 팬 커브/팬 속도, CPU/GPU/RAM OC, dGPU MUX, Lenovo 계정/보증.

---

## 7. P3 정적 역분석 요약 (`docs/research/p3-remaining-features.md`)

1. **키보드 백라이트 Auto / Auto-Dim / Reserve**: Auto 모드는 `21V0` 미지원(`levels == 2`). Auto-Dim(`0x83102158`)·Reserve(`0x83102154`)는 불리언 토글 계약(`in=1` cap, `in=2` get, `0x13`/`0x03`) 정적 확인(초 단위 타임아웃 없음, `21V0` BIOS 지원 여부 미프로브).
2. **커스텀 충전 임계치 & Night Charge**: `BTMC`(`0x83102148`, `in=0x43`/`0x33`/`0x04`)와 `BNMC`(`0x83102150`, `in=0x13`/`0x11`/`0x14`) 계약 정적 확인(`21V0` BIOS 지원 여부 미프로브).
3. **Flip to Boot**: UEFI NVRAM `FBSWIF` / `{D743491E-F484-4952-A87D-8D5DD189B70C}` 정적 확인 — 읽기에도 `SeSystemEnvironmentPrivilege`(관리자 권한) 필수.
4. **Fn Lock**: `AcpiVpc.sys`가 `0x0F`를 ACPI `SALS(0x0F)`로 전달하며 `METHOD_BUFFERED` 특성상 입력값만 에코하고 `SQCN26WW` 펌웨어가 무시함; 대체 세터 없음(`IdeaKBDManagerAddin`은 ThinkPad 전용 `TPHKLOAD`/`rainbow.dll` 사용).
5. **터치패드 & 카메라 (`0x831020C0`)**: 설치된 모든 Lenovo 바이너리에서 `0x831020C0` 유저모드 송신자 0건 확인. `FnHotkeyUtility.exe`는 터치패드에 `SendInput(Ctrl+LWin+F24)`, 카메라에 DirectShow `IAMCameraControl(Property=8)` 사용.
6. **배터리 게이지 리셋**: `IdeaNotebook` 스택 내 참조·IOCTL 0건 (ThinkPad `PowerRpcClient` 전용) → `21V0` 미지원 확정.

---

## 8. 미완료 항목 · 차단 사유 · 알려진 주의사항

- **`bin\Release\net10.0-windows\OpenVantage.exe` 동기화 보류 (차단)**: 실행 당시 사용자의 기존 `OpenVantage` 프로세스(PID 42332)가 파일을 점유 중이어서 무인 제약상 강제 종료하지 않고 `publish.ps1 -SkipBinReleaseSync`로 `dist\OpenVantage-win-x64\`를 갱신했습니다. 깨어나신 뒤 기존 앱을 종료하고 `scripts\publish.ps1` 또는 `scripts\install-local.ps1`을 실행하면 시작 메뉴 바로가기까지 새 버전으로 교체됩니다.
- **Codex 워커 한도 도달**: Wave 2A 구현 완료 직후(00:53) Codex 사용량 한도(04:10 재개)에 도달해 Wave 3~6은 Gemini 4 Neon 병렬 서브에이전트로 중단 없이 완주했습니다.
- **미커밋 Git 변경 사항 보존**: 기존 스테이징/미커밋 작업과 사용자 설정(`%LOCALAPPDATA%\OpenVantage\`)을 삭제하거나 원격 push 하지 않았습니다.

---

## 9. 배포 산출물 경로 (`dist\OpenVantage-win-x64\`)

| 파일 | 크기 | SHA-256 |
| --- | ---: | --- |
| `dist\OpenVantage-win-x64\OpenVantage.exe` | 1,089,978 bytes | `dafc0400f8f019dae556d5baeb2df4f94bde959ba9608c5e04838dde63579fe2` |
| `dist\OpenVantage-win-x64\OpenVantage.Cli.exe` | 1,261,675 bytes | `1ef0f1d4059f0346ac421cdc62d6ed820cbd8908b436eb7b62ced3656324f369` |
| `dist\OpenVantage-win-x64\SHA256SUMS.txt` | — | 해시 매니페스트 포함 |
| `dist\OpenVantage-win-x64\install-local.ps1` / `uninstall-local.ps1` / `DEPLOYMENT.md` / `README.md` | — | 로컬 설치/제거 및 안내 문서 동봉 |

다음 수동 확인 절차는 [MANUAL-VERIFICATION-CHECKLIST.md](MANUAL-VERIFICATION-CHECKLIST.md)를 참조하세요.
