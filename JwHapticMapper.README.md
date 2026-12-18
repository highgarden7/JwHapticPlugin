# highgardenHaptic — 마우스 활성화 리마인드 (v6)

.NET 8 WPF-UI 트레이 앱. 전역 마우스 입력과 Claude Code/Codex hook을 로컬 Logi 플러그인의 HTTP 햅틱 API로 연결합니다. 앱 패키지는 WPF-UI만 사용하며, hook 테스트 프로젝트에 xUnit을 사용합니다.

최신 마우스 활성화 리마인드·v6 기본값·취소 hook·검증 순서는 [MOUSE-REMINDER.md](MOUSE-REMINDER.md)를 참고하세요. v1–v5 설정은 원본 백업 후 v6로 변환됩니다.

진단 이벤트 로그의 표시 버퍼·가상화·필터·데이터 한계와 검증 결과는 [DIAGNOSTICS.md](DIAGNOSTICS.md)에 정리했습니다.

덕킹·반복 알림의 이전 구현 기록은 [AGENT-DUCKING.md](AGENT-DUCKING.md), 에이전트별 매핑은 [PER-AGENT-MAPPINGS.md](PER-AGENT-MAPPINGS.md), 초기 hook 구현은 [AGENT-HOOKS.md](AGENT-HOOKS.md)를 참고하세요. 현재 저장 형식은 v6입니다.

```powershell
dotnet build JwHapticMapper.sln
dotnet run --project src/JwHapticMapper/JwHapticMapper.csproj
dotnet run --project tools/MapperSmoke/MapperSmoke.csproj
```

창을 닫으면 트레이로 숨깁니다. 더블클릭으로 복원하고 트레이 `종료`로 끝냅니다. 단일 인스턴스 Mutex를 사용합니다.

## 파일 구조

```text
JwHapticMapper.sln
src/JwHapticMapper/
  App.xaml(.cs)                    WPF 수명주기, 트레이, 서비스 연결
  Input/MouseHook.cs               전용 메시지 루프, WH_MOUSE_LL
  Input/MouseEvent.cs              원시 입력, 좌표, 수식키 스냅샷
  Input/GestureMachine.cs          제스처 및 휠 상태 머신
  Input/ForegroundMonitor.cs       WinEvent foreground 감지, 프로세스/전체화면 검사
  Haptics/HapticDispatcher.cs      규칙 선택, HTTP, 비동기 시퀀스, 통계
  Config/AppConfig.cs              v2 모델, 검증, v1 마이그레이션, 원자적 저장
  Config/ConfigWatcher.cs          외부 변경 debounce와 재로드
  Config/AppLog.cs                 예외/경고 로그
  UI/StatusWindow.xaml(.cs)        프로필·규칙·시퀀스·임계값 편집, 미리느끼기
  UI/RuleEditor.cs                 적용 상태에서 분리한 편집 초안
  config.default.json             새 파일의 완전한 기본값
  config.v2.example.json          Default, VS Code, Browser 전체 예시
tools/MapperSmoke/                 패키지 없는 자동 검증
```

기존 플러그인 코드/API는 수정하지 않습니다. `src/Directory.Build.targets`는 플러그인의 기본 소스 검색에서 Mapper 폴더를 제외합니다.

## 스레드와 상태

- 훅 전용 스레드: 원시 입력을 값 형식으로 bounded Channel에 넣고 CallNextHookEx로 넘깁니다. injected 입력과 버튼을 누르지 않은 이동은 무시합니다. 버튼 상태, 좌표와 Ctrl/Shift/Alt만 수집하며 HTTP/로그/프로필 조회/제스처 판별은 하지 않습니다. 휠은 ±120 누적 단위입니다.
- 디스패처: 5ms 주기 비동기 소비. 큐 32개, DropOldest, 입력 나이 150ms 제한. 오버플로 기록도 별도 bounded Channel로 전달해 훅에서 앱 잠금을 잡지 않습니다. 유실·프로필/창 변경·설정 변경·전체 on/off 변경 시 제스처 상태를 초기화하고 진행 중 액션을 취소합니다.
- 제스처: LeftDown은 즉시 발생합니다. 정상 LeftUp 뒤 두 번째 LeftDown에서 OS 더블클릭 시간/사각형 기준 DoubleClick을 추가합니다. 왼쪽 버튼을 이동 없이 기본 500ms 누르면 LongPress 한 번. 누른 마우스 버튼의 이동이 OS 드래그 기준을 넘으면 DragStart, 해당 버튼 해제에 DragEnd를 발생시킵니다. 동시 여러 버튼에서는 먼저 누른 버튼을 드래그 기준으로 사용합니다.
- 휠: Default 설정의 최근 200ms에 4틱까지 느림. 초과하면 멈춤(기본 150ms)까지 억제합니다. 선택한 끝 파형은 빠른 스크롤이 끝날 때만 한 번 재생합니다. 각 규칙의 최소 간격도 적용되므로 모든 느린 노치를 원하면 WheelUp/Down 간격을 0으로 설정하세요.
- 실행 작업: 규칙별 비동기 작업이 waveform/delay 단계를 실행합니다. 같은 규칙 재발동은 기존 작업을 취소한 뒤 재시작합니다(throttle 통과 시). Default의 전체 시퀀스 상한은 기본 1500ms이며 HTTP 대기까지 포함한 실제 실행에도 취소 타이머를 적용합니다. 다른 이벤트와 health 검사는 시퀀스를 기다리지 않습니다.
- 연결 검사: 별도 비동기 루프가 약 2초마다 health/waveforms를 확인합니다. 앱 전체에서 HttpClient 하나를 재사용하며 타임아웃은 500ms입니다. 없는 파형의 규칙은 실행하지 않고 로그에 경고합니다. 404도 같은 방식으로 비활성화하며 다음 정상 목록 검사에서 재평가합니다.
- 포그라운드: WPF 메시지 루프에 SetWinEventHook(EVENT_SYSTEM_FOREGROUND)를 설치합니다. 콜백은 변경 플래그만 기록합니다. 별도 worker가 50ms 간격으로 플래그를 확인하고, 창 크기는 최대 150ms 주기로 재검사합니다. 프로세스 이름은 대소문자를 구분하지 않습니다. 모니터 전체를 덮는 창에서는 전체화면 자동 정지를 적용합니다. 전환/정지 시 남은 시퀀스도 취소합니다.
- UI: 250ms 스냅샷 갱신. 최근 200개 기록에서 필터에 맞는 마지막 10개, 최근 100개 HTTP 응답의 평균/최대를 표시합니다. 지연은 원시 입력부터 응답까지이며 시퀀스의 후속 응답에는 단계 지연도 포함됩니다. 물리적 진동 시작 시각은 아닙니다.

## 설정과 편집

실제 설정: `%APPDATA%\JwHapticMapper\config.json`.
로그: `%APPDATA%\JwHapticMapper\logs\yyyy-MM-dd.log`.

v1 `mappings`는 동일한 enabled/waveform/간격을 가진 Default 규칙으로 옮깁니다. 원본은 `config.v1.bak`에 백업하며 기존 백업을 덮어쓰지 않습니다. 기존 사용자 설정에 새 기본 패턴을 강제로 적용하지 않습니다.

완전한 v2 예시는 `src/JwHapticMapper/config.v2.example.json`입니다. Default와 VS Code/Browser 프로필, 정확한 Ctrl 매칭, 제스처, waveform/delay 시퀀스를 모두 포함합니다. 예시 파일은 실제 사용자 설정에 자동 적용하지 않습니다.

규칙은 trigger type과 **정확한** modifiers 집합으로 구별합니다. 빈 배열은 수식키 없음입니다. 프로필 자체 규칙이 동일한 Default 키를 덮어쓰며, disabled 규칙도 덮어씁니다. 더 구체적인 프로필 규칙을 먼저 선택하고, inheritDefault=true일 때 없는 키만 Default에서 찾습니다. 프로세스가 맞지 않으면 Default를 선택합니다. Default는 삭제하거나 이름을 변경할 수 없습니다.

프로필 추가 후 프로세스 이름을 `Code.exe` 또는 `chrome.exe, msedge.exe`처럼 입력하고 저장하세요. `포그라운드 앱으로 만들기`는 편집 창으로 돌아오기 직전에 관측한 외부 앱을 사용하며 버튼에 대상 이름을 표시합니다. 규칙을 선택하면 오른쪽 시퀀스 리스트를 편집할 수 있습니다. 액션을 Sequence로 선택하고 단계 추가/삭제/위아래 이동 후 저장하세요. ▶는 현재 초안을 시험하며 전체 off/전체화면 정지를 존중합니다.

휠/롱프레스/시퀀스 상한은 임계값 탭의 Default 공통 설정으로 조절합니다. 저장 전까지 초안은 실행 중 규칙에 영향을 주지 않습니다. 저장 시 전체 초안을 검증하고 파일을 교체한 뒤 즉시 적용합니다. 되돌리기는 현재 적용된 설정으로 초안을 복원합니다. 외부 변경은 300ms debounce 뒤 적용하며 잘못된 JSON/스키마는 로그 후 기존 설정을 유지합니다. 정상 외부 변경은 편집 초안도 재로드합니다.

새 기본값만 LeftUp 활성, RightDown damp_collision으로 변경했습니다. Logi 문서에서 가장 낮은 강도로 명시된 waveform이 subtle_collision이고 더 약한 waveform/강도 조절 API가 없으므로 LeftUp에도 사용합니다.

## 직접 확인 체크리스트

1. 매핑 파형/활성/간격 수정→저장→다른 앱 클릭에 즉시 적용. 음수/문자 간격 및 중복 규칙 거부. 수정→되돌리기.
2. 행 ▶, 전체 파형 버튼, 시퀀스 ▶에서 sent 기록 확인. sent 필터 해제로 throttled/dropped/disabled/error 색상 확인.
3. 느린 휠은 노치마다(간격 0), 빠른 휠은 억제, 끝 파형 선택 시 정지 후 한 번 확인.
4. DoubleClick 규칙 활성 후 첫 클릭 진동이 기다리지 않고, 두 번째에서 추가 진동하는지 확인.
5. LongPress 활성 후 500ms 이동 없이 왼쪽 누르기. 한 번만 재생하는지, 움직이면 취소되는지 확인.
6. DragStart/DragEnd 활성 후 버튼 누른 채 드래그→해제. 시작/종료 진동 확인.
7. Ctrl+LeftDown 규칙 추가. 일반 클릭, Ctrl 클릭, Ctrl+Shift 클릭이 정확하게 구분되는지 확인.
8. X1Down 등에 파형→80ms→다른 파형 시퀀스 저장. 실행 중 다른 클릭은 즉시 처리되고 같은 규칙 재발동은 재시작되는지 확인.
9. VS Code/Browser 프로필 저장 후 Code.exe/브라우저 전환. 활성 프로필/프로세스와 상속/덮어쓰기 확인.
10. 전체화면 자동 정지 켠 뒤 F11 전체화면 진입/해제. 상태·진동·진행 중 시퀀스 중단/복구 확인.
11. 외부 config 수정 후 자동 반영, 잘못된 JSON 후 기존 설정 유지, 정상 파일 복원 후 회복 확인.
12. v1 파일이 있는 상태로 실행 후 config.v1.bak과 v2 값 보존 확인. 재실행해 백업이 바뀌지 않는지 확인.
13. 플러그인 중단/재시작 후 disconnected/connected와 입력 정상 동작 확인. 트레이 종료 후 햅틱 중단 확인.

자동 검증은 가짜 HTTP 핸들러와 결정적인 입력/포그라운드 상태를 사용합니다. 실제 진동 체감, OS 입력/전체화면 전환은 위 순서로 직접 확인하세요. 자동화의 injected 마우스 입력은 의도적으로 훅에서 무시됩니다.
