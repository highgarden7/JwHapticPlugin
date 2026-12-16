# Rust 이식 범위와 검증 기록

기준: [C# SPEC](SPEC.md), 기존 C# 소스/테스트. 2026-11-16 작업 기록이며 UI가 비슷하다는 이유만으로 양 OS의 물리 동작 검증을 주장하지 않습니다.

## 이식 범위

| 영역 | Rust 구현 |
|---|---|
| 마우스 | 13종 트리거, 정확한 Ctrl/Shift/Alt, 큐·유효기간·스로틀, 주입 입력 제외 |
| 제스처 | 즉시 LeftDown + 두 번째 DoubleClick, 이동 취소 롱프레스, 버튼별 드래그 |
| 휠 | 최근 양방향 틱 합산, fast latch, stop 1회, 선택 end 파형 |
| 액션 | 공유 waveform/sequence 모델·편집기·실행기, delay 합 검증, 실행 timeout, 마우스 동일 규칙 재발동 취소 |
| 프로필 | 전경 앱, 자기 앱 무시·직전 외부 앱 유지, Default 상속·disabled override, 전체화면 마우스 억제 |
| 에이전트 | Claude/Codex 정규화·raw catalog, auto/tool/heuristic/off, transcript 보조, dedupe, 소스/프로젝트별 매핑 |
| 수신·설치 | localhost47801, 202/백그라운드 분류, 제한·백업·비파괴 병합·미리보기·silent 전달 |
| 우선순위 | Low/High, 즉시 duck·Low 취소/비움, preGap·assumed duration·tail·High 직렬/대기3개 |
| 반복 | approval/question, 최대 횟수, 같은 source/session hook·새 전경 입력·off 취소, 유휴 보류 |
| 리마인드 | 마우스 전용 활성/유휴, 즉시 원래 알림+pending, 반응/handled/superseded/expiry/off, 우선순위+개수 틱 |
| UI | 홈/규칙/웨이브폼/연동/설정, 원본 이벤트·조건·시퀀스·알림 옵션, 진단·트레이·단일 인스턴스 |
| 설정 | v1–v6 migration, 원자적 쓰기, watcher, C# 원본 보존 가져오기 |

## 자동 검증

- Windows `cargo fmt`, `cargo clippy --workspace --all-targets -- -D warnings`, `cargo test --workspace`, TypeScript/Vite 및 Tauri native debug 빌드.
- core 18개: 설정/범위·중복·extensions·마이그레이션, 제스처/프로필/휠, 전체 분류·질문 모드·조건·dedupe, 덕킹·반복·reminder 취소/만료/거리·개수 틱.
- agent 2개: malformed JSON도 큐 수락202·포화503·1MiB413; 임시 설정에서 foreign handler 보존·백업·우리 항목 제거·stale preview 거절.
- app 7개: 원자 저장·invalid 보존, v1 원문 백업, C# 복사 원문 불변, 실제 mock TCP HTTP로 mouse throttle/off, High Low 비움/재개, 중단 Low sequence 부활 금지, 유휴 즉시 알림/반복 보류/14px 무시·15px 활성/리마인드1회.
- plugin 3개: HTTP 계약/500ms timeout, URL segment 인코딩, 연결/404/복구, Content-Length:0.
- macOS `cargo clippy -p jwhaptic-platform --target aarch64-apple-darwin -- -D warnings`: 플랫폼 코드 타입 검사. 실제 Mac 실행 결과가 아닙니다.

## Windows 실제 앱 확인

실제 Tauri WebView2의 IPC와 실행 중인 플러그인에 연결하여 확인했습니다. UI만 mock한 검증과 구분합니다.

- C# 설정 v5 → Rust v6 복사: Default14 / VS Code1 / Browser1 규칙. 기존 사용자 파형/활성값 보존. C# 원본 SHA256 전후 일치, 원본과 이전 Rust 파일의 별도 백업 생성.
- 실제 Windows 훅 상태 정상. 실제 mouse sent 결과와 LeftDown/Up, RightDown/Up, WheelUp/Down, DoubleClick, DragStart/End를 진단 수집에서 관측.
- health 및 파형15개 수신, subtle_collision 테스트 POST 성공. Codex 샘플 approval HTTP→분류→공통 ringing→sent 확인.
- 홈/규칙/웨이브폼/연동/설정에서 viewport1600/1100/900 가로 overflow 없음, JavaScript 오류 없음. 규칙 변경의 저장 활성/되돌리기, 검색·underscore, 진단 상세 JSON·pause/resume 확인.
- 별도 Edge **샘플 IPC fixture**에서 500개 진단 행 중 DOM28개만 렌더링, 스크롤·검색·시퀀스 단계 추가·여러 프로세스명 입력을 확인했습니다. 이 부하 검증은 실제 장치 입력을 500회 발생시킨 결과가 아닙니다.
- 이 확인은 장치의 물리적 파형 완료를 HTTP로 감지했다는 뜻이 아닙니다. 실제 손의 체감은 사용자 확인 대상입니다.

## 의도적인 차이와 남은 확인

- `pluginBaseUrl`과 `legacyImported`는 Rust 루트 확장 필드입니다. C# 원본은 변경하지 않습니다. 기존 Rust의 완성된 설정은 자동 재가져오기로 덮지 않습니다.
- macOS는 listen-only CGEventTap + NSWorkspace/CGWindowList로 구현합니다. 전경 앱은 최대150ms 간격 관측합니다. Windows는 WinEventHook + polling fallback입니다.
- macOS double-click 시간은 NSEvent 설정을 읽지만 공간 기준은8pt, drag 기준4pt의 명시적 대체값입니다. Windows는 시스템 메트릭을 읽습니다. 이 값들이 macOS의 모든 native 앱 감각과 같다는 보장은 없습니다.
- macOS는 Private-state 합성 CGEvent를 제외합니다. Windows의 LLMHF_INJECTED와 모든 합성 입력을 동일하게 식별하는 것은 아닙니다. macOS wheel은 CGEvent line delta를 사용하고 event당128틱을 상한으로 둡니다.
- 기존 Windows 프로필을 사용하기 위해 Mac VS Code/Chrome/Edge/Firefox/Terminal/iTerm 실행 이름을 Code.exe/chrome.exe/msedge.exe/firefox.exe/WindowsTerminal.exe로 대응합니다. 다른 앱은 native 실행 이름을 사용합니다.
- C# 진단의 추정 raw 연결 대신 Rust는 수신 시 부여한 receipt ID를 사용합니다. JSON 상세 확인은 더 정확하지만 로그의 내부 식별 방식은 다릅니다.
- hook 카탈로그는 SPEC의 목록입니다. 실제 제품 버전에서 각 raw hook이 발생하는지는 별도 확인해야 합니다. FileChanged/WorktreeCreate는 disabled, CancelSignal은 UI에서 숨깁니다.
- **Codex 질문 도구 이벤트 수신 여부는 사용자 검증 필요.** auto 모드의 실제 도구 확인만 영속화합니다. 샘플 테스트는 확인됨 상태를 만들지 않습니다. Stop 표시는 응답 종료이며 성공 판정이 아닙니다.
- 사용자의 hook 파일은 이 검증에서 자동 설치/교체하지 않았습니다. 기존 등록이 같은 포트로 전달하면 그대로 수신합니다. 새 취소 hook/원본 hook 등록은 연동 페이지의 미리보기와 확인으로 적용하세요.
- 실제 Mac 앱 실행·입력 권한·장치 체감, 모든 hook의 Claude/Codex 실사용 발생, 무선 절전 이후 리마인드 체감은 수동 확인이 남습니다. 원격 CI는 2026-12-16에 커밋 `7781eb3`의 Windows/macOS 테스트·앱 빌드 통과를 확인한 뒤 제거했고, 이후 푸시 전 로컬 검사로 대체합니다.

## 사용자 체크리스트

1. Logi 플러그인만 켠 상태에서 새 Rust 앱 홈 connected, 클릭·휠·지연 확인.
2. 규칙 변경→저장/되돌리기, Ctrl 조합 정확 일치, double-click 첫 클릭 즉시, long press·drag, 느린/빠른 휠.
3. VS Code/브라우저 전환 및 매퍼 창을 열어도 직전 외부 프로필 유지, 전체화면에서 마우스만 일시정지.
4. 연동 테스트→ringing, 클릭하면서 테스트→덕킹→마우스 재개. 소스 custom/off·cwd 조건·sequence 확인.
5. hook 설치 미리보기/백업 확인 후 승인. 실제 Claude 질문/승인/종료, 실제 Codex 질문과 tool_name/질문 감지 상태 확인.
6. 리마인드 테스트 후 손을 떼고 유휴 대기→원래 알림→반응 구간이 지난 뒤 움직여 1회 재생. 반응 구간 즉시 움직임/답변·도구 실행/global off에서는 pending 취소 확인.
7. 진단 source/결과·검색·묶음·일시정지·JSON 복사·화면 지우기(파일 유지), 트레이 숨김/열기/토글/종료·대기 점.
