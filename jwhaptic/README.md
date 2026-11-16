# JwHaptic — Rust + Tauri, Step 1

Windows/macOS용 MX Master 4 햅틱 매퍼의 새 워크스페이스입니다. **Step 1만 구현**합니다. 기존 C# 매퍼/Logi 플러그인과 사용자 설정·hook 파일은 수정하지 않습니다. 플러그인 `127.0.0.1:47800`은 별도 실행해야 합니다. macOS에서도 같은 HTTP 계약을 제공하는 플러그인이 있어야 실제 진동을 테스트할 수 있습니다. 이 저장소의 Windows C# 플러그인이 macOS에서 동작한다는 뜻은 아닙니다.

## 구조와 의존성

```text
jwhaptic/
  Cargo.toml / Cargo.lock / rust-toolchain.toml
  crates/core/       serde 설정 모델, Clock, 순수 로직 확장 자리
  crates/plugin/     reqwest 클라이언트 + tokio probe + watch 상태
  crates/platform/   InputHook / ForegroundObserver 빈 trait, Windows/macOS 모듈
  crates/agent/      hook_server / hook_installer 빈 모듈
  app/
    src/            React + TypeScript + CSS 변수, 내장 폰트·OFL
    src-tauri/      Tauri command/event, tray, 설정 IO, 로그
  docs/SPEC.md      C# 기준 명세 사본(기존 소스 상대 링크만 조정)
```

`core`는 다른 workspace crate/Tauri/tokio/OS API/IO에 의존하지 않습니다. 외부 의존성은 serde/serde_json뿐입니다. plugin도 core·Tauri에 의존하지 않습니다. app이 설정·클라이언트·UI를 조립합니다. 마우스 훅·규칙 엔진·분류기·에이전트 수신 서버·프로필·덕킹·반복·리마인드는 **미구현**이며 서버47801도 열지 않습니다.

## 사전 준비

공식 기준: [Tauri prerequisites](https://v2.tauri.app/start/prerequisites/), [Vite](https://v2.tauri.app/start/frontend/vite/), [tray](https://v2.tauri.app/learn/system-tray/), [single-instance](https://v2.tauri.app/plugin/single-instance/).

공통: Rust **stable**(rustup 권장; 최소1.90), rustfmt/clippy, Node **24 LTS**/npm. 패키지는 Cargo.lock/package-lock.json으로 고정합니다.

### Windows

1. Visual Studio 2022 Build Tools의 **Desktop development with C++**, MSVC x64/x86와 Windows10/11 SDK를 설치합니다. VS Code/.NET SDK만으로는 부족합니다.
2. Microsoft Edge WebView2 Runtime이 필요합니다(일반적인 Windows11에는 포함). 설치 여부는 `npm run tauri info`로 확인합니다.
3. [rustup](https://rustup.rs/)의 Windows installer로 stable MSVC toolchain을 설치하고 새 PowerShell을 엽니다.

```powershell
rustup default stable
rustup component add rustfmt clippy
cd jwhaptic/app
npm ci
npm run tauri dev
```

Rust가 PATH에 없으면 현재 세션에서 `$env:Path = "$env:USERPROFILE\.cargo\bin;$env:Path"`를 추가합니다. `link.exe`/`kernel32.lib` 오류는 C++/Windows SDK 설치를 완성한 뒤 Developer PowerShell에서 재확인하세요.

### macOS

1. `xcode-select --install`로 Xcode Command Line Tools를 설치합니다(라이선스/개발 도구 초기 설정도 완료).
2. [rustup](https://rustup.rs/)으로 stable Rust, Node24 LTS를 설치하고 새 terminal을 엽니다. 네이티브 아키텍처 Apple Silicon/Intel에서 각각 빌드합니다.

```sh
rustup default stable
rustup component add rustfmt clippy
cd jwhaptic/app
npm ci
npm run tauri dev
```

macOS 메뉴 막대의 monochrome template icon과 열기/토글/종료 메뉴를 사용합니다. 창 닫기는 양 OS 모두 숨김이고, 트레이 메뉴의 종료로 프로세스를 끝냅니다. macOS Dock의 재열기도 창을 표시합니다. single-instance는 새 실행 시 기존 창을 표시합니다. 이 Rust 앱과 기존 C# 앱 사이의 중복 실행을 막지는 않습니다.

## 빌드와 검사

`jwhaptic/`에서:

```sh
cargo fmt --all -- --check
cargo clippy --workspace --all-targets --locked -- -D warnings
cargo test --workspace --locked
```

`jwhaptic/app/`에서:

```sh
npm ci
npm run build           # TypeScript + Vite, 네이티브 실행 검증은 아님
npm run tauri dev       # Vite와 Rust 앱을 함께 실행
npm run tauri build     # 현재 OS용 release + bundle
```

실행파일은 `jwhaptic/target/release/`, 배포물은 그 아래 `bundle/`에 생성됩니다. `cargo run`만으로 개발 서버가 켜지지는 않습니다. 브라우저만 `npm run dev`로 열면 데스크톱 실행 안내를 표시하고 HTTP를 직접 호출하지 않습니다. 두 OS의 native build는 각각 해당 OS에서 수행합니다. macOS 배포 서명/notarization 및 설치 패키지 정책은 이번 단계의 검증 범위가 아닙니다.

## 설정과 로그

`directories::ProjectDirs::from("dev", "jwhaptic", "JwHaptic")`의 config_dir를 사용합니다.

| OS | 기본 경로 |
|---|---|
| Windows | `%APPDATA%\jwhaptic\JwHaptic\config\config.json` |
| macOS | `~/Library/Application Support/dev.jwhaptic.JwHaptic/config.json` |

실제 OS 경로의 대소문자/사용자 디렉터리는 directories의 반환값을 따릅니다. 기존 `%APPDATA%\JwHapticMapper\config.json`을 읽거나 변환하지 않습니다. 새 Rust 스키마의 version은 **1**이며 C# v6와 별개입니다.

```json
{
  "version": 1,
  "enabled": true,
  "pluginBaseUrl": "http://127.0.0.1:47800/"
}
```

- 파일이 없으면 기본값을 생성합니다. JSON/버전/URL이 잘못되면 원본을 덮지 않고 시작 오류를 기록합니다.
- on/off 저장은 같은 폴더의 유일 임시 파일 → flush/sync → atomic replacement이며, 저장 성공 후 메모리/트레이/UI 상태를 반영합니다. Unix는 directory도 sync합니다.
- `extensions`(serde flatten)로 미지 필드를 보존하여 이후 SPEC의 profiles/agentMappings 타입을 추가할 자리를 확보했습니다. 구버전 C# 설정 가져오기/자동 migration/watcher/URL 편집 UI는 미구현입니다. URL은 앱 종료 후 파일에서 수정하고 재실행합니다.
- 같은 설정 폴더 아래 `logs/`에 tracing 파일을 일자별 회전하며 최근14개 파일을 유지합니다. `RUST_LOG=debug` 등으로 verbosity를 조절할 수 있습니다. panic·네트워크/파일/상태 push 오류도 기록합니다.

## 플러그인 계약과 UI

reqwest Client 1개를 앱 전체에서 재사용하고 요청 timeout은500ms입니다. 시작 즉시 GET health(ok=true)→GET waveforms를 직렬 호출합니다. 두 요청이 성공하면 connected, 완료 후2초 대기하고 반복합니다. probe 성공 때 목록/missing 상태를 갱신합니다. 연결 실패 후 재생을 자동 재전송하지 않습니다. 재생은 이름을 단일 URL path segment로 escape하여 POST하며2xx만 성공입니다. 빈 POST에도 `Content-Length: 0`을 명시하여 Windows HTTP.sys의411 거절을 방지합니다. 404는 그 파형만 unavailable로 두고 연결을 유지, 다음 성공 probe에서 해제합니다. 다른 오류는 disconnected입니다. proxy/redirect는 사용하지 않습니다.

홈은 저장되는 전체 on/off와 연결 카드만 활성 기능입니다. profile/latency 카드는 자리 표시자입니다. 웨이브폼은 API 결과만 표시하며 SPEC 분류·설명·모노 원본 ID·검색·고스트 재생을 제공합니다. 툴팁/검색/렌더링에서 `_`를 변형하지 않습니다. off/disconnected/404 파형은 재생 불가입니다. 규칙·연동·설정은 빈 페이지입니다.

색·타이포·간격은 `app/src/styles.css`의 CSS 변수에 모았습니다. Pretendard4weight/Cascadia Mono Regular와 두 OFL 파일을 내장합니다. 본문 내용 최대1200px+좌우 padding32, 독립 세로 스크롤, 최소 창900×640. 웨이브폼 grid는 viewport≥1400/≥1100/≥760/그 미만에서4/3/2/1열이며 마지막 행도 동일 열폭입니다.

## Command / Event

UI는 Tauri invoke/listen만 사용합니다. 브라우저 fetch/플러그인 HTTP 권한/파일 접근 API는 없습니다.

| 방향 | 이름 | 인자/결과 |
|---|---|---|
| command | `get_snapshot` | 인자 없음 → Snapshot |
| command | `set_enabled` | `{enabled:boolean}` → 저장 후 Snapshot 또는 오류 문자열 |
| command | `play_waveform` | `{name:string}` → null 또는 오류 문자열; on/연결/목록 검사 |
| event | `app-state-changed` | Snapshot; probe 상태/목록 변화·재생 결과·UI/트레이 toggle 이후 push |

Snapshot은 `{enabled, version, plugin:{connected, baseUrl, waveforms, unavailableWaveforms, successfulPlays, lastLatencyMs, lastError}}`입니다. latency는 preview POST 경과시간이고 C#의 이벤트→응답 최근100 통계가 아닙니다. 초기 UI는 listener 등록 후 get_snapshot으로 채웁니다. event/command 타입은 Rust Serialize와 `src/api.ts`에서 대응합니다.

## 다음 단계 경계

- core: Clock, rules/classifier/dispatcher 빈 모듈에 순수 모델·상태 머신 추가, config에 SPEC의 타입/명시적 migration 추가.
- platform: InputHook/ForegroundObserver 빈 trait의 계약 확정, cfg(windows)/cfg(macos) 실제 어댑터 추가.
- agent: hook_server/hook_installer 모듈을 채움. 현재 사용자 Claude/Codex 설정을 변경하지 않음.
- app: 위 어댑터 연결, 규칙/연동/설정 UI 추가. 플러그인 API는 그대로 유지.

## 검증 결과 (2026-11-16)

이전 검증을 막았던 Windows SDK/MSVC 미설치 문제는 현재 환경에서 해소됐습니다. Rust1.100.0 stable, Visual Studio Build Tools2022, Windows SDK10.0.26100.0, WebView2 환경에서 다음을 확인했습니다.

| 검사 | 결과 |
|---|---|
| `npm ci`, `npm run build` | TypeScript/Vite 프로덕션 빌드 통과 |
| `cargo fmt --all -- --check` | workspace 전체 통과 |
| `cargo clippy --workspace --all-targets --locked -- -D warnings` | 경고 없이 통과 |
| `cargo test --workspace --locked` | core2개 + plugin HTTP3개 + atomic config store1개, 총6개 통과 |
| `npm run tauri build -- --debug --no-bundle` | Windows 네이티브 디버그 실행파일 생성 |
| 실제 Tauri WebView2 앱 + 실행 중인 C# 플러그인 | health/15개 목록, 검색·underscore 보존, subtle_collision 재생 HTTP 성공 |
| 실제 command/event·파일 저장 | off 상태 재생 차단, on/off 이벤트 push, 설정 파일 반영 후 enabled=true 복원 |
| 두 번째 실행 | 종료 코드0, 기존 앱 유지·추가 인스턴스 없음 |

실제 플러그인 연동 중 발견한 빈 POST의 HTTP411을 `Content-Length: 0`으로 수정했으며 기존 HTTP 테스트에도 해당 헤더 검사를 넣었습니다. 수정 후 실제 재생 응답은 약1.9ms였으나 단일 측정값으로 평균/성능 보장을 뜻하지 않습니다. 물리적 진동 체감/완료는 API로 확인할 수 없습니다.

앞선 Edge headless의 **샘플 IPC fixture** 검사에서는1600/1100/900px의 파형4/3/2열·가로 overflow 없음·검색·underscore·play command·off gate·빈 페이지·콘솔 오류 없음을 확인했습니다. 이번에는 샘플 대체 없이 실제 Tauri IPC/HTTP로 위 표의 실행 경로까지 확인했습니다. native 앱의 페이지 JS 오류도 없었습니다.

macOS 네이티브 빌드/실행, 트레이 메뉴 직접 클릭·창 닫기→숨김·Dock 재열기와 실제 장치 체감은 수동 검증 항목으로 남습니다. Windows release 빌드/설치 패키지도 이번 검증 범위가 아닙니다. Windows/macOS CI matrix는 준비했지만 원격 실행하지 않았습니다. 마우스/에이전트 등 Step2 기능은 추가하지 않았습니다.

수동 확인 순서: 플러그인 실행→개발 앱 connected/15개 목록→검색과 `_` 확인→각 ▶(실제 진동)→off에서 ▶ 차단→트레이 토글 반영/설정 재실행 유지→플러그인 종료/재실행 시 자동 복구→창 닫기 숨김/트레이 열기→두 번째 실행 기존 창 표시→종료. macOS는 메뉴 막대/template icon/Dock 재열기도 확인합니다.
