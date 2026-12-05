# OpenVantage Specification

Target hardware: Lenovo ThinkBook 14 G9 AHP (`21V0`, BIOS `SQCN26WW`)  
Runtime / UI: C# `.NET 10` (`net10.0-windows`) WPF · Official Fluent Theme (`ThemeMode="System"`) + Win32 DWM Mica  
Hardware backends: `\\.\EnergyDrv` (`AcpiVpc.sys`), `root\WMI` (Battery & Monitor Brightness), `powrprof.dll`, `user32.dll`, `cfgmgr32.dll`  
Privilege model: Non-elevated user mode by default (no UAC prompt required)

---

## 1. 현재 구현 (Implemented)

### 1.1 UI, 위젯 시스템 및 애플리케이션 구조
- **네이티브 Windows 11 메인 창 (`MainWindow`)**
  - 좌측 `NavigationView` 스타일 7개 메뉴: `Overview`, `Power & Battery`, `Display`, `Device`, `Widgets`, `Updates`, `Settings`
  - Windows 11 DWM Mica 배경, 시스템 Light/Dark 모드 및 강조색 자동 동기화 (`UI/WindowChrome.cs`)
  - 복합 폰트 스택(`Segoe UI Variable Text, Segoe UI, Malgun Gothic`)과 아이콘 전용 `Segoe Fluent Icons` 분리로 한글 깨짐 방지
  - 전 창(`MainWindow`, `FlyoutWindow`, `DesktopWidgetWindow`, `TaskbarMonitorWindow`) `Mode=OneWay` 바인딩 및 `Typography.NumeralAlignment="Tabular"` 적용
  - 제어 가능한 항목과 읽기 전용(`읽기 전용` 배지) 항목 명확히 구분
- **Desktop Overlay (`DesktopWidgetWindow`)**
  - 3가지 레이아웃: 가로형(약 32 DIP, 선택 항목에 따라 자동 폭 조절), 세로형(항목별 행 + 선택적 3 px 진행 막대), 초소형(배터리 잔량·전력 중심)
  - 항상 위 표시, 자유 드래그 이동, 화면 가장자리 스냅, 위치 잠금, 마우스 클릭 통과(`WS_EX_TRANSPARENT`), 전체 화면 프로그램 실행 시 자동 숨김, 클릭 시 공통 Quick Panel 표시, 호버 시 상세 툴팁, 멀티 모니터 및 Per-Monitor DPI 복구(`UI/MonitorHelper.cs`)
  - 클릭 통과 모드에서는 메인 앱(`Widgets` 탭) 및 트레이 우클릭 메뉴(`오버레이 클릭 통과 해제`)에서 항상 즉시 해제 가능
- **Taskbar Monitor (`TaskbarMonitorWindow`)**
  - 프로세스 인젝션이나 비공식 COM Shell Hook 없이 `Shell_TrayWnd` / `MSTaskListWClass` / `TrayNotifyWnd` 사이 안전 여백에 정렬되는 비침습적 작업 표시줄 모니터(물리 픽셀 위치 보정, 사용자 정의 항목·순서·컴팩트/상세 모드 지원)
  - 작업 표시줄 자동 숨김, 전체 화면 앱 실행, 또는 안전 여백 미확보 시 강제 겹침 없이 트레이 통합 폴백으로 자동 전환하고 실제 상태를 `Widgets` 탭에 표시
  - `TaskbarCreated` 메시지 수신 시 Explorer 재시작 후 트레이 아이콘 및 작업 표시줄 모니터 자동 복구
- **공통 Quick Panel (`FlyoutWindow`) & 시스템 트레이 (`App.xaml.cs`)**
  - 트레이 좌클릭, Desktop Overlay 클릭, Taskbar Monitor 클릭이 모두 동일한 348 DIP Fluent Quick Panel 호출
  - 검증된 제어 항목만 제공(보존 모드·급속 충전·Always-On USB·키보드 백라이트·밝기 슬라이더·Windows 전원 모드·Lenovo Thermal/ITS 모드), 핀 고정 모드, 외부 클릭/`Esc` 닫기, 쓰기 진행 중(`IsBusyWriting`) 중복 실행 방지 및 실패 시 롤백
  - 배터리 잔량·전력·CPU/RAM을 표시하는 고DPI(`GraphicsUnit.Pixel`) 트레이 아이콘 및 상세 툴팁
- **위젯 설정 및 실시간 프리뷰 (`MainWindow` `Widgets` 탭, `State/WidgetSettings.cs`)**
  - 레이아웃, 테마(시스템/라이트/다크), 투명도, 크기 배율, 스냅/잠금/클릭 통과/전체 화면 자동 숨김, 표시 항목 및 순서, Taskbar Monitor 설정, 갱신 주기를 실시간 프리뷰와 함께 구성
  - 버전 관리(`SchemaVersion=2`) JSON 저장 및 기존 `WidgetLeft`/`WidgetTop`/`ShowDesktopWidget` 설정 자동 마이그레이션, `기본값으로 재설정` 지원
- **통합 상태 관리, 역량 레지스트리 및 진단 로거 (`State/AppState.cs`, `State/CapabilityRegistry.cs`, `State/AppLogger.cs`)**
  - `MainWindow`, `FlyoutWindow`, `DesktopWidgetWindow`, `TaskbarMonitorWindow`, `Tray`가 단일 `AppState` 공유
  - 소비자 리스(`AcquireConsumer`) 기반 동적 폴링: 보이는 소비자(창/위젯)가 있을 때만 백그라운드 타이머 가동, 숨김 상태에서는 유휴 폴링 중지
  - `SemaphoreSlim` 직렬화, `CancellationToken` 취소, 2.5초 TTL 캐시, 부분 오류 격리(`IsDataStale`), 정적 시스템 정보 1회 캐싱
  - 6단계 상태 모델(`VerifiedReadWrite`, `VerifiedReadOnly`, `RequiresElevation`, `UnverifiedWrite`, `UnsupportedOnHardware`, `UnavailableTransient`) 기반 중앙 `CapabilityRegistry` (GUI·CLI·위젯 공유)
  - `%LOCALAPPDATA%\OpenVantage\app.log` 회전 진단 로거(1 MB × 3 파일) 및 설정 페이지 `진단 보고서 내보내기`
- **Windows 라이프사이클 및 CLI 공존 (`App.xaml.cs`, `Cli/CommandLine.cs`)**
  - `Mutex` + `EventWaitHandle` 싱글톤(중복 실행 시 기존 메인 창 활성화, 위젯 중복 생성 방지)
  - `PowerModeChanged` / `Resume` / `DisplaySettingsChanged` / `TaskbarCreated` 이벤트 대응(`Hardware/EnergyDrvEventMonitor.cs`), 포커스 탈취 방지(`SWP_NOACTIVATE`)
  - GUI 실행 중에도 CLI 인자 전달 시 별도 명령 실행 가능

### 1.2 하드웨어 제어 (Write + Readback)
| 기능 | 인터페이스 | 구현 상태 | 비고 |
| --- | --- | --- | --- |
| **배터리 보존 모드 (Conservation Mode)** | `\\.\EnergyDrv` `0x831020F8` (`0x03`/`0x05`) | 실기 왕복 검증 완료 | 쓰기 직후 `GBMD` bit 5 (`0x20`) readback 확인 (`0x10860020` ↔ `0x10860200`) |
| **급속 충전 (Rapid Charge)** | `\\.\EnergyDrv` `0x831020F8` (`0x07`/`0x08`) | 실기 왕복 검증 완료 | 2026-12-02 `0x10860200` → `0x10860204` → `0x10860200` readback |
| **전원 모드 (Power Mode)** | `powrprof.dll` Overlay Scheme | 실기 조회/구현 완료 | `최고 전원 효율` / `균형` / `최고 성능` (`LenovoProcessManagement`와 `Policy_FNSyncPowerMode=1`로 연동) |
| **화면 주사율 변경** | `user32.dll` `ChangeDisplaySettingsEx` | 실기 왕복 검증 완료 | 2026-12-02 `2880×1800`에서 60 → 48 → 60 Hz readback |
| **내장 디스플레이 밝기** | `root\WMI` `WmiMonitorBrightnessMethods` | 실기 왕복 검증 완료 | 2026-12-02 9 → 8 → 9%; WMI provider의 비동기 상태 갱신을 2초간 readback polling |
| **키보드 백라이트** | `\\.\EnergyDrv` `0x83102144` (`0x00023`/`0x10023`/`0x20023`) | 실기 왕복 검증 완료 | 2026-12-02 Off → Low (`0x1` → `0x3`) → Off readback |
| **Always-On USB** | `\\.\EnergyDrv` `0x831020E8`, input DWORD `2` (`0x0A` ON / `0x0B` OFF) | 실기 왕복 검증 완료 | 2026-12-04 Enabled (`0x0000CBD0`) → Disabled (`0x0000CB50`) → Enabled (`0x0000CBD0`) |
| **Lenovo Thermal / ITS Mode** | LenovoProcessManagement SCM `ControlService` (163/164/165) + PowerSlider readback | 실기 왕복 검증 완료 | 2026-12-04 Intelligent (raw 0; capability `0x1A`; dispatcher `0x2001`) → BatterySaving (raw 1; capability `0x1A`; dispatcher `0x2001`) → Intelligent (raw 0) |

### 1.3 실시간 텔레메트리 및 읽기 전용 조회
- **배터리 상세 및 전력 추정 (`Hardware/BatteryWmi.cs`, `State/BatteryPowerEstimator.cs`)**: 잔량(%), AC/충전 상태, 충전 사이클 수, 만충 용량(mWh), 설계 용량 및 수명(%), 전압(V), 실시간 충전/방전 전력(W), `BatteryStaticData` 명시적 프로젝션(`ManufactureName`, `DeviceName`, `DesignedCapacity`, `Capabilities`, `Chemistry` — `21V0` 기준 `Sunwoda / L25D4PE1 / 64,000 mWh / Li-ion`, 시리얼/고유 ID 미조회), `0xFFFFFFFF` 센티널 차단, 60초 이동 평균 전력 및 충·방전 예상 남은 시간(ETA, AC/배터리 전환 및 슬립 복귀 시 샘플 리셋)
- **시스템 리소스 (`Hardware/SystemTelemetry.cs`)**: Win32 `GetSystemTimes` 기반 CPU %, `GlobalMemoryStatusEx` 기반 RAM 사용량, `DriveInfo` 기반 시스템 드라이브 잔여 용량
- **하드웨어 상태**: 터치패드는 느린 WMI `Win32_PnPEntity` 대신 Win32 `cfgmgr32.dll` 기반 즉시 읽기 전용 조회만 유지한다. 카메라는 EnergyDrv `0x831020C4` `0x07` 읽기 전용. Fn Lock은 읽기 전용(`0x831020E8` `in=2` bit 10)이며, `AcpiVpc.sys`가 `0x0F`를 `SALS`로 직접 전달하고 `SQCN26WW` 펌웨어가 무시하는 원인이 규명되어 일반 UI/CLI 쓰기는 잠금 유지.

### 1.4 자동화, 설정 및 CLI
- **전원 자동화 (`Hardware/AutomationEngine.cs`)**: `SystemEvents.PowerModeChanged` 감지 시 AC / 배터리별 주사율·전원 모드·키보드 백라이트·Lenovo Thermal Mode (ITS) 자동 적용 (`%LOCALAPPDATA%\OpenVantage\settings.json` 저장)
- **시작 설정**: Windows 시작 시 자동 실행(`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`), 트레이로 최소화 시작(`HKCU\Software\OpenVantage`)
- **업데이트 연동**: 설치된 `Lenovo System Update` (`C:\Program Files (x86)\Lenovo\System Update\tvsu.exe`) 실행 버튼
- **CLI 명령어 (`Cli/CommandLine.cs`)**:
  - `status` / `status --json` (Schema v1: 시스템·배터리·전원·디스플레이·하드웨어·13개 중앙 `capabilities`·서브시스템별 `errors`를 순수 JSON으로 stdout 출력, 종료 코드 `0`=정상 / `4`=부분 조회 실패 / `1`=오류)
  - `conservation on|off`
  - `rapid on|off`
  - `power battery|balanced|performance`
  - `refresh <hz>`
  - `brightness <0-100>`
  - `backlight off|low|high`
  - `usb status|on|off`
  - `thermal status|intelligent|battery|performance`
  - `watch-e8 [seconds]`
  - `touchpad status`
  - `fnlock status|on|off` (쓰기는 `verify fnlock` PASS 이후 활성화)

### 1.5 업데이트 및 하드웨어 진단
- **Lenovo 업데이트 (`Hardware/LenovoUpdates.cs`)**: Updates 페이지에서 사용자가 `업데이트 확인`을 눌렀을 때만 21V0 Windows 11 카탈로그에 요청합니다. 카탈로그 BOM은 response stream에서 `XDocument.LoadAsync`로 읽고, 패키지 descriptor SHA-256을 확인한 뒤 제목·분류·버전·날짜·파일 URL·크기·설치 파일 SHA-256을 표시합니다. Descriptor 요청 동시성은 최대 4개이며 결과는 페이지 이동 중 유지됩니다.
- Updates 페이지는 `업데이트 가능만 보기` 토글, 상태 필터(전체/업데이트 가능/최신/비교 불가), 정렬(심각도·날짜·이름), 키워드 검색을 제공하며, 목록이 비어 있거나 모든 항목이 최신일 때도 명확한 상태 문구를 표시합니다.
- BIOS 버전은 `Win32_BIOS.SMBIOSBIOSVersion`과 비교합니다. 드라이버는 descriptor의 구체적인 HardwareID가 `Win32_PnPSignedDriver`와 일치할 때만 버전을 비교합니다. 매칭 근거가 없으면 `버전 비교 불가`로 표시합니다.
- 설치 파일은 `%LOCALAPPDATA%\OpenVantage\Downloads`에 내려받아 SHA-256을 검증합니다. 일반 드라이버 설치 파일은 ShellExecute로 열어 Windows가 필요한 경우 UAC를 표시합니다. BIOS는 자동/무인 실행하지 않으며, 다운로드 후 AC 전원 상태를 다시 확인하고 명시적 대화상자에서 공식 설치 프로그램 열기 또는 폴더 열기를 선택해야 합니다. 기존 Lenovo System Update 실행 버튼도 유지됩니다.
- **빠른 하드웨어 진단 (`Hardware/Diagnostics.cs`)**: Device 페이지에서 요청할 때만 `MSFT_PhysicalDisk`와 `Win32_PnPEntity`를 조회합니다. 디스크 SMART 온도/사용률은 OS가 값을 반환하는 경우에만 표시하며, 클래스가 비거나 권한상 읽을 수 없으면 수치를 만들지 않습니다. 진단 결과는 화면에 남아 페이지 전환 시 재조회하지 않습니다. 배터리 요약은 기존 AppState 데이터를 재사용합니다.
- Device 진단에는 단색 불량 화소 화면(클릭/Space로 Red·Green·Blue·White·Black 순환, Esc 종료), 키 이름/가상 키 코드 입력 창, 메모리에서 생성한 저음량 좌/우 PCM 톤 테스트가 포함됩니다. 외부 NuGet 패키지나 미디어 파일은 사용하지 않습니다.

### 1.6 앱 운영, 패키징 및 배포
- **Lenovo Vantage 서비스 helper**: Settings에서 선택적으로 UAC 승격을 요청해 `LenovoVantageService`를 중지하고 다시 활성화할 수 있습니다.
- **Release 패키지 및 로컬 설치/제거 스크립트**: `scripts/publish.ps1`로 단일 파일 Release 패키지(`OpenVantage.exe`, `OpenVantage.Cli.exe`, `SHA256SUMS.txt`, 문서, 스크립트)를 생성하며, 비승격 사용자 범위 설치(`scripts/install-local.ps1`, `%LOCALAPPDATA%\Programs\OpenVantage`)와 제거(`scripts/uninstall-local.ps1`, 기본 설정 보존/`-PurgeData` 선택) 및 `docs/DEPLOYMENT.md`를 제공합니다.

2026-12-02 승인된 실기 검증에서 Brightness, Refresh Rate, Keyboard Backlight, Rapid Charge는 모두 임시 상태 변경과 원상복구 readback까지 PASS했다. Fn Lock은 Lenovo 구현과 동일한 4-byte `0x0F` 명령에도 상태 bit가 바뀌지 않아 FAIL했으며 복원 상태 Off는 확인됐다. 상세 JSONL 기록과 정적 분석은 `docs/hardware-control-review.md`와 `docs/research/` 문서에 정리되어 있다.

---

## 2. 미구현 및 제한 사항 (Not Implemented)

### 2.1 프로토콜 검증이 추가로 필요한 하드웨어 제어 (향후 구현 후보)
가짜 토글이나 미검증 쓰기를 방지하기 위해, 제어 계약이 불충분한 항목은 읽기 전용 또는 미검증 상태로 유지합니다. 정적 역분석 상세 근거는 `docs/research/p3-remaining-features.md`에 정리되어 있습니다.

- **Fn Lock 토글 (`UnverifiedWrite`)**: `0x831020E8` 입력 DWORD `2`, capability bit 9, Fn Lock bit 10 (`0xCBD0 <-> 0xCFD0`). `AcpiVpc.sys`가 `0x0E`/`0x0F`를 ACPI `SALS`로 직접 전달하며 `METHOD_BUFFERED` 출력 버퍼를 덮어쓰지 않아 입력값이 그대로 echo되고 `SQCN26WW` 펌웨어는 해당 명령을 무시한다. 대체 setter가 없어 사용자 토글은 잠금 유지.
- **터치패드 / 카메라 소프트웨어 차단 토글 (`VerifiedReadOnly` / `UnverifiedWrite`)**: 설치된 모든 Lenovo 바이너리에서 `0x831020C0` 사용자 모드 호출자는 0개이며, `FnHotkeyUtility.exe`는 터치패드에 `SendInput(Ctrl+LWin+F24)`, 카메라에 DirectShow `IAMCameraControl(8)`을 사용한다. OpenVantage는 터치패드(`cfgmgr32.dll`)와 카메라(`0x831020C4` `0x07`)를 읽기 전용으로 유지.
- **키보드 백라이트 Auto-Dim / Reserve (`UnverifiedWrite`)**: `AcpiVpc.sys` 및 `LenovoKeyboardCore.dll` 정적 분석으로 `KBLA` (`0x83102158`) 및 `KBLR` (`0x83102154`) 계약 확인. 실기 읽기 프로브 승인 전까지 UI 미노출.
- **배터리 커스텀 충전 상한/하한 및 야간 충전 (`UnverifiedWrite`)**: `BTMC` (`0x83102148`, 상한/하한 임계값) 및 `BNMC` (`0x83102150`, 야간 충전) 계약 확인. 실기 읽기 프로브 승인 전까지 UI 미노출.
- **Flip to Boot (`RequiresElevation` + `UnverifiedWrite`)**: UEFI 변수 `FBSWIF` (`{D743491E-F484-4952-A87D-8D5DD189B70C}`)는 `SeSystemEnvironmentPrivilege`(관리자 권한)가 필요하며 기본 비승격 실행 정책과 분리됨.

### 2.2 `21V0` 하드웨어 자체가 미지원 (구현 대상 제외)
관리자 권한 WMI 덤프(`docs/hardware-admin-dump.txt`) 및 정적/실기 읽기 전용 조사(`docs/research/adapter-battery-details.md`, `docs/research/p3-remaining-features.md`)에서 미지원으로 확인된 항목입니다.
- `LENOVO_GAMEZONE_DATA`, `LENOVO_CAPABILITY_DATA_00~02`, `Lenovo_BiosSetting` WMI 제어
- 커스텀 팬 커브 / 팬 속도 테이블 (`LENOVO_FAN_METHOD`, `LENOVO_FAN_TABLE_DATA`)
- CPU / GPU / 메모리 오버클럭 및 dGPU MUX 전환
- **충전 어댑터 정격 와트 (`IOCTL_GAPD` `0x8310215C`)**: 실기 읽기 호출 시 `ERROR_FILE_NOT_FOUND (2)` 반환, Lenovo `PowerBattery.GetAdapterWattage`도 `MOV EAX, -1; RET` 스텁
- **배터리 온도 (`BatteryTemperature`)**: WMI 인스턴스 0개
- **키보드 백라이트 Auto 모드**: `21V0` 지원 레벨 수 2단계(`Off`/`Low`/`High`), Auto 미지원
- **배터리 게이지 리셋**: ThinkPad 전용 `ibmpmsvc`/`BGReset` 경로이며 Idea/ThinkBook `AcpiVpc.sys`에는 미구현

### 2.3 앱 운영·배포 기능 (제한 및 향후 항목)
- **`EnergyDrv` 커널 이벤트 구독 (`0x831020D4`, `CONTRACT_INCOMPLETE_USE_FALLBACK`)**: `AcpiVpc.sys` 정적 분석(`docs/research/energydrv-events.md`) 결과 전역 0x3F 제한 테이블 변경, 검증된 클라이언트별 구독 해제 경로 부재, `0x831020C8`/`CC`/`2124`의 파괴적 비트 클리어 위험으로 인해 직접 구독을 보류하고 OS `PowerModeChanged`/`Resume`/`DisplaySettingsChanged` + 동적 소비자 폴링 폴백을 사용
- **Lenovo Vantage 전체 하드웨어 자가진단·보증 조회**: OpenVantage는 현재 Windows Storage 및 PnP 상태의 실용 진단과 로컬 화면/키보드/스피커 확인을 제공하며, Lenovo의 전체 진단 및 보증 서비스는 제공하지 않음
- **남은 배포/패키징 항목**: MSIX 서명 패키지, 자동 업데이트, ThinkBook 외 타 레노버 기종 자동 감지 프로필

---

## 3. Lenovo Vantage와의 차이점

| 비교 항목 | OpenVantage | Lenovo Vantage (기본 스토어판) |
| --- | --- | --- |
| **광고 / 프로모션 알림** | **없음** (제로) | 액세서리·키보드·슬리브·보증 연장 토스트 및 배너 다수 (`PromotionToastUtils`) |
| **텔레메트리 / 계정 연동** | **없음** (완전 오프라인 로컬 동작) | `GenericTelemetryAddin`, `LenovoAccountAddin` 등 지속 수집 및 로그인 유도 |
| **백그라운드 상주 서비스** | **없음** (트레이 앱 프로세스 1개, 기존 `ACPIVPC` 드라이버만 사용) | `LenovoVantageService` + 30여 개 Addin 모듈 상주 |
| **배포 용량** | **~1.1 MB** (`OpenVantage.exe`, 프레임워크 종속 단일 파일 기준) | 수백 MB (UWP 앱 + WebView/오프라인 웹앱 + 다수 Addin) |
| **UI 및 반응 속도** | 네이티브 Windows 11 WPF + Mica, 페이지 전환 **< 5 ms** | 웹 기반 렌더링, 초기 로딩 및 탭 전환 지연 발생 |
| **트레이 및 위젯** | 동적 배터리 % 아이콘, 공통 Quick Panel, 3-레이아웃 Desktop Overlay(스냅/잠금/클릭 통과/전체 화면 자동 숨김), 비침습적 Taskbar Monitor, 실시간 프리뷰 설정 | 별도 `BatteryWidgetAddin` / 작업 표시줄 위젯 의존 |
| **AC/배터리 자동화** | 기본 내장 (주사율·전원 모드·백라이트·Thermal 모드 자동 전환) | 미지원 (수동 전환 필요) |
| **CLI 지원** | 기본 내장 (`status`, `status --json`, `conservation`, `power`, `refresh` 등) | 미지원 |
| **드라이버 / BIOS 업데이트** | 21V0 카탈로그 확인, 필터/정렬/검색, descriptor 및 설치 파일 SHA-256 검증, 드라이버 설치 파일 실행. BIOS는 AC 전원을 확인한 뒤 명시적 업데이트 대화상자에서 실행하며, 선택적으로 `Lenovo System Update` 실행 가능 | 앱 내부 통합 업데이트 제공 |
| **하드웨어 제어 범위** | ThinkBook `21V0` 검증 완료 8개 제어(보존 모드·급속 충전·Always-On USB·Lenovo Thermal/ITS·전원·주사율·밝기·백라이트) + 배터리 상세/전력 이동 평균/ETA + Touchpad/Camera/Fn Lock 읽기 전용 | 기종별 전용 Addin 기반 전체 기능 (야간 충전·카메라·오디오·진단·보증 포함) |
| **오픈소스 / 커스터마이징** | 오픈소스, 소스 직접 수정 가능 | 폐쇄형 독점 소프트웨어 |

### 요약
- **OpenVantage를 쓰면 얻는 것**: 광고·텔레메트리·수십 개 백그라운드 애드인 제거, 즉각적인 네이티브 Windows 11 UI, 배터리 % 트레이 아이콘, 공통 Quick Panel, Desktop Overlay & Taskbar Monitor 위젯, AC/배터리 자동화, CLI(`status --json` 포함), 로컬 설치/제거 스크립트.
- **Lenovo Vantage에만 남아 있는 것**: 하드웨어 자가진단 전체, 보증 조회, 그리고 미검증·미지원 기능(카메라/터치패드 소프트웨어 차단, 야간 충전, 커스텀 충전 상한/하한). OpenVantage는 카탈로그 기반 업데이트 확인과 다운로드 검증, 드라이버 실행 및 AC 확인 BIOS 업데이트 대화상자를 제공하고, 별도 설치된 `Lenovo System Update`도 실행할 수 있다. Fn Lock 제어는 실기 검증 실패 및 펌웨어 무시 원인 규명으로 잠금 상태이며 Touchpad와 Camera는 읽기 전용이다.

### 2026-12-02 hardware verification
- 승인된 순서는 Fn Lock, Brightness, Refresh Rate, Keyboard Backlight, Rapid Charge였다. 사전 점검은 `21V0` / `SQCN26WW`, AC 연결, Conservation Off, 자동화 비활성, Lenovo 서비스 안정 상태를 확인했다.
- Fn Lock 임시 On 쓰기 후 raw 상태가 `0x0000CBD0`으로 유지되어 FAIL했다. 복원 readback도 `0x0000CBD0` (Off)였다. 이 실패로 시퀀스가 중단됐다.
- Brightness, Refresh Rate, Keyboard Backlight, Rapid Charge에는 쓰기를 시도하지 않았다. 물리 Fn 키 동작 및 표시등은 자동 판정하지 않았다.
- 상세 결과와 JSONL 경로/기록은 `docs/hardware-control-review.md`의 **Explicit hardware verification run** 항목을 참조한다.
