# 개인용 Windows 오버레이 설치 키트

공식 BazaarPlusPlus 릴리스는 비공개 게임 어셈블리 스냅샷 자격 증명, 서명 키,
R2 업로드가 필요해서 포크에서는 공식 설치 파일과 같은 형태를 만들 수 없습니다.
대신 이 키트는 다음 방식으로 동작합니다.

1. 공식 BazaarPlusPlus를 먼저 설치합니다.
2. 내 PC에 설치된 게임의 `Managed` 어셈블리를 이용해 포크 데스크톱 모드를 빌드합니다.
3. `BepInEx\plugins`의 관리 DLL 4개만 포크 빌드로 교체합니다.
   교체 전 파일은 백업하고, 언제든 공식 DLL로 복원할 수 있습니다.

zip에는 게임 어셈블리나 샘플/런 데이터가 들어가지 않습니다.

## 준비물

- Windows PC에 설치된 The Bazaar (Steam 또는 Tempo Launcher)
- 공식 BazaarPlusPlus 설치 완료: <https://bazaarplusplus.com/download>
  설치 후 게임을 한 번 실행해 메인 메뉴에서 BPP 버튼이 보이는지 확인하고,
  게임을 완전히 종료하세요.
- .NET 10 SDK 이상: <https://dotnet.microsoft.com/download>
- 이 포크 저장소의 로컬 클론
- 첫 빌드 시 NuGet 복원을 위한 인터넷 연결

## 0. 최신 포크로 한 번에 업데이트 (권장)

포크에 새 커밋이 올라오거나 공식 BPP가 업데이트된 뒤에는 이 명령 하나만 실행합니다.
게임만 종료하면 됩니다. 설치기가 켜져 있어도 되고, 설치기를 바꿔야 할 때는 스크립트가 잠시 끄고 다시 켭니다.

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\personal\update-from-github.ps1
```

하는 일:

1. 현재 브랜치를 `git pull --ff-only`로 받습니다. 로컬에만 있는 커밋이나 수정이 있으면 멈춥니다.
2. 오버레이 zip을 빌드해 바로 설치합니다(1·2절과 같은 백업이 남습니다).
3. `bazaarplusplus-installer/`가 지난 적용 이후 바뀌었을 때만 설치기를 다시 빌드해
   `%LOCALAPPDATA%\BazaarPlusPlus\bppinstaller.exe`를 바꿉니다.
   처음 바꿀 때 공식 설치기를 `bppinstaller.official.exe`로 남깁니다.
   설치기 빌드에는 Rust, VS C++ Build Tools, bun이 필요합니다. 없으면 `-SkipInstaller`를 붙입니다.
4. 적용한 커밋을 `%LOCALAPPDATA%\BazaarPlusPlus\personal-update.json`에 기록합니다.

옵션: `-GamePath "<게임 폴더>"`, `-Installer`(설치기 강제 재빌드), `-SkipInstaller`, `-SkipPull`.

## 1. 오버레이 zip 빌드

포크 저장소 루트에서 PowerShell로 실행합니다.

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\personal\build-windows-overlay.ps1
```

게임 폴더 자동 감지가 실패하면 직접 지정합니다.

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\personal\build-windows-overlay.ps1 -GamePath "D:\Steam\steamapps\common\The Bazaar"
```

옵션:

- `-Configuration Release` (기본값)
- `-OutputPath "$env:USERPROFILE\Desktop\bpp-personal-overlay.zip"`

빌드가 끝나면 `bpp-personal-overlay-<날짜>.zip`이 생성됩니다.
zip 안에는 `payload/BepInEx/plugins/*.dll`, `install-overlay.ps1`,
`uninstall-overlay.ps1`, `README.txt`, `manifest.json`(파일 해시와 소스 커밋)이 들어 있습니다.

## 2. 설치

1. zip을 폴더에 전부 압축 해제합니다.
2. 게임이 완전히 종료된 상태인지 확인합니다.
3. 압축 해제한 폴더에서 실행합니다.

```powershell
powershell -ExecutionPolicy Bypass -File .\install-overlay.ps1
```

자동 감지가 실패하면 `-GamePath`로 게임 폴더를 지정하세요.

설치 스크립트는:

- 공식 BPP가 설치돼 있는지 확인하고, 없으면 설치를 거부합니다.
- 게임 실행 중이면 중단합니다.
- 교체할 DLL을 `BazaarPlusPlusV6\PersonalOverlayBackup\<timestamp>\`에 백업합니다.
  (Tempo 설치는 데이터 루트가 `game\BazaarPlusPlusV6`입니다.)
- 포크 DLL 4개를 복사하고 설치 기록(`install-record.json`)을 남깁니다.

관리자 권한은 기본적으로 필요 없습니다. 게임 폴더가 현재 사용자에게 쓰기 불가한
위치(예: 일부 Program Files 설치)라면 PowerShell을 관리자 권한으로 실행하세요.

## 3. 복원 (공식 DLL로 되돌리기)

게임을 종료한 뒤 실행합니다.

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall-overlay.ps1
```

가장 최근 백업을 복원하며, 설치 기록의 해시와 백업 파일이 일치하는지 검증합니다.
특정 백업을 복원하려면 `-BackupPath "<백업 폴더>"`를 지정하세요.

## 주의 사항

- **서명되지 않은 스크립트**: 이 키트는 개인용이라 코드 서명이 없습니다.
  Windows SmartScreen이나 실행 정책 경고가 뜰 수 있습니다.
  위 명령처럼 `-ExecutionPolicy Bypass`로 해당 실행에만 정책을 우회하세요.
  출처를 모르는 zip은 실행하지 마세요. 직접 빌드한 zip만 사용하는 것을 권장합니다.
- **공식 자동 업데이트가 덮어쓸 수 있습니다**: BPP 자체 업데이트가 적용되면
  포크 DLL이 공식 DLL로 교체될 수 있습니다. 포크 기능이 사라지면
  `install-overlay.ps1`을 다시 실행하세요. 게임 자체가 업데이트된 경우에는
  먼저 zip을 다시 빌드하는 편이 안전합니다.
- **게임 버전 호환성**: 빌드는 내 PC 게임의 어셈블리 기준으로 만들어집니다.
  게임이 크게 업데이트되면 빌드나 실행이 실패할 수 있으며, 그때는 포크를
  최신 원본에 맞게 갱신한 뒤 다시 빌드해야 합니다.
- **Android 미포함**: 이 키트는 Windows 데스크톱 전용입니다.
  Android는 별도 APK 빌드/서명이 필요해 아직 포함하지 않았습니다.
- 샘플 데이터는 이 키트와 무관합니다. 내보낸 샘플 ZIP은 공개 저장소에
  올리지 말고 Private 저장소에만 보관하세요.

## 한국어판과 함께 쓰기 (PersonalGuard)

한국어판(BPP_Korean)의 자동 업데이트는 개인판과 같은 DLL 4개를 바꿉니다. `install-overlay.ps1`은 개인판 사본을 `BazaarPlusPlusV6\PersonalOverlay\current\`에 두고, `BepInEx\patchers\zz.BazaarPlusPlus.PersonalGuard.dll`을 설치합니다. 게임을 켤 때 플러그인을 읽기 전에 이 patcher가 개인판을 되돌립니다.

- 되돌리는 경우: 깔린 DLL의 BPP 버전이 개인판과 같거나 낮을 때. 4개를 모두 바꾸고, 바꾸기 전 파일은 `PersonalOverlayBackup\guard-<시각(UTC)>\`에 둡니다.
- 그대로 두는 경우: 깔린 BPP가 더 새것(로그 `PersonalGuard personal_update_needed`), 사본 해시가 기록과 다름(`copy_corrupt`), 꺼 둠.
- 끄기: `BazaarPlusPlusV6\PersonalOverlay\guard.ini`에 `enabled = false` 한 줄.
- 상태 보기: `update-from-github.ps1 -Check`의 `PersonalGuard` 줄, 또는 `PersonalOverlay\guard-state.txt`.
- `uninstall-overlay.ps1`은 사본을 `PersonalOverlay\retired-<시각>`으로, patcher를 백업 폴더로 옮겨 다시 되돌리지 않게 합니다.

## 전투 기록 자동 올리기 (run-records)

게임을 하는 다른 PC의 끝난 판 기록을 공개 저장소 `fito-cheol/bpp-run-records`(main)에 올리고, 분석하는 PC에서 받아 되돌립니다. 기본은 꺼져 있고, 켜는 명령을 실행한 PC에서만 돕니다. 게임 서버·BPP 서버와는 통신하지 않고, 모드 DLL과 BPP의 업로드 기능(BundleOutbox)은 그대로입니다.

- 켜기(게임 하는 PC, 저장소 클론에서): `pwsh -NoProfile -File .\scripts\personal\run-records.ps1 -Enable`
  - 현재 사용자 권한의 예약 작업 `BppRunRecords`가 15분마다 창 없이 돕니다. 관리자 권한은 쓰지 않습니다.
  - 필요: 이 저장소 클론, .NET 10 SDK, 그 저장소에 push할 수 있는 git 로그인. 로그인 창은 띄우지 않고, 로그인이 없으면 상태 파일에 오류만 적습니다.
  - 필요: PowerShell 7(pwsh). 실행 정책은 우회하지 않습니다. pwsh가 없거나 정책이 이 스크립트를 막으면 켜지 않고 까닭을 보여 줍니다.
  - 켜기 전에 한 번 `git push --dry-run`으로 그 PC의 git 로그인이 저장소에 쓸 수 있는지 봅니다. 안 되면 예약 작업을 만들지 않고 무엇이 필요한지 알려 줍니다.
- 게임 업데이트: 내보내기 도구는 게임 DLL로 메시지를 풉니다. 도구 소스나 게임 DLL의 해시가 바뀌면 다음 실행에서 다시 빌드합니다(`%LOCALAPPDATA%\BppRunRecords\bin\source.txt`). 그래도 메시지를 풀지 못한 판은 올리지 않고 `-Status`의 마지막 오류에 적습니다.
- 끄기: `-Disable`(예약 작업만 지움, 파일은 남김). 상태: `-Status`(마지막으로 올린 시각, 올린 판 수, 기다리는 판, 마지막 오류). 지금 한 번: 인자 없이 실행.
- 올리는 것: `runs/<PC 구분 이름>/<가짜 run_id>.json.gz`. 끝난 판(completed·abandoned)마다 하나, 판 하나 약 200KB입니다.
  - 들어가는 것: runs, run_events, battles, battle_snapshots와 그 판의 AdviceLog. 화면 캡처·영상·업로드 대기열은 넣지 않습니다.
  - PC 구분 이름은 임의 값(`pc-` + 8자리)이고 컴퓨터 이름이 아닙니다.
- 가짜 값: 누구나 볼 수 있으므로 아래를 바꿉니다. 영웅·카드·골드·날짜·승패·시각은 그대로입니다.
  - 이름: 사용자는 `Me`, 상대는 `Foe-` + 6자리(같은 사람은 늘 같은 값). 게임 메시지 안의 상대 이름도 같습니다.
  - 계정 번호, 서버 번호(remote_battle_id, bundle_id 등), run_id, battle_id: 형식이 같은 가짜 값. 표와 AdviceLog 안에서 같은 번호는 같은 가짜 번호입니다.
  - 가짜 값은 그 PC에만 있는 소금(`%LOCALAPPDATA%\BppRunRecords\salt.bin`)으로 만들고, 대응표는 만들지 않습니다. 어떤 판을 올렸는지는 그 PC의 `uploaded.txt`에만 원래 번호로 남습니다.
  - payload 안의 파일 경로는 뺍니다. 원래 이름·계정·번호가 하나라도 남으면 올리지 않고 멈춥니다.
- force push는 쓰지 않고, 거절되면 받아서 다시 올립니다. 실패한 판은 `outbox`에 남아 다음에 다시 올립니다. 커밋 작성자는 `bpp-run-records <bpp-run-records@users.noreply.github.com>`입니다.
- 받기(분석하는 PC, 로그인 필요 없음): `pwsh -NoProfile -File .\scripts\personal\run-records.ps1 -Pull -OutDir <폴더>`
  - `<폴더>\db\<run_id>.db`(판마다), `<폴더>\all.db`(모두), `<폴더>\AdviceLog\`가 생깁니다. 표 구조는 게임 DB와 같습니다.
  - 상점 재생에는 `all.db`를 run-ai의 Decode와 `decode/decisions.py`로 결정 기록으로 바꾼 뒤 `tools/shop-replay`에 넣습니다.
- 시험: `pwsh -NoProfile -File .\tools\run-records\test.ps1`(로컬 bare 저장소만 씀, 예약 작업은 시험 이름으로 만들고 바로 지움).
