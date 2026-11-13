# Claude Code / Codex 햅틱 연동

이 문서는 v3 구현 당시의 기록입니다. 현재 v4의 에이전트별 매핑·원본 이벤트·마이그레이션은 [PER-AGENT-MAPPINGS.md](PER-AGENT-MAPPINGS.md)를 참고하세요.

앱을 최신 빌드로 다시 실행한 뒤 **연동 → 테스트 이벤트 보내기**로 수신부터 진동까지 확인한다. hook 설치/제거는 별도로 **미리보기 → 확인**해야 적용된다. 개발·자동 테스트에서는 실제 사용자 hook 파일을 수정하지 않는다.

## 문서에서 확인한 내용

2026-11-13 기준 공식 문서:

- [Claude Code hooks](https://code.claude.com/docs/en/hooks): 공통 `hook_event_name`, `session_id`, `cwd`, `transcript_path`; `Stop.last_assistant_message`; `Notification.notification_type`의 `permission_prompt`, `idle_prompt`; `PreToolUse.tool_name`과 `AskUserQuestion`; `SubagentStop`. Windows PowerShell hook 셸 선택도 문서에 있다.
- [Codex hooks](https://developers.openai.com/codex/hooks): 공통 `hook_event_name`, `session_id`, `cwd`, `transcript_path`; `Stop.last_assistant_message`; `PreToolUse`/`PermissionRequest`의 `tool_name`, `tool_input`; Windows `commandWindows`; hook `timeout`(초); `/hooks`에서 변경된 hook의 검토·신뢰 절차.

`PermissionRequest`는 승인 **요청 발생**, `Stop`은 **응답 종료**다. 성공 여부나 승인 결과를 의미하지 않는다. `UserPromptSubmit`은 질문 감지에 사용하지 않는다. Stop 등록에는 matcher를 넣지 않으며 PermissionRequest는 matcher를 생략한다.

### 검증 범위와 추정

- Codex의 질문 도구 matcher `(^|__)(request_user_input|request_user_input_async)$`는 요청한 탐지 전략이다. 실제 버전/실행 환경에서 그 도구가 PreToolUse로 노출되는지는 **질문 도구 이벤트 수신 여부는 사용자 검증 필요**. 이벤트 로그의 원본 `hook_event_name`, `tool_name`으로 확인한다.
- Codex 문서가 모든 Windows 호스트의 바깥 실행 셸을 보장하지는 않는다. 명시적인 cmd → PowerShell 전달 명령을 사용하며, cmd/Windows PowerShell 각각에서 원본 UTF-8 바이트 전달·stdout/stderr 무출력·오프라인 종료 코드 0을 자동 검증했다. 실제 Codex/Claude 세션에서 설치 후 확인은 별도다.
- Claude transcript JSONL은 안정적인 메시지 인터페이스라고 가정하지 않는다. 마지막 assistant의 `message.content` 문자열/텍스트 블록 배열만 최선의 노력으로 읽고, 실패하면 응답 종료로 처리한다. 로컬 절대 경로의 `.jsonl`에 한정해 마지막 2MB까지 읽는다.
- 질문 문장 휴리스틱은 확정 판정이 아니다. 코드 블록을 제외한 마지막 유효 줄의 물음표 또는 설정한 한국어 어미를 사용한다.

## 설정 v3

전체 기본값은 [config.default.json](src/JwHapticMapper/config.default.json), Default/VS Code/Browser 예시는 [config.v3.example.json](src/JwHapticMapper/config.v3.example.json)에 있다. 기존 v2 마우스 프로필·규칙은 보존하고 Default에 에이전트 규칙만 추가한다. 원본은 `%APPDATA%\JwHapticMapper\config.v2.bak`에 백업하며, 같은 이름이 이미 있으면 타임스탬프를 붙인다. v1도 기존 마우스 매핑을 보존하며 v3로 변환한다.

추가 필드 예시:

```json
{
  "version": 3,
  "agents": {
    "codexQuestionDetection": "auto",
    "questionEndings": ["할까요?", "할까요", "인가요", "인가요?", "주세요", "주시겠어요", "하시겠습니까", "할래요"],
    "foregroundProcesses": ["Code.exe", "WindowsTerminal.exe"],
    "activeInputSeconds": 10
  }
}
```

`auto`는 질문 도구 수신 전에는 Stop 메시지 휴리스틱, 수신 후에는 도구 감지를 쓴다. 확인 여부는 `agent-observations.json`에 저장되어 재시작 후에도 유지된다. `tool`은 도구만, `heuristic`은 Stop 문장만, `off`는 질문 분류를 끈다. 연동 카드에서 현재 모드와 확인 상태를 보여준다.

Default 규칙 예시:

```json
{
  "trigger": {
    "type": "AgentQuestion",
    "modifiers": [],
    "source": "any",
    "ignoreWhenForeground": false
  },
  "action": {
    "sequence": [{"waveform":"knock"}, {"delayMs":120}, {"waveform":"knock"}]
  },
  "enabled": true,
  "minIntervalMs": 300
}
```

기본값: 승인 대기 `ringing`, 질문 `knock → 120ms → knock`, 응답 종료 `damp_state_change`, 입력 대기 `knock`, 서브에이전트 완료 비활성. `/waveforms`에 없는 파형은 경고 후 실행하지 않는다. source가 지정된 규칙은 `any`보다 우선한다. 에이전트 규칙은 항상 Default에서 평가하며 앱 전환·전체화면에 의해 취소되지 않는다. 전체 on/off와 각 규칙의 ‘포그라운드면 무시’는 적용한다.

중복 억제: source/session별 질문·승인 직후 1.5초의 응답 종료를 버린다. Codex 질문 뒤 응답 종료는 3초까지 버린다. 세션 ID가 없으면 세션 간 오탐을 피하기 위해 중복 억제하지 않는다.

## 설치되는 hook 예시

`C`는 설치 미리보기에 표시되는 **전체 전달 명령 문자열**을 뜻한다. 아래의 `C`를 그대로 입력하는 방식은 아니다. 앱이 경로를 UTF-16LE Base64로 인코딩한 PowerShell 호출을 자동 생성한다.

명령 구조:

```text
cmd.exe /d /s /c "powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand <인코딩된 스크립트 호출> >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1"
```

`%USERPROFILE%\.claude\settings.json`에 병합되는 항목:

```json
{
  "hooks": {
    "Stop": [{"hooks":[{"type":"command","command":"C","timeout":3,"shell":"powershell"}]}],
    "Notification": [{"hooks":[{"type":"command","command":"C","timeout":3,"shell":"powershell"}]}],
    "PreToolUse": [{"matcher":"AskUserQuestion","hooks":[{"type":"command","command":"C","timeout":3,"shell":"powershell"}]}],
    "SubagentStop": [{"hooks":[{"type":"command","command":"C","timeout":3,"shell":"powershell"}]}]
  }
}
```

`%USERPROFILE%\.codex\hooks.json`에 병합되는 항목:

```json
{
  "hooks": {
    "Stop": [{"hooks":[{"type":"command","command":"C","commandWindows":"C","timeout":3}]}],
    "PermissionRequest": [{"hooks":[{"type":"command","command":"C","commandWindows":"C","timeout":3}]}],
    "PreToolUse": [{"matcher":"(^|__)(request_user_input|request_user_input_async)$","hooks":[{"type":"command","command":"C","commandWindows":"C","timeout":3}]}]
  }
}
```

이 앱은 Windows용이며 `command` 역시 Windows 전달 명령이다. `commandWindows`에 동일한 명령을 명시한다. 비Windows 실행은 지원하지 않는다.

전달 스크립트는 `%APPDATA%\JwHapticMapper\Hooks\JwHapticMapper-forward.ps1`에 둔다. Windows 기본 curl.exe에 stdin 원본 스트림을 그대로 전달하고 `-s -m 1 -X POST ... --data-binary @-`를 실행한다. 응답/오류를 출력하지 않으며 실패해도 0으로 끝낸다. curl 제한 1초 외 셸 시작 시간이 있어 hook 자체 timeout은 3초다. 승인/차단 결정 JSON은 출력하지 않는다.

설치·제거 전 기존 파일을 `.bak-<timestamp>`로 백업한다. 기존 설정과 다른 hook은 보존하며 정확한 `JwHapticMapper:agent-hooks:v1` 명령 표식이 있는 항목만 교체/제거한다. 미리보기 이후 파일이 변경되면 적용을 거부한다. 제거해도 공유 전달 스크립트는 보존한다. Codex 설치 후 `/hooks`에서 검토하고 신뢰해야 한다.

## 처리 구조

- 기존 전용 마우스 훅 스레드·콜백·원시 입력 큐는 변경하지 않았다.
- 별도 HttpListener가 정확히 `http://127.0.0.1:47801/`에 바인딩한다. GET `/health`, POST `/agent/claude|codex`; 본문 최대 1MB. 읽은 요청을 bounded queue에 넣고 202를 반환하며, 파싱·transcript 읽기·규칙 평가·진동은 기다리지 않는다. 과부하는 503, 큰 본문은 413이다.
- 백그라운드 단일 소비자가 분류·중복 억제를 수행하고 디스패처의 별도 에이전트 큐로 전달한다. 기존 HttpClient와 비동기 시퀀스 엔진을 재사용한다. 같은 규칙 재발동은 이전 시퀀스를 취소한다.
- UI는 기존 Dispatcher 갱신 주기를 재사용한다. 이벤트 로그에 source, 분류, 프로젝트 폴더, 원본 이벤트/도구를 추가했다. 모든 처리 예외는 기존 로그에 기록한다. 본문·어시스턴트 메시지는 로그에 저장하지 않는다.

## 검증 및 사용자 테스트

```powershell
dotnet build JwHapticMapper.sln
dotnet test JwHapticMapper.sln
dotnet run --project tools/MapperSmoke
dotnet run --project tools/MapperUiSmoke
dotnet run --project src/JwHapticMapper
```

1. 새 빌드로 실행: v2 백업과 v3 설정, 기존 클릭·휠·프로필 동작 확인.
2. 연동의 Claude/Codex 테스트 버튼: `Stop → AgentDone`, `damp_state_change`, 프로젝트/source 확인. 테스트 버튼은 질문 도구 확인 상태를 바꾸지 않는다.
3. 각 hook 설치 미리보기에서 기존 설정 보존 확인 → 적용 → Codex `/hooks` 검토·신뢰 → 새 세션.
4. Claude: 일반 응답 종료, AskUserQuestion, 권한 요청, idle, 서브에이전트 종료 확인.
5. Codex에서 질문 도구 호출 유도: 원본 PreToolUse/tool_name, 두 번 knock, 카드의 ‘도구 이벤트 확인됨’ 전환 확인. 실제 수신은 사용자 검증이 필요하다.
6. 같은 세션의 질문 뒤 3초 이내 Stop은 dropped인지 확인. 일반 Stop은 응답 종료이며 성공 판정이 아님을 확인.
7. 설정에서 auto/tool/heuristic/off 전환, 질문 어미 편집 후 저장. agent source별 규칙과 포그라운드 무시/최근 입력 10초 조건 확인.
8. 다른 앱으로 전환·전체화면에서 Default 에이전트 알림 확인. 글로벌 끄기, 없는 파형, 플러그인 중지/재시작도 확인.
9. 이벤트 로그의 sent 외 필터를 켜 dropped/disabled/error 및 원본 이벤트 확인. 제거 미리보기 후 다른 hook이 남는지 확인.

자동 검증: xUnit 54개(분류/모드/중복/마이그레이션/병합/충돌/본문 제한/즉시 응답/Windows stdin 전송/오프라인/디스패처), 기존 마우스 smoke 25개, UI smoke 35개. 실제 에이전트 실행 및 손끝 체감은 자동 검증 범위 밖이다.
