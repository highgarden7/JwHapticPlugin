# highgardenHaptic — Rust + Tauri

MX Master 4 햅틱 매퍼의 Rust/Tauri 구현입니다. C# 동작 명세 [SPEC.md](docs/SPEC.md)를 기준으로 마우스 규칙·프로필·에이전트 알림·덕킹·반복·마우스 활성화 리마인드를 이식했습니다. 기존 C# 앱/Logi 플러그인 코드는 변경하지 않습니다. 이식 범위와 검증의 한계는 [PARITY.md](docs/PARITY.md)에 정리했습니다.

플러그인은 별도 실행해야 합니다. 매퍼가 호출하는 주소는 기본 `http://127.0.0.1:47800/`, 에이전트 hook 수신은 `http://127.0.0.1:47801/`입니다. 기존 C# **매퍼**와 동시 실행하면 마우스 진동과 수신 포트가 겹칩니다. Logi 플러그인은 계속 실행해 두세요. macOS에서도 같은 HTTP API를 제공하는 플러그인이 필요하며, Windows C# 플러그인의 macOS 실행을 보장하지 않습니다.

## 구조

```text
jwhaptic/
  crates/core/       설정 v6·마이그레이션, 규칙/제스처/휠, 분류기, 순수 스케줄러
  crates/plugin/     reqwest 클라이언트, 상태 watch, 2초 health probe
  crates/platform/   Windows 저수준 훅 / macOS listen-only event tap, 전경 감지
  crates/agent/      localhost 수신 서버, hook 병합·백업, 무출력 전달 스크립트
  app/src-tauri/     설정 IO·watcher, 비동기 디스패처, Tauri 명령/이벤트, tray
  app/src/           React 페이지·공유 액션 편집기·가상화 진단 로그·CSS 토큰
  docs/             C# 기준 SPEC와 이식/검증 기록
```

`core`는 serde/serde_json 외에 의존성이 없으며 OS API·IO·tokio·다른 workspace crate를 사용하지 않습니다. 상태 머신은 전달받은 단조 증가 밀리초 값으로 동작합니다. 플랫폼 입력과 플러그인 HTTP, 설정 저장, UI는 app에서 조립합니다.

## 준비와 실행

공통: Rust stable(최소 1.90), rustfmt/clippy, Node 24/npm. 잠금 파일을 포함합니다. [Tauri 공식 사전 준비](https://v2.tauri.app/start/prerequisites/)를 참고하세요.

Windows:

1. Visual Studio 2022 Build Tools의 Desktop development with C++, MSVC와 Windows SDK 설치.
2. Microsoft Edge WebView2 Runtime 설치 확인.
3. rustup으로 stable Rust 설치. PATH에 없으면 PowerShell에서 `$env:Path = "$env:USERPROFILE\.cargo\bin;$env:Path"`.

macOS:

1. `xcode-select --install`, rustup stable, Node 설치.
2. 시스템 설정의 개인정보 보호 및 보안에서 실행 앱에 **입력 모니터링** 권한을 허용하고 재실행. 환경에 따라 손쉬운 사용 권한 확인도 필요합니다. 권한 실패는 홈/설정의 입력 상태에 표시합니다.
3. 현재 Mac에서 동작하는 호환 플러그인 HTTP 서비스를 먼저 실행합니다.

양 OS 개발 실행:

```sh
cd jwhaptic/app
npm ci
npm run tauri dev
```

빌드:

```sh
cd jwhaptic/app
npm run tauri build                  # 현재 OS용 release/bundle
npm run tauri build -- --debug --no-bundle
```

실행파일은 `jwhaptic/target/{debug,release}/`에 생성됩니다. 설치 패키지/서명/notarization은 별도 배포 작업입니다. 브라우저만 여는 `npm run dev`는 실제 데스크톱 기능을 실행하지 않습니다.

## 설정·가져오기·로그

| OS | 설정 경로 |
|---|---|
| Windows | `%APPDATA%\jwhaptic\JwHaptic\config\config.json` |
| macOS | `~/Library/Application Support/dev.jwhaptic.JwHaptic/config.json` |

실제 경로는 `directories::ProjectDirs::from("dev", "jwhaptic", "JwHaptic")`를 따릅니다. 같은 폴더에 `logs/`, 설치 시 `Hooks/`, 마이그레이션/가져오기 백업이 생성됩니다.

- 현재 스키마는 **v6**이며 C# v1–v6을 읽습니다. 필드/기본값은 SPEC 3장과 같고 루트에 `pluginBaseUrl`을 추가했습니다. 새 설정은 기본 마우스·에이전트 매핑을 생성합니다.
- 사용자 요청에 따라 이전 Rust Step 1의 최소 v1 설정이 있으면 C# 설정을 최초 한 번 복사합니다. Rust 설정이 이미 확장되어 있으면 자동으로 덮지 않습니다. 설정 페이지의 `기존 설정 복사`로 다시 가져올 수 있습니다.
- C# 원본은 읽기만 합니다. `imported-csharp-*.bak.json`과 기존 Rust의 `config-before-import-*.bak.json`을 **Rust 설정 폴더에** 남깁니다. 가져온 원본의 경로/시각은 `legacyImported` 메타데이터로 기록합니다.
- 구버전은 백업 후 v6으로 저장합니다. v3 에이전트 규칙은 공통/소스별 매핑으로 옮기고 간격·전경 억제 옵션을 보존합니다. PostToolUse/UserPromptSubmit은 예약된 취소 신호이므로 raw 매핑에서 제거합니다.
- 저장은 같은 폴더의 임시 파일→sync→원자적 교체. 외부 편집은 300ms debounce 후 검증하여 적용합니다. 잘못된 외부 파일은 로그에 남기고 현재 설정을 유지합니다. 잘못된 시작 파일은 덮지 않고 메모리 기본값으로 시작합니다.
- 플러그인 주소는 읽기 전용 UI입니다. 변경하려면 파일을 편집하고 재실행하세요.
- 파일 로그는 날짜별 회전, 최근 14개 파일 보관. `RUST_LOG` 지원. 진단 화면 지우기는 파일 로그/수집/홈 통계를 지우지 않습니다.

## 동작

Windows 훅은 전용 메시지 스레드에 설치하며 injected 입력을 무시합니다. 콜백은 미리 할당한 작은 큐에 `try_lock`으로 넣고 즉시 다음 훅으로 반환합니다. 일반 이동은 시각/거리만 추적하며 버튼을 누른 이동만 제스처 큐로 보냅니다. 키보드 훅은 설치하지 않습니다. Ctrl/Shift/Alt 상태는 마우스 이벤트에서 읽습니다.

디스패처는 5ms 회차로 상태만 평가하고 HTTP/시퀀스는 별도 비동기 작업으로 실행합니다. 마우스 큐 32개, 오래된 입력 150ms 폐기, 정확한 수식키 매칭, 규칙별 스로틀, 즉시 클릭+추가 더블클릭, 롱프레스/드래그, 휠 속도 적응, 전경 프로필·상속·전체화면 억제를 지원합니다. 같은 마우스 규칙 재발동 시 기존 시퀀스를 취소합니다.

에이전트는 Default 매핑에서 평가합니다. 소스별 inherit/custom/off, 첫 cwd 조건 우선, 전경 억제, 질문 도구/휴리스틱, 세션별 중복 억제를 지원합니다. High 알림은 마우스 Low를 덕킹하고 앞 공백→직렬 재생→뒤 정지를 유지합니다. 진행 중 High는 교체하지 않고 대기 3개까지 보관합니다. 반복은 기본 off이며 hook/새 사용자 입력/global off로 중지합니다.

마우스 유휴 시에도 원래 알림은 즉시 High 큐에 들어갑니다. 실제 재생 시작 시 pending을 등록하고, 반응 구간의 마우스 활성화·처리 hook·세션 진행·만료·off로 취소합니다. 이후 마우스 활성화 시 우선순위가 높은 패턴 한 번과 최대 3개 개수 틱을 재생합니다. 기본값은 유휴20초/이동15px/활성화 지연400ms/반응2000ms/attention만료30분/그 외10분입니다. 취소용 hook을 받으려면 연동 페이지에서 새 hook 구성을 설치해야 합니다.

HTTP 클라이언트는 하나를 재사용하고 timeout500ms입니다. health(ok=true)→waveforms를 확인한 뒤 2초 대기하여 반복합니다. 파형 이름은 한 URL segment로 인코딩하며 빈 POST에도 `Content-Length: 0`을 보냅니다. 404는 해당 파형 unavailable, 다른 오류는 disconnected. 다음 probe에서 복구하며 실패 재생을 지연 재전송하지 않습니다.

## 에이전트 hook

연동 페이지에서 변경 전 전체 JSON/전달 스크립트를 보고 확인해야 실제 파일을 수정합니다. 대상은 `~/.claude/settings.json`, `~/.codex/hooks.json`. 다른 설정/handler를 보존하고 수정 전 `*.bak-<timestamp>-<unique>` 백업을 남깁니다. 명령의 정확한 `JwHapticMapper:agent-hooks:v1` marker로 우리 항목만 제거합니다. 다른 도구가 미리보기 이후 파일을 바꾸면 적용을 거절합니다.

기본 등록:

- Claude: Stop, Notification, PreToolUse(AskUserQuestion), SubagentStop, PostToolUse, UserPromptSubmit.
- Codex: Stop, PermissionRequest, PreToolUse(`(^|__)(request_user_input|request_user_input_async)$`), PostToolUse, UserPromptSubmit.
- 고급 원본 이벤트는 켠 항목만 추가 등록합니다. FileChanged/WorktreeCreate는 알림용으로 지원하지 않습니다.

Windows는 무출력 encoded PowerShell 전달기를 `commandWindows`(Codex)/`shell:powershell`(Claude)에 등록합니다. stdin bytes를 curl.exe에 전달하고 curl timeout1초, stdout/stderr 무출력, 성공 종료합니다. macOS는 `/bin/sh`와 `/usr/bin/curl` 전달기를 사용합니다. HTTP202는 큐 수락이며 물리적 진동 성공을 뜻하지 않습니다. body 1MiB/동시 요청16/수신 큐128 제한입니다.

[Codex 공식 hooks 문서](https://learn.chatgpt.com/docs/hooks)에 따른 신뢰/검토 절차가 필요할 수 있습니다. **실제 Codex 질문 도구 이벤트 수신 여부는 사용자 검증 필요**입니다. 샘플 테스트는 auto 모드를 도구 확인됨으로 바꾸지 않습니다. 실제 질문 PreToolUse 수신만 `agent-observations.json`에 기록합니다. Claude/Codex 제품 자체의 hook 활성화·버전별 지원은 실제 환경에서 확인하세요. 원본 이벤트 목록은 SPEC의 고정 catalog를 유지합니다.

## UI·IPC

홈: 전역 on/off, 연결/프로필/지연 카드, 최근 진동6개, 빠른 테스트, 덕킹/pending 표시. 규칙: 프로필 선택·추가·삭제·이름/프로세스/상속·정확한 수식키·규칙/시퀀스 편집. 연동: 공통/소스별 매핑, 조건, 설치 미리보기, 테스트·3초 지연 테스트·리마인드 테스트, 알림 옵션. 설정: 휠/제스처/시퀀스 임계값, 전체화면, 가져오기, 재연결, 진단 진입.

진단: 500개 수집 링 버퍼, 표시250ms 배치, 보이는 행만 렌더링(40px+overscan), source/결과/검색 필터 영속화,1초 연속 이벤트 묶음, pause/new count, 상세 원본 JSON/복사. 숨긴 페이지는 목록 갱신하지 않습니다. 원본 receipt ID로 정확히 연결하며 raw cache500개/4Mi 문자 제한, 화면 JSON은32000자까지 표시합니다.

Neutral dark/Pretendard4weight/Cascadia Mono Regular/OFL, CSS 변수, 본문 최대1200px/좌우32, 최소창900×640, 그룹+펼침 행 패턴을 유지합니다. `_`는 원문 그대로 표시합니다. 창 닫기는 트레이로 숨기며 트레이 열기/토글/종료, 상태 색/대기 점, 단일 인스턴스, macOS Dock 재열기를 지원합니다.

UI의 모든 IO는 Tauri command/event를 통해 Rust에서 처리합니다.

| Command | 용도 |
|---|---|
| get_snapshot / get_config | 플러그인·런타임 상태 / 전체 설정 |
| set_enabled / save_config / import_legacy_config | on/off / 검증·저장·적용 / C# 복사 |
| play_waveform / preview_action | Low 테스트 큐 |
| reconnect_plugin / clear_pending | probe / pending 취소 |
| integration_info / preview_hook_change / apply_hook_change | 설치 상태 / 미리보기 / 서버에 보관한 미리보기 적용 |
| send_agent_test / reminder_test | 자기 HTTP 수신기로 샘플 전송 / 유휴 대기 후 approval |
| get_event_detail / copy_text / open_log_folder | receipt JSON / 클립보드 / 로그 폴더 |

`app-state-changed`: `{enabled,version,plugin,runtime}`. 최대10Hz 변경 시 push, 초기 listener 등록 뒤 get_snapshot. raw JSON은 이 event에 포함하지 않고 상세 요청으로만 읽습니다.

## 검사

원격 CI 없이 로컬 검사를 통과한 뒤 푸시합니다. 예외로 macOS 설치 파일만 GitHub Actions의 `macOS build`를 직접 실행해 만듭니다. 클론마다 한 번 실행해 푸시 전 자동 검사를 켜세요.

```sh
git config core.hooksPath .githooks
```

이후 `jwhaptic/`이 바뀐 푸시에서 [pre-push](../.githooks/pre-push)가 npm 잠금 파일 동기화와 아래 검사를 실행하고, 하나라도 실패하면 푸시를 막습니다. `app`의 `npm ci`가 먼저 필요합니다. 현재 OS만 검사하므로 macOS 동작과 release 빌드는 따로 확인하세요. 직접 실행할 때:

```sh
cd jwhaptic
cargo fmt --all -- --check
cargo clippy --workspace --all-targets --locked -- -D warnings
cargo test --workspace --locked
cd app
npm run build
```

Windows의 Rust/WebView2/실제 플러그인 검증 결과와 수동 체크리스트는 [PARITY.md](docs/PARITY.md)를 참조하세요. macOS 플랫폼 crate는 Windows에서 cross-check했으며 커밋 `7781eb3`은 GitHub의 macOS 환경에서 테스트와 앱 빌드를 통과했습니다. 실제 Mac의 권한/장치 동작은 아직 확인하지 않았습니다.
