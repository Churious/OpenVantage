# OpenVantage 기여 가이드

[English](CONTRIBUTING.md) · **한국어** · [简体中文](CONTRIBUTING.zh-CN.md)

OpenVantage는 단일 기준 기기인 **Lenovo ThinkBook 14 G9 AHP (`21V0`, BIOS `SQCN26WW`)** 환경에서 유지보수되고 있습니다.
다른 Lenovo 노트북(ThinkBook, IdeaPad, Yoga, Legion, ThinkPad)과 Linux 시스템 지원은 **커뮤니티 중심**으로 확장됩니다.

## 유지보수 방식 (저마찰 정책)

메인 관리자가 모든 Lenovo 모델을 직접 보유하고 있지 않기 때문에:
- 다른 Lenovo 모델 및 Linux 백엔드 관련 PR은 관리자의 수동 실기 테스트가 아니라 **CI 자동 검증**과 **기여자가 첨부한 실기 리드백(readback) 검증 기록**을 기준으로 검토합니다.
- 실기 리드백 증거가 없는 기능은 반드시 `UnverifiedWrite`, `VerifiedReadOnly`, 또는 `UnsupportedOnHardware` 상태를 유지해야 합니다.
- 검증되지 않은 하드웨어 쓰기 추측, 가짜/자리표시자(placeholder) 텔레메트리, 사용자 동의 없는 암묵적 관리자 권한 상승 코드는 병합하지 않습니다.

## 다른 Lenovo 모델 지원 추가하기

새 모델을 문서화하거나 검증하기 위해 C# 코드를 직접 작성할 필요는 없습니다.

1. 본인 노트북에서 읽기 전용 프로브를 실행합니다:
   - **Windows**: `OpenVantage.Cli.exe status --json`
   - **Linux**: `dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- probe --json`
2. `profiles/thinkbook-14-g9-ahp-21v0.json`을 `profiles/<모델-슬러그>.json`으로 복사합니다.
3. `maintainerTier`를 `"community"`(실기 리드백 검증 완료 시) 또는 `"experimental"`로 설정합니다.
4. `VerifiedReadWrite`로 표시하는 모든 항목에 `verifiedEvidence`(검증 날짜 및 변경 전/후/복원 리드백 값)를 기록합니다.
5. 로컬에서 스키마와 규칙을 검증합니다:
   ```bash
   dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- validate-profiles profiles
   ```
6. Pull Request를 열고 읽기 전용 프로브 출력을 PR 템플릿에 붙여 넣습니다.

## 번역 추가 및 개선 (i18n)

내장 UI 언어 리소스는 `Resources/Strings.<locale>.xaml`(`en`, `ko`, `ja`, `zh-Hans`, `zh-Hant`, `de`, `es`)에 있습니다. 영어(`Strings.en.xaml`)가 기준 폴백 사전입니다.

### 기존 번역 수정하기
1. 해당하는 `Resources/Strings.<locale>.xaml` 파일을 직접 수정합니다.
2. 모든 `x:Key` 이름과 `{0}` / `{1:F0}` 같은 포맷 플레이스홀더를 그대로 유지합니다.
3. UI 문자열에 이모지를 사용하지 않습니다.

### 새 언어 추가하기
1. `Resources/Strings.en.xaml`을 `Resources/Strings.<bcp47>.xaml`(예: `Resources/Strings.fr.xaml`)로 복사해 값을 번역합니다.
2. `State/WidgetSettings.cs`의 `AppLanguage` 열거형에 새 언어를 추가합니다.
3. `Localization/LocalizationManager.cs`(`ResolveCultureCode`)에 열거형 및 OS 로캘 매핑을 추가합니다.
4. `MainWindow.xaml`의 `AppLanguageCombo`에 해당 언어의 자국어 명칭(예: `Français`) 항목을 추가합니다.
5. `HardwareVerificationChecks`를 실행합니다. 모든 `Resources/Strings.*.xaml` 파일이 `Strings.en.xaml`과 키 누락·초과·빈 값 없이 정확히 일치하는지 자동 검증됩니다:
   ```powershell
   dotnet build tests\HardwareVerificationChecks\HardwareVerificationChecks.csproj -c Release --nologo -warnaserror
   .\tests\HardwareVerificationChecks\bin\Release\net10.0-windows\HardwareVerificationChecks.exe
   ```

## 코드 기여 (Windows 또는 Linux)

- **Windows 앱 및 CLI**: `.NET 10` (`net10.0-windows`), WPF Fluent 테마(`ThemeMode="System"`).
  - `dotnet build OpenVantage.csproj -c Release --nologo -warnaserror` 실행 (경고 0개, 오류 0개 필수).
  - `HardwareVerificationChecks` 실행 (100% 통과 필수).
- **코어 및 Linux CLI**: `src/OpenVantage.Core/` 및 `src/OpenVantage.LinuxCli/` 아래 `.NET 10` (`net10.0`).
  - `dotnet build src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -c Release --nologo -warnaserror` 실행.
  - `dotnet run --project tests/CoreAndLinuxChecks/CoreAndLinuxChecks.csproj -c Release` 실행.
- **설계 및 하드웨어 원칙** (`AGENTS.md` 참고):
  - 불필요한 DI 컨테이너나 래퍼 팩토리를 피하고 구조를 단순하고 평탄하게 유지합니다.
  - 자리표시자 텔레메트리를 반환하거나 하드웨어 오류를 조용히 삼키지 않습니다.
  - 검증되지 않은 IOCTL 또는 `sysfs` 쓰기를 활성화된 UI 토글로 노출하지 않습니다.
  - UI 문자열, 로그, 문서에 이모지를 넣지 않습니다.
  - 읽기 전용 표시 속성의 XAML 바인딩에는 반드시 `Mode=OneWay`를 명시합니다.

## 영역별 메인테이너 (Area Maintainers)

Linux 백엔드, 번역, 또는 특정 Lenovo 모델군을 지속적으로 검증·관리하는 기여자는 `profiles/`, `Resources/`, `src/OpenVantage.LinuxCli/`, `linux/` 경로의 `.github/CODEOWNERS`에 등록할 수 있습니다.
