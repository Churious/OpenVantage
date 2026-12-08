<p align="center">
  <img src="Assets/OpenVantage.svg" width="72" height="72" alt="OpenVantage">
</p>

<h1 align="center">OpenVantage</h1>

<p align="center">
  Lenovo Vantage 없이 Lenovo ThinkBook 노트북을 제어하는 오픈소스 하드웨어 유틸리티 및 위젯 도구입니다.
</p>

<p align="center">
  <a href="README.md">English</a> · <strong>한국어</strong> · <a href="README.zh-CN.md">简体中文</a>
</p>

<p align="center">
  <a href="https://github.com/Churious/OpenVantage/releases"><img src="https://img.shields.io/github/v/release/Churious/OpenVantage?style=flat-square&color=1A5CE0" alt="최신 릴리스"></a>
  <a href="https://github.com/Churious/OpenVantage/actions/workflows/ci.yml"><img src="https://github.com/Churious/OpenVantage/actions/workflows/ci.yml/badge.svg" alt="CI 상태"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--3.0-334155?style=flat-square" alt="라이선스: GPL-3.0"></a>
  <img src="https://img.shields.io/badge/languages-7-10b981?style=flat-square" alt="7개 언어 지원">
  <img src="https://img.shields.io/badge/elevation-non--admin-1E2430?style=flat-square" alt="기본 비관리자 실행">
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET_10-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/Windows_11_WPF_Fluent-0078D4?style=flat-square&logo=windows11&logoColor=white" alt="Windows 11 WPF Fluent">
  <img src="https://img.shields.io/badge/Linux_CLI_(sysfs)-1E2430?style=flat-square&logo=linux&logoColor=white" alt="Linux CLI (sysfs)">
  <img src="https://img.shields.io/badge/target-ThinkBook_14_G9_AHP_(21V0)-E2231A?style=flat-square" alt="주요 대상: ThinkBook 14 G9 AHP (21V0)">
</p>

<p align="center">
  <img src="docs/media/showcase.png" alt="Windows 11 다크/라이트 테마에서 실행되는 OpenVantage 빠른 패널, 데스크톱 오버레이, 작업 표시줄 모니터" width="900">
</p>

OpenVantage는 검증된 Lenovo ACPI 드라이버(`\\.\EnergyDrv`), Windows 배터리 WMI, Windows 11 전원 모드 오버레이와 직접 통신하는 네이티브 C# / `.NET 10` 유틸리티입니다. 기본적으로 관리자 권한 없이 일반 사용자 프로세스로 동작하며, 불필요한 백그라운드 서비스나 추정치 기반의 가짜 텔레메트리를 표시하지 않습니다.

> Lenovo와 무관한 독립 오픈소스 프로젝트입니다. 하드웨어 쓰기 동작은 주로 **ThinkBook 14 G9 AHP (`21V0`)**에서 실기 검증되었으며, 다른 Lenovo 모델은 커뮤니티 JSON 프로필을 통해 확장됩니다.

## 주요 기능

- **실기 검증된 하드웨어 제어 (비관리자)**: 배터리 보호 모드(Conservation Mode), 고속 충전(Rapid Charge), Always-On USB (`0x831020E8`), Lenovo 성능/열 모드(`LenovoProcessManagement`), Windows 전원 모드 오버레이(`powrprof.dll`), 디스플레이 주사율, 화면 밝기, 키보드 백라이트(`끄기` / `낮음` / `높음`).
- **데스크톱 오버레이**: 프레임리스 Windows 11 Fluent 텔레메트리 위젯. `가로`·`세로`·`컴팩트` 레이아웃, 고정폭 숫자, 모서리 반경(`0–24 px`), 배경 투명도(`0–100%`), 코너/가장자리 스냅, 위치 잠금, 클릭 통과(트레이/앱에서 해제 가능), 전체 화면 자동 숨김, 멀티 모니터 및 모니터별 DPI 복구를 지원합니다.
- **작업 표시줄 모니터**: 작업 표시줄에 DLL을 주입하지 않고 검증된 빈 영역에 정렬되는 모니터 위젯입니다. Z-order 자동 복구를 지원하며, 작업 표시줄 자동 숨김·전체 화면·공간 부족 시 시스템 트레이 아이콘으로 안전하게 폴백합니다.
- **빠른 패널 (Quick Panel)**: 시스템 트레이 아이콘, 데스크톱 오버레이, 작업 표시줄 모니터에서 바로 열리는 Windows 11 빠른 설정 스타일 플라이아웃으로, 이동 평균 배터리 소비 전력/남은 시간과 검증된 토글만 제공합니다.
- **시스템 관리 및 다국어**: SHA-256 검증을 포함한 Lenovo 카탈로그 업데이트 확인, AC 연결 확인 BIOS 업데이트 안내, 빠른 하드웨어 진단, AC/배터리 전원 자동화, 명시적 UAC 상승 기반 `LenovoVantageService` 중지/재활성화 도우미, 7개 언어 실시간 전환(`English`, `한국어`, `日本語`, `简体中文`, `繁體中文`, `Deutsch`, `Español`, OS 언어 자동 감지).
- **CLI 및 Linux 지원**: 스크립트용 독립 실행형 `OpenVantage.Cli.exe`(`status --json`, 각종 토글, `verify`)와 표준 커널 `sysfs` 기반의 크로스플랫폼 `.NET 10` Linux CLI(`src/OpenVantage.LinuxCli`)를 함께 제공합니다.

## 검증된 하드웨어 지원 표 (`21V0`)

| 기능 | 백엔드 / 인터페이스 | 권한 | 상태 |
| --- | --- | --- | --- |
| 배터리 보호 모드 | `\\.\EnergyDrv` (`SBMC` / `GBMD`) | 비관리자 | 읽기 / 쓰기 |
| 고속 충전 | `\\.\EnergyDrv` (`SBMC` / `GBMD`) | 비관리자 | 읽기 / 쓰기 |
| Always-On USB | `\\.\EnergyDrv` (`0x831020E8`) | 비관리자 | 읽기 / 쓰기 |
| Lenovo 성능/열 모드 | `LenovoProcessManagement` SCM | 비관리자 | 읽기 / 쓰기 |
| Windows 전원 모드 | `powrprof.dll` 오버레이 스킴 | 비관리자 | 읽기 / 쓰기 |
| 디스플레이 주사율 및 밝기 | Win32 Display / WMI | 비관리자 | 읽기 / 쓰기 |
| 키보드 백라이트 | `\\.\EnergyDrv` (`끄기` / `낮음` / `높음`) | 비관리자 | 읽기 / 쓰기 |
| 터치패드 및 카메라 | `\\.\EnergyDrv` | 비관리자 | 읽기 전용 |
| Fn Lock | `\\.\EnergyDrv` (`SQCN26WW`에서 `SALS 0x0F` 무시) | 비관리자 | 읽기 전용 (쓰기 제한) |

어댑터 정격 출력(`0x8310215C`)과 배터리 온도는 `21V0` 펌웨어에서 제공되지 않으므로 임의로 추정해 표시하지 않습니다. 자세한 내용은 [`docs/hardware-notes.md`](docs/hardware-notes.md)를 참고하세요.

## 다운로드 및 설치

사전 빌드된 Windows(`OpenVantage-*-win-x64.zip`) 및 Linux CLI(`OpenVantage-*-linux-x64.tar.gz`) 아카이브와 `SHA256SUMS.txt`는 [GitHub Releases](https://github.com/Churious/OpenVantage/releases)에서 받을 수 있습니다.

소스에서 사용자 영역 로컬 설치(`%LOCALAPPDATA%\OpenVantage\app`, 시작 메뉴 바로가기)를 진행하려면:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\install-local.ps1
```

제거 방법과 상세 배포 절차는 [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md)를 참고하세요.

## 빌드 및 테스트

Windows(`.NET 10 SDK`) 저장소 루트에서 실행:

```powershell
dotnet build -c Release --nologo -warnaserror
dotnet build tests\HardwareVerificationChecks\HardwareVerificationChecks.csproj -c Release --nologo -warnaserror
.\tests\HardwareVerificationChecks\bin\Release\net10.0-windows\HardwareVerificationChecks.exe
dotnet run --project tests\CoreAndLinuxChecks\CoreAndLinuxChecks.csproj -c Release
```

## Linux 지원 (CLI 및 `sysfs`)

`src/OpenVantage.Core`와 `src/OpenVantage.LinuxCli`는 표준 Linux 커널 `sysfs` 경로(`ideapad_laptop`, `acpi/platform_profile`, `power_supply`, `leds`, `backlight`)를 사용하는 크로스플랫폼 `net10.0` 프로젝트입니다.

```bash
dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- status --json
dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- probe --json
```

비루트(non-root) `udev` 권한 설정은 [`linux/README.md`](linux/README.md)와 [`linux/99-openvantage.rules`](linux/99-openvantage.rules)를 참고하세요.

## 다른 Lenovo 모델 지원 및 기여

메인 관리자는 ThinkBook 14 G9 AHP (`21V0`) 한 대만 보유하고 있습니다. 다른 Lenovo 노트북 지원과 Linux 실기 검증은 [`profiles/`](profiles/README.md)의 선언형 JSON 모델 프로필과 CI 자동 검증([`.github/workflows/ci.yml`](.github/workflows/ci.yml))을 통해 커뮤니티 중심으로 확장됩니다.

PR 또는 새 모델 프로필을 제출하기 전에 [기여 가이드 (한국어)](CONTRIBUTING.ko.md)를 확인해 주세요.

## 문서

- [기여 및 모델 지원 가이드 (한국어)](CONTRIBUTING.ko.md) · [English](CONTRIBUTING.md) · [简体中文](CONTRIBUTING.zh-CN.md)
- [하드웨어 모델 프로필](profiles/README.md)
- [Linux CLI 및 sysfs 가이드](linux/README.md)
- [사양서 (SPEC)](docs/SPEC.md)
- [개편 완료 보고서](docs/OVERHAUL-REPORT.md)
- [수동 검증 체크리스트](docs/MANUAL-VERIFICATION-CHECKLIST.md)
- [배포 가이드](docs/DEPLOYMENT.md)
- [하드웨어 분석 노트](docs/hardware-notes.md)
- [하드웨어 제어 검토](docs/hardware-control-review.md)
- [P3 정적 역분석 보고서](docs/research/p3-remaining-features.md)

## 라이선스

[GNU General Public License v3.0](LICENSE).

- **허용**: GPL-3.0 조건 하에서 사용, 분석, 수정 및 재배포 가능.
- **필수**: 수정본을 배포할 경우 소스 코드 공개 및 GPL-3.0 라이선스·저작권 고지 유지.
- **보증**: 보증 없이 현 상태 그대로(as-is) 제공되며, 하드웨어 쓰기 기능은 검증된 모델 기능으로만 제한됩니다.
