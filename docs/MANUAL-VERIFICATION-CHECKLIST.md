# OpenVantage — 수동 검증 체크리스트

무인 실행 중 안전 제약으로 수행하지 않은 **실제 데스크톱 UI 인터랙션, 호스트 설치, 물리 핫키 및 서비스 단독 동작 검증** 체크리스트입니다. 순서대로 확인하시면 됩니다.

---

## 1. 최신 빌드 반영 및 실행

1. 현재 실행 중인 기존 `OpenVantage`를 트레이 우클릭 → `종료`로 닫습니다.
2. 아래 중 하나를 실행해 최신 v1.1 빌드를 반영합니다:
   - **기존 시작 메뉴(`bin\Release`)만 갱신**:
     ```powershell
     powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1
     ```
   - **사용자 폴더(`%LOCALAPPDATA%\OpenVantage\app`) 정식 설치 및 시작 메뉴 바로가기 갱신**:
     ```powershell
     powershell -ExecutionPolicy Bypass -File .\scripts\install-local.ps1
     ```
     *(기존 `settings.json`, `widgets.json`, `hardware-verification.jsonl`, `app.log`는 보존됩니다.)*
3. 시작 메뉴에서 `OpenVantage`를 실행합니다.

---

## 2. 위젯 시스템 실물 검증 (P0)

### 2.1 Desktop Overlay
- [ ] `Widgets` 탭에서 `Desktop Overlay 표시`를 켜고 `가로형` / `세로형` / `초소형` 전환 시 화면과 `실제 설정 반영 미리보기`가 동일하게 즉시 바뀌는지 확인
- [ ] 표시 항목 체크/해제 및 `위로`/`아래로` 순서 변경, 크기(85~135%), 투명도(55~100%), 테마(`시스템`/`라이트`/`다크`)가 즉시 반영되는지 확인
- [ ] 오버레이 드래그 이동 및 화면 가장자리 스냅 동작, `위치 잠금` 시 드래그 차단 확인
- [ ] `마우스 클릭 통과`를 켠 뒤 오버레이 뒤 창이 클릭되는지 확인하고, **트레이 우클릭 → `오버레이 클릭 통과 해제`** 및 **`Widgets` 탭 스위치**로 정상 해제되는지 확인
- [ ] 전체 화면 앱(예: 유튜브 전체 화면 또는 게임) 실행 시 오버레이가 자동 숨김되고 종료 시 복구되는지 확인
- [ ] 짧은 클릭 시 오버레이 위치 기준으로 `Quick Panel`이 열리고, 호버 시 상세 툴팁이 표시되는지 확인
- [ ] 앱 종료 후 재실행 시 위치와 설정(`%LOCALAPPDATA%\OpenVantage\widgets.json`)이 유지되는지 확인

### 2.2 Taskbar Monitor
- [ ] `Widgets` 탭에서 `Taskbar Monitor 표시` 활성화 시 작업 표시줄 빈 영역(트레이 왼쪽)에 카드 테두리 없이 자연스럽게 표시되는지 확인
- [ ] 작업 표시줄 버튼/트레이 아이콘과 겹치지 않으며 클릭 시 포커스를 뺏지 않고 `Quick Panel`이 열리는지 확인
- [ ] Windows 작업 표시줄 `자동 숨김`을 켰을 때 오버레이가 안전하게 숨고 `Widgets` 탭 상태 문구가 폴백으로 정직하게 바뀌는지 확인
- [ ] 라이트/다크 테마 전환 시 텍스트 대비가 즉시 갱신되는지 확인
- [ ] (선택) 작업 관리자에서 `Windows 탐색기` 재시작 시 트레이 아이콘과 Taskbar Monitor가 자동 복구되는지 확인

### 2.3 Quick Panel & Tray
- [ ] 트레이 좌클릭 / Desktop Overlay 클릭 / Taskbar Monitor 클릭 3곳 모두에서 동일한 `Quick Panel`이 작업 영역을 벗어나지 않고 열리는지 확인
- [ ] 외부 클릭 및 `ESC` 키로 닫히는지, 핀 아이콘(고정 모드) 클릭 시 유지되는지 확인
- [ ] 8종 검증 제어(보존 모드, 급속 충전, Always-On USB, 키보드 백라이트, 밝기, Windows 전원 모드, Lenovo 성능 모드, 주사율) 동작 및 제어 중 중복 입력 차단 확인

---

## 3. Windows 생명주기 · 성능 · 물리 핫키 검증 (P0/P1)

- [ ] **물리 핫키 동기화**: `Fn+Q`(성능 모드), `Fn+Space`(키보드 백라이트), `Fn+Esc`(Fn Lock) 입력 후 적응형 폴링 주기 내에 앱·위젯 상태가 동기화되는지 확인
- [ ] **AC ↔ 배터리 전환**: 전원 어댑터 분리/연결 시 `BatteryPowerEstimator`가 이전 표본을 초기화하고 3표본 이상 수집 후 예상 시간(`약 N시간 M분 남음` / `완충까지 약 M분`)을 표시하는지, 보존 모드 ON 시 예상 완충 시간을 숨기는지 확인
- [ ] **절전 복귀**: 절전 모드 진입 후 복귀 시 상태 및 위젯이 정상 갱신되고 `%LOCALAPPDATA%\OpenVantage\app.log`에 복귀 이벤트가 기록되는지 확인
- [ ] **멀티 모니터 / DPI**: 외부 모니터 연결/분리 또는 DPI 스케일(150%/200%) 변경 시 오버레이가 유효한 화면 영역으로 복구되는지 확인
- [ ] **자동 시작(선택)**: `Settings` → `Windows 시작 시 자동 실행` + `트레이로 최소화하여 시작` 활성화 후 재로그인 시 메인 창 없이 트레이 + 선택된 위젯만 포커스 탈취 없이 실행되는지 확인
- [ ] **진단 로거 & 내보내기**: `Settings` → `진단 보고서 내보내기`로 저장된 파일에 개인정보/시리얼/사용자 계정명이 마스킹되어 있는지 확인
- [ ] **장시간 유휴 리소스**: 오버레이/트레이만 켜둔 상태에서 작업 관리자 CPU(평균 < 1%), 메모리, 핸들 수가 장시간 증가(누수)하지 않는지 확인

---

## 4. Lenovo Vantage 완전 대체 단독 동작 검증

- [ ] `Settings` → **`Vantage 서비스 중지 및 비활성화`** (UAC 승인) 실행
- [ ] `LenovoVantageService`가 `Stopped`인 상태에서 아래 기능이 전부 정상 동작하는지 확인:
  - 배터리 보존 모드 / 급속 충전 / Always-On USB (`EnergyDrv`)
  - Lenovo 성능 모드 (`LenovoProcessManagement`) 및 물리 `Fn+Q`
  - Windows 전원 모드 / 화면 주사율 / 밝기 / 키보드 백라이트
  - `Updates` 탭 카탈로그 조회 · 필터/검색 · 다운로드 검증
  - `Device` 탭 하드웨어 진단
- [ ] 이상이 있으면 `Settings` → **`Vantage 서비스 다시 활성화`** 버튼으로 즉시 원복 가능

---

## 5. (선택) P3 미프로브 기능 읽기 전용 확인 목록

향후 기능 확장을 원할 경우에만 아래 읽기 전용 프로브를 별도 승인 후 진행합니다 (`docs/research/p3-remaining-features.md` 참조):
- [ ] `0x83102148` (`BTMC`, `in=0x43`) — `21V0` 커스텀 충전 임계치 BIOS 지원 여부 확인
- [ ] `0x83102150` (`BNMC`, `in=0x13`) — `21V0` 야간 충전 BIOS 지원 여부 확인
- [ ] `0x83102158` (`KBLA`, `in=1`) 및 `0x83102154` (`KBLR`, `in=1`) — 키보드 백라이트 Auto-Dim / Reserve 지원 여부 확인
- [ ] (관리자 권한 필요) UEFI 변수 `FBSWIF` (`{D743491E-F484-4952-A87D-8D5DD189B70C}`) 읽기 전용 조회 — Flip to Boot 지원 여부 확인

---

## 6. 로컬 Git 초기 커밋 마무리 (선택)

작업 폴더의 모든 변경 사항이 정리되어 있습니다. 원하실 때 아래 명령으로 로컬 커밋을 남기실 수 있습니다:
```powershell
git config user.name "Your Name"
git config user.email "you@example.com"
git status
git add -A
git commit -m "feat: OpenVantage v1.1 widget redesign, unified state, CLI JSON, and P3 research"
```
