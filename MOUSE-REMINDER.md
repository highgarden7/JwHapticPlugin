# 마우스 활성화 리마인드 · 설정 v6

## 동작과 스레드

기존 실행 조건을 통과한 알림은 마우스 상태와 관계없이 기존 High 큐로 즉시 전달한다. 유휴가 끝날 때까지 최초 알림을 미루지 않는다. 기존 덕킹 앞 공백·High 순서·매핑 활성·전체 on/off·연결·throttle·전경 무시 조건은 유지한다.

1. **훅 스레드**: 비주입 마우스 이동/버튼/휠의 마지막 시각과 좌표를 기록한다. 평소에는 거리 계산·이벤트 큐잉·HTTP·로그·할당이 없다. 버튼이 눌린 이동의 기존 제스처 큐 경로는 유지한다. 대기가 있을 때만 활성화 거리를 계산한다.
2. **디스패처**: 실제 High 재생 시작 때 Active면 최초 재생만, Idle이고 대상 이벤트면 `pending`을 등록한다. 반응 시간 안에 움직이면 `acknowledged`, 같은 source/session의 처리·진행 신호면 `cancelled`, 시간 초과면 `expired`로 정리한다.
3. **복귀**: 이동 임계값 또는 클릭/휠로 활성화되면 400ms 뒤 남은 항목을 High 큐로 보낸다. 기존 덕킹 앞 공백 150ms와 큐 대기는 추가될 수 있다. 대기 중에도 취소/만료를 다시 확인하고, 실제 실행 직전에 가장 높은 패턴을 선택한다.
4. **배치 재생**: approval > question > idle > stop 순서의 패턴 1회 + 나머지 개수 틱(최대 3개, 각 앞에 120ms). 실제 액션 실행이 성공하면 해당 배치를 비우고 `reminded`로 기록한다. 실패한 경우 대기를 보존해 다음 마우스 활성화를 기다린다.
5. **반복**: 리마인드가 켜져 있고 유휴/대기 중이면 기존 반복의 횟수를 소비하지 않고 보류한다. 해당 대기를 인지·취소하거나 리마인드할 때 같은 세션의 반복을 정리한다. 전체 off는 모두 `cancelled: off`로 비운다.

이미 시작한 High 액션은 기존 덕킹 정책에 따라 끝까지 실행한다. 처리 신호는 대기와 아직 시작하지 않은 리마인드를 취소하며, 플러그인 재생 취소 API를 호출하지 않는다.

작은 왕복 떨림이 쌓여 활성화되는 것을 피하려고 이동량은 **누적 순변위**로 계산한다. 예를 들어 한 방향 8px+7px는 활성화되며, 같은 자리로 돌아오는 1px 왕복은 활성화되지 않는다. 이는 경로 길이 합 대신 떨림 억제를 우선한 구현 선택이다. 미세 이동도 마지막 입력 시각은 갱신하지만, 이미 등록된 대기는 클릭/휠·임계값 이동 전까지 유지한다.

리마인드의 유휴/활성화/반응 판정에는 키보드 훅·키보드 입력·GetLastInputInfo를 사용하지 않는다. 기존 Ctrl/Shift/Alt 마우스 매핑과 기존 반복/전경 무시 옵션의 입력 정책은 유지한다. 마우스 움직임으로 파지 가능성을 추정하는 기능이며 물리적 접촉 센서를 사용하는 것은 아니다.

## 기본 설정

`agentMappings.options.reminder`:

```json
{
  "enabled": true,
  "idleSec": 20,
  "activateMovePx": 15,
  "activateDelayMs": 400,
  "reactionWindowMs": 2000,
  "countTicks": true,
  "maxPendingMin": 30,
  "stopExpireMin": 10,
  "events": {
    "approval": true,
    "question": true,
    "idle": true,
    "stop": false,
    "subagentStop": false
  }
}
```

[새 기본 config](src/JwHapticMapper/config.default.json), [전체 v6 예시](src/JwHapticMapper/config.v6.example.json). v5는 `config.v5.bak`으로 원본 백업 후 v6로 변환한다. 기존 백업이 있으면 timestamp를 붙인다. v1–v4도 기존 변환을 거쳐 v6로 올라간다. 취소 전용으로 예약된 `raw.PostToolUse`/`raw.UserPromptSubmit`의 이전 매핑·개별 옵션은 마이그레이션에서 제거하며 원본 백업에 보존한다. 그 외 매핑과 마우스 프로필 값은 유지한다.

대기는 메모리에 최대 128개이며 초과 시 가장 오래된 항목을 `expired: capacity`로 정리한다. 설정 적용 시에는 `cancelled: settings`, 홈의 지금 비우기는 `cancelled: manual`이다. 종료/재시작 후에는 대기를 복원하지 않는다. 여러 항목을 배치로 알린 뒤에는 각 항목을 `reminded`로 정리하며 개별 패턴을 모두 재생하지 않는다. `subtle_collision`이 제공되지 않으면 개수 틱을 생략한다.

## 공식 문서 확인과 정책상 추정

- **Claude**: `PostToolUse`는 성공한 도구 실행 후 발생하며 `tool_name`, `tool_input`, `tool_response`, `tool_use_id`를 제공한다. `UserPromptSubmit`에는 `prompt`가 있다. 공통 `hook_event_name`, `session_id`, `cwd`로 처리 신호를 연결한다. [공식 hooks reference](https://code.claude.com/docs/en/hooks)
- **Codex**: 두 이벤트가 지원되며, `PostToolUse`는 지원 도구가 결과를 낸 후 발생한다. Bash의 비정상 종료도 포함한다. `tool_name`, `tool_use_id`, `tool_input`, `tool_response`, `turn_id`가 있으며 `UserPromptSubmit`에는 `prompt`, `turn_id`가 있다. 공통 `hook_event_name`, `session_id`, `cwd`를 사용한다. [공식 hooks](https://learn.chatgpt.com/docs/hooks)

**추정/정책**: 두 이벤트는 특정 승인 버튼을 눌렀거나 특정 질문에 답했음을 보장하는 필드가 아니다. 요청대로 같은 source/session의 모든 대기 approval/question을 처리된 것으로 간주한다. 다른 도구 실행이나 새 프롬프트도 취소할 수 있다. tool_use_id/turn_id로 특정 질문과 결합하는 방식은 이번 범위에 포함하지 않는다. session_id가 없으면 처리/진행 신호로 다른 대기를 취소하지 않는다. Codex 도구 hook의 지원 경로에는 예외가 있으므로 실제 수신은 사용자가 검증해야 한다. 기존 질문 도구 이벤트 수신 여부도 사용자 검증이 필요하다.

`CancelSignal`은 매핑 목록/원본 이벤트 목록에 노출하지 않는다. pipeline에서 분류 후 전용 제어 큐로 전달하며 High 재생 큐로 보내지 않는다. 진단의 원본 표시 캐시와 행에서도 숨기고, 실제 취소된 기존 알림의 `cancelled / handled`만 표시한다. 파일의 기존 hook 수신 로그는 유지한다.

## 설치 후 hook 설정 예시

실제 생성된 전체 JSON(기존 사용자 항목이 없는 경우): [Claude settings.json 예시](examples/reminder-hooks.claude.json), [Codex hooks.json 예시](examples/reminder-hooks.codex.json). [전달 스크립트](examples/reminder-forward.ps1)도 포함한다. 실행 PC의 `%APPDATA%` 경로에 따라 인코딩된 명령은 달라진다.

- Claude 등록: Stop / Notification / PreToolUse(AskUserQuestion) / SubagentStop / **PostToolUse / UserPromptSubmit**.
- Codex 등록: Stop / PermissionRequest / PreToolUse(질문 도구 matcher) / **PostToolUse / UserPromptSubmit**. Windows 명령은 `commandWindows`에 지정한다.
- 두 취소 이벤트는 matcher 없이 등록한다. 기존 JSON 병합·timestamp 백업·JwHapticMapper 소유 항목만 제거하는 방식을 유지한다.
- curl은 `-m 1` 네트워크 제한, stdout/stderr 폐기, 실패 시에도 전달 스크립트 `exit 0`이다. 기존 shell 준비 시간용 외곽 hook timeout 3초는 유지한다. 결정/차단 JSON은 출력하지 않는다.

실제 사용자 설정/hook 파일은 이번 개발에서 변경하지 않았다. 새 앱 실행 후 **연동 → 각 에이전트의 hook 설치 → 미리보기 확인**, Codex는 `/hooks` 신뢰 검토를 다시 진행해야 취소 신호를 받는다.

## 변경 파일과 검증

- `Input/MouseActivityTracker.cs`, `MouseHook.cs`: 마우스 전용 상태·임계값·할당 없는 이동 관찰 연결.
- `Haptics/PendingReminderQueue.cs`, `HapticDispatcher.cs`, `AlertScheduling.cs`: 대기/취소/반응/만료/배치·High 실행·반복 보류.
- `Agents/AgentEventClassifier.cs`, `AgentPipeline.cs`, `HookInstaller.cs`: 취소 정규화·전용 큐·등록 이벤트 추가.
- `Config/AgentMappings.cs`, `AppConfig.cs`: v6 옵션·검증·백업 마이그레이션.
- `UI/ViewModels/ReminderOptionsViewModel.cs`, 연동/홈/진단 ViewModel·XAML, `TrayIcons.cs`, `App.xaml.cs`: 옵션 편집, 유휴 대기 테스트, 대기 수/비우기, 점 배지, 상태와 사유 표시.
- `tests/AgentHooks.Tests/ReminderTests.cs`: 가상 시계·마우스·hook을 주입한 상태/취소/세션/순서/틱/반복/실제 디스패처 검증. 기존 테스트·마우스/UI/배포 smoke도 v6에 맞춘다. 외부 패키지를 추가하지 않았다.

빌드 경고·오류 0, `dotnet test` **92개 통과**. 기존 마우스 smoke 25개, 배포 smoke 8개, UI 옵션 저장/되돌리기와 1600/1100/900px 렌더 검사를 통과했다. 일반 이동 추적 10,000회에서 관리 힙 할당 0바이트도 검사한다.

확인 순서:

1. 새 빌드 실행 후 v5 백업/v6 값, 햅틱 on·승인 매핑 활성과 플러그인 연결을 확인한다.
2. 연동의 **리마인드 테스트**를 누르고 마우스에서 손을 뗀다. 기본 20초 유휴 후 샘플 approval이 즉시 울리고 홈/트레이에 대기가 보인다.
3. 첫 재생 후 2초가 지난 뒤 15px 이상 움직여 한 번 더 울리는지 확인한다. 2초 안에 움직이는 테스트에서는 `acknowledged`만 남아야 한다.
4. 실제 에이전트에서 승인/질문 후 응답하거나 도구를 실행해 `cancelled: handled`, 같은 세션 stop/새 질문으로 `superseded`를 확인한다.
5. 여러 세션의 대기 우선순위/개수 틱, 만료, 홈 비우기, 전체 off를 확인하고 기존 클릭·휠·제스처도 비교한다.

검증은 임시 설정과 가짜 플러그인으로 수행했다. 실행 중인 Release 앱은 유지했으며 새 빌드는 `src/JwHapticMapper/bin/Debug/net8.0-windows/JwHapticMapper.exe`에 있다.
