# 에이전트별 햅틱 매핑 · 설정 v4

마우스 규칙은 `profiles[].rules`에 유지하고 에이전트 설정은 `agentMappings`로 분리했다. 액션 타입 `HapticAction`과 기존 비동기 시퀀스 실행기·HttpClient·플러그인 POST 코드는 재사용한다. `Input/`의 마우스 훅·제스처 코드는 변경하지 않았다.

## v4 전체 스키마 예시

- [전체 v4 예시 JSON](src/JwHapticMapper/config.v4.example.json): Default / VS Code / Browser, 공통 5개, 에이전트별 상속·직접 지정·끄기, 프로젝트 조건, 원본 이벤트, 알림 옵션을 모두 포함한다.
- [새 설정의 기본값 전체](src/JwHapticMapper/config.default.json): 원본 이벤트는 모두 꺼짐이다. 이 예시들은 실제 사용자 설정에 덮어쓰지 않았다.

에이전트 부분의 기본 구조:

```json
{
  "agentMappings": {
    "common": {
      "approval": {"waveform":"ringing"},
      "question": {"sequence":[{"waveform":"knock"},{"delayMs":120},{"waveform":"knock"}]},
      "stop": {"waveform":"damp_state_change"},
      "idle": {"waveform":"knock"},
      "subagentStop": null
    },
    "claude": {
      "question": {
        "mode":"inherit",
        "conditions":[{"cwdContains":"stayg","action":{"waveform":"ringing"}}]
      },
      "raw.PreCompact": {"mode":"custom","action":{"waveform":"damp_state_change"},"conditions":[]}
    },
    "codex": {
      "stop":{"mode":"custom","action":{"waveform":"completed"},"conditions":[]},
      "raw.SubagentStop":{"mode":"off","action":{"waveform":"completed"},"conditions":[]}
    },
    "options": {
      "suppressWhenForeground":{"enabled":false,"processNames":["Code.exe","WindowsTerminal.exe"],"activeInputSeconds":10},
      "dedupe":{"enabled":true,"attentionMs":1500,"codexQuestionMs":3000},
      "ruleOptions":{}
    }
  }
}
```

`agents.codexQuestionDetection`와 `agents.questionEndings`는 기존 위치를 유지한다. 포그라운드 프로세스·입력 시간은 위 options로 이동한다. `ruleOptions`는 v3의 개별 `minIntervalMs`와 포그라운드 무시 플래그를 보존하는 선택적 호환 메타데이터다. 키는 `common:stop`, `claude:stop` 등이며 값은 `{ "minIntervalMs": 300, "suppressWhenForeground": false }`다.

해석 순서: **지원 여부 → off → 위에서부터 첫 프로젝트 조건 → custom 액션 또는 common 액션**. `cwdContains`는 대소문자 무시 부분 문자열 비교이며 조건 순서를 보존한다. `inherit`에서도 조건은 공통보다 우선한다. `off`는 조건까지 끈다. common의 null/누락은 꺼짐이며, 에이전트 항목 누락은 정규화 이벤트에서 inherit, 원본 이벤트에서 off다. 활성 앱 프로필과 무관하게 이 전역 매핑을 사용한다.

다른 에이전트용 원본 이벤트가 수동 설정에 들어 있어도 UI 저장 시 삭제하지 않으며 읽기 전용 행으로 보존한다. 실행과 등록은 지원 여부 검사에서 차단한다.

예전 규칙의 개별 옵션은 같은 source/event가 있으면 그 값을, 없으면 common/event 값을 사용한다. 공통 포그라운드 토글을 변경하면 기존 개별 무시 플래그를 초기화하고 공통 설정으로 통일한다. 개별 간격은 유지한다. 해당 예외가 있으면 UI에 설명을 표시한다. 중복 억제 0ms는 해당 시간창의 억제를 끈다. 시퀀스 실행 상한은 기존 `Default.sequenceMaxMs`를 따른다.

## 문서로 확인한 원본 이벤트

2026-11-13에 [Claude Code 공식 hooks 문서](https://code.claude.com/docs/en/hooks)와 [OpenAI Docs · Codex hooks](https://developers.openai.com/codex/hooks)를 다시 확인했다. 아래는 정규화에 쓰는 이벤트를 source별로 제외한 목록이다. 원본 이름에는 추정으로 추가한 항목이 없다.

| 에이전트 | 원본 이벤트 |
|---|---|
| Claude | SessionStart, Setup, UserPromptSubmit, UserPromptExpansion, PermissionRequest, PermissionDenied, PostToolUse, PostToolUseFailure, PostToolBatch, MessageDisplay, SubagentStart, TaskCreated, TaskCompleted, StopFailure, TeammateIdle, InstructionsLoaded, ConfigChange, CwdChanged, DirectoryAdded, FileChanged, WorktreeCreate, WorktreeRemove, PreCompact, PostCompact, PreModelSwitch, PostModelSwitch, Elicitation, ElicitationResult, SessionEnd |
| Codex | SessionStart, SessionEnd, PreCompact, PostCompact, SubagentStart, SubagentStop, PostToolUse, UserPromptSubmit, PreModelRequest, PostModelRequest, Interrupt |

정규화에는 Claude의 Stop/Notification/PreToolUse(AskUserQuestion)/SubagentStop, Codex의 Stop/PermissionRequest/PreToolUse(질문 도구)를 사용한다. 기존 Codex 분류를 유지해 `SubagentStop`은 고급 원본에서만 설정한다. Codex의 정규화 idle/subagentStop 행은 비활성화하고 이유를 표시한다. UserPromptSubmit은 원본 이벤트이며 질문 판별에 사용하지 않는다.

### 관찰 전용 등록 제한

다음 두 Claude 이벤트는 문서상 존재하지만 이번 무출력 전달 방식으로 안전하게 관찰할 수 없어, UI에 사유를 표시하고 비활성화했다.

- **WorktreeCreate**: 등록하면 기본 git 워크트리 생성을 대체하고 반환 경로가 필요하다.
- **FileChanged**: 감시 파일 이름 matcher를 명시해야 한다. 임의 파일 감시는 추가하지 않았다.

`MessageDisplay`는 문서상 `displayContent`를 생략하면 원문을 유지한다. 이 앱은 stdout/결정 출력을 만들지 않으므로 관찰용으로 지원한다. 스트리밍 배치마다 빈번히 발생할 수 있어 기본 off로 둔다.

이 제한은 설정에서 custom을 수동 지정해도 설치·실행 모두에 적용한다. 다른 원본 이벤트는 초기 off이며 활성 패턴 또는 조건이 있는 항목만 hook 설치 미리보기에 추가된다. Stop에는 matcher를 넣지 않고, Codex PermissionRequest도 기존대로 matcher를 생략한다. 설치는 여전히 사용자 확인·타임스탬프 백업·기존 hook 보존 절차를 사용한다. 원본 설정을 바꾼 뒤 **저장 → hook 설치**로 등록을 갱신해야 한다. 자동으로 사용자 hook 파일을 변경하지 않는다.

공식 문서 지원과 실제 설치된 CLI 버전의 지원 여부는 다를 수 있다. 실제 Codex 질문 도구의 PreToolUse 전달 여부는 여전히 **질문 도구 이벤트 수신 여부는 사용자 검증 필요**다. auto/tool/heuristic/off 동작을 유지한다. 그룹 테스트 JSON의 `jwHapticMapperTest`는 이 앱의 샘플 표식이며 공식 payload 필드가 아니다. 샘플은 도구 이벤트 확인 상태를 바꾸지 않는다.

## 마이그레이션 결과

- 시작 시 v3 원본을 `%APPDATA%\JwHapticMapper\config.v3.bak`으로 보관한 뒤 v4를 저장한다. 이미 백업이 있으면 타임스탬프·고유 접미사를 붙인다.
- v1/v2도 원본 버전별 백업 후 v4로 전환한다.
- source=any 규칙은 common으로 이동하며 비활성 규칙은 null이다.
- source=claude/codex 규칙은 해당 에이전트 custom, 비활성은 off로 변환한다. 원래 액션도 보존한다.
- 에이전트 트리거는 mouse rules에서 제거한다. 마우스 액션·활성·수식키·순서·임계값은 보존한다.

실제 변환기로 만든 [v3 입력 전체](examples/agent-migration.v3.json)와 [v4 결과 전체](examples/agent-migration.v4.json):

| v3 규칙 | v4 결과 |
|---|---|
| AgentDone / any / completed / 71ms / 포그라운드 무시 | common.stop=completed, ruleOptions.common:stop에 간격·무시 플래그 보존 |
| AgentDone / claude / knock / 99ms | claude.stop custom=knock, 간격 99ms 보존 |
| AgentQuestion / codex / 비활성 / ringing | codex.question off, 원래 ringing 액션 보존 |

## 변경 파일과 구조

- `Config/AgentMappings.cs`: v4 모델·검증·카탈로그·v3 변환. `AppConfig.cs`: 버전·백업·마우스 규칙 분리.
- `Agents/AgentMappingResolver.cs`: 부작용 없는 해석기. classifier/pipeline은 원본 분류와 설정 가능한 중복 억제를 연결한다.
- `Agents/AgentTestSamples.cs`: UI 샘플 생성. `AgentHttpServer.cs`, `HookInstaller.cs`: 원본 등록과 테스트 포트 주입. 앱의 기본 수신 주소는 계속 127.0.0.1:47801이며, 포트 주입은 테스트를 실행 중인 앱과 분리하기 위한 것이다.
- `Haptics/HapticDispatcher.cs`: 에이전트 매핑 결과를 기존 실행기에 전달하고 적용 출처를 로그 행에 추가한다. 마우스 선택/실행 및 플러그인 HTTP 요청 코드는 유지한다.
- `UI/ActionEditor.xaml(.cs)`, `ActionEditorViewModel.cs`: 마우스·공통·에이전트·조건에서 공유하는 웨이브폼/시퀀스 편집기.
- `UI/AgentMappingRow.xaml(.cs)`, `AgentMappingEditorViewModel.cs`: 그룹 행, 모드, 프로젝트 조건 편집·정렬·테스트·알림 옵션.
- 연동/규칙/설정/이벤트 로그 페이지 및 기존 ViewModel: 이동·초안·저장/되돌리기·샘플 연결. 기존 타이포·중립색 칩·고스트 재생·CardExpander 스타일을 유지한다.
- `tests/AgentHooks.Tests/`: 해석·마이그레이션·원본 등록·서버→분류→조건→시퀀스·샘플 상태 테스트.
- `tools/MapperUiSmoke`, `tools/MapperSmoke`, `tools/Distribution`: v4 검증·전체 예시 생성·호환 확인. 새 NuGet 패키지는 없다.

## 검증과 사용 순서

```powershell
dotnet build JwHapticMapper.sln -c Release
dotnet test JwHapticMapper.sln -c Release
dotnet run --project tools/MapperSmoke -c Release
dotnet run --project tools/MapperUiSmoke -c Release
dotnet run --project tools/MapperUiSmoke -c Release -- --layout
```

1. 새 빌드 실행 후 v3 백업과 v4의 마우스 rules 보존을 확인한다.
2. 연동에서 공통 패턴을 바꾸고 source별 상속/직접/끄기를 비교한다. 행 ▶는 초안의 유효 액션을 미리 재생한다.
3. 조건 두 개를 추가해 순서를 바꾸고 테스트 경로를 지정한다. 조건별 ▶는 그 조건의 액션을 직접 재생한다.
4. 저장한 뒤 source 그룹의 테스트 이벤트·프로젝트 경로를 선택하고 테스트한다. 이 버튼은 로컬 수신 서버로 보내 분류→실제 매핑→진동까지 확인한다. 저장 전에는 전체 경로 테스트를 막고 저장 안내를 표시한다.
5. 이벤트 로그에서 source, 프로젝트, 원본 hook/tool, 적용된 매핑(공통/직접/조건)을 확인한다.
6. 고급 원본 이벤트를 활성화하고 저장→hook 설치 미리보기에서 추가 등록을 확인한다. Codex에서는 /hooks 검토·신뢰가 필요하다.
7. 포그라운드 무시와 중복 억제 시간을 바꾸고, 실제 에이전트 이벤트 및 기존 마우스 동작도 확인한다.

자동 검증은 임시 설정·독립 loopback 포트·가짜 플러그인을 사용한다. 실제 사용자 config/hook 파일은 이번 작업에서 수정하지 않았다. UI 렌더링은 1600/1100/900 폭과 펼친 시퀀스·조건·원본 그룹을 검사하며 결과는 `artifacts/UIRefreshLayout/`에 생성된다.

검증 결과: Release 빌드 경고·오류 0, `dotnet test` 71개 전체 통과, UI smoke 42개, 마우스 smoke 25개, 배포 호환 smoke 8개 통과. 전송 테스트도 독립 포트로 실행해 현재 트레이 앱을 중단할 필요가 없다.
