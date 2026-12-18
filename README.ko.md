# highgardenHaptic: MX Master 4 햅틱 피드백

[English](README.md) | 한국어

Logitech MX Master 4의 진동을 원하는 대로 바꾸는 Windows·macOS 앱입니다. 클릭과 휠에 진동을 넣고, Claude Code나 Codex가 답을 마치거나 승인을 기다릴 때 마우스로 알려 줍니다.

- **마우스 입력:** 클릭, 휠, 더블클릭, 길게 누르기, 드래그마다 다른 진동을 지정합니다.
- **앱별 프로필:** 사용 중인 프로그램에 따라 규칙이 바뀌고, 전체화면에서는 마우스 진동을 멈출 수 있습니다.
- **에이전트 알림:** Claude Code와 Codex의 완료, 질문, 승인 요청을 구분해서 알려 줍니다.
- **한국어와 영어:** 화면 위쪽의 Eng/Kor 토글로 바로 바꿉니다.
- **자리 비움 리마인드:** 자리를 비운 사이 놓친 알림을 마우스를 다시 움직일 때 알려 줍니다.

## 준비물

- Windows 10/11 x64 또는 macOS 11 이상 (Apple Silicon, Intel)
- Logitech MX Master 4
- [Logi Options+](https://www.logitech.com/software/logi-options-plus.html) (Logi Plugin Service 6.4 이상)

## 설치

[최신 릴리스](../../releases/latest)에서 플러그인 파일과 내 컴퓨터에 맞는 앱 파일을 내려받으세요.

### Windows

1. **`JwHaptic_1_0.lplug4`** 를 더블클릭해 Logi 플러그인을 설치합니다. 마우스에 진동을 전달하는 부분이라 꼭 필요합니다.
2. **`highgardenHaptic_<버전>_x64-setup.exe`** 를 실행해 앱을 설치합니다.
3. 앱을 열고 **홈**에 연결됨으로 나오는지 확인합니다.

> 설치 파일에 코드 서명이 없어서 Windows가 "알 수 없는 게시자" 경고를 띄울 수 있습니다. 파일이 원본과 같은지 확인하려면 릴리스의 `SHA256SUMS.txt`와 비교하세요.
>
> ```powershell
> Get-FileHash .\highgardenHaptic_*_x64-setup.exe -Algorithm SHA256
> ```

### macOS (베타)

> macOS판은 아직 실제 Mac과 MX Master 4로 확인하지 못했습니다. 문제가 있으면 [이슈](../../issues)로 알려 주세요.

1. **`JwHaptic_1_0.lplug4`** 를 더블클릭해 Logi 플러그인을 설치합니다.
2. **`highgardenHaptic_<버전>_universal.dmg`** 를 열고 앱을 응용 프로그램 폴더로 옮깁니다.
3. 앱을 엽니다. Apple 공증을 받지 않은 앱이라 처음에는 막힐 수 있습니다. 그러면 **시스템 설정 → 개인정보 보호 및 보안**에서 **그래도 열기**를 누르세요.
4. 같은 화면의 **입력 모니터링**에서 `highgardenHaptic`을 허용하고 앱을 다시 실행합니다.

## 사용법

### 마우스 진동 바꾸기

1. **웨이브폼**에서 진동 15종을 직접 느껴 봅니다.
2. **규칙**에서 입력마다 진동을 고르고 저장합니다. 여러 진동을 이어 붙일 수도 있습니다.
3. 특정 프로그램에서만 다르게 쓰려면 **규칙 → 프로필 추가**에서 프로세스 이름(예: `Code.exe`)을 지정합니다.

처음에는 왼쪽 클릭, 오른쪽 클릭, 휠에 진동이 켜져 있습니다.

### Claude Code / Codex 알림 받기

1. **연동**에서 사용할 에이전트의 **hook 설치**를 누릅니다.
2. 변경 내용을 미리보기로 확인하고 적용합니다. 기존 설정은 백업되고, 다른 hook은 그대로 남습니다.
3. 에이전트의 새 세션을 시작합니다. Codex는 `/hooks`에서 검토와 신뢰가 필요할 수 있습니다.
4. **테스트**를 눌러 진동이 오는지 확인합니다.

### 끄기와 종료

창을 닫아도 트레이(macOS는 메뉴 막대)에서 계속 실행됩니다. 그 메뉴에서 진동을 켜고 끄거나 앱을 **종료**할 수 있습니다.

## 문제 해결

| 증상 | 확인할 것 |
|---|---|
| 연결되지 않음 | Logi Options+가 실행 중인지, 플러그인이 설치됐는지 확인한 뒤 **설정 → 재연결**을 누릅니다. |
| 플러그인이 켜져 있는지 모르겠음 | 브라우저에서 `http://127.0.0.1:47800/health`를 열었을 때 `{"ok":true}`가 나오면 정상입니다. |
| 에이전트 알림이 안 옴 | hook 설치 후 새 세션을 시작했는지 확인하고, **연동 → 진단 로그**에서 이벤트가 들어오는지 봅니다. |
| macOS에서 클릭해도 진동이 없음 | **입력 모니터링** 권한을 허용한 뒤 앱을 다시 실행합니다. |
| 진동이 두 번 울림 | 이전 C# 앱(JwHapticMapper)이 함께 실행 중이면 종료합니다. |

## 삭제

1. **연동**에서 **hook 제거**를 먼저 실행합니다.
2. Windows는 설정의 설치된 앱에서 `highgardenHaptic`을 제거하고, macOS는 응용 프로그램 폴더에서 앱을 삭제합니다.
3. Logi Options+에서 플러그인을 제거합니다.

## 개인정보

앱과 플러그인은 이 PC 안에서만(`127.0.0.1`) 서로 통신합니다. 설정은 아래 위치에 저장됩니다.

- Windows: `%APPDATA%\jwhaptic\JwHaptic\config\config.json`
- macOS: `~/Library/Application Support/dev.jwhaptic.JwHaptic/config.json`

## 개발

| 폴더 | 내용 |
|---|---|
| [`jwhaptic/`](jwhaptic/README.md) | 현재 앱 (Rust + Tauri). 빌드와 검사 방법은 이 폴더의 README에 있습니다. |
| `src/` | Logi Options+ 플러그인 (C#) |
| [`src/JwHapticMapper/`](JwHapticMapper.README.md) | 이전 앱 (C# WPF) |
| `docs/` | 동작 명세와 테스트 대응표 |

코드, 설정 폴더, 플러그인 파일에 남아 있는 `JwHaptic`은 예전 이름입니다. 기존 설정과 hook이 끊기지 않도록 그대로 두었습니다.

macOS 설치 파일은 GitHub Actions의 `macOS build`를 직접 실행해 만듭니다.

플러그인은 다른 프로그램에서도 쓸 수 있는 로컬 HTTP API를 제공합니다.

```powershell
curl.exe http://127.0.0.1:47800/waveforms
curl.exe http://127.0.0.1:47800/haptic/happy_alert
```

---

Logitech과 관련 없는 비공식 프로젝트입니다. Logitech, MX Master, Logi Options+는 Logitech의 상표입니다.
