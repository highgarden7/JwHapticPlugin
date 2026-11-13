# 에이전트 알림 덕킹 · 설정 v5

## 변경 파일과 구성

- `Haptics/AlertScheduling.cs`: `HapticPriority`(Low/High), 주입 가능한 `IAlertClock`, High 큐·반복 스케줄러. 디스패처 한 스레드에서 상태를 변경한다.
- `Haptics/HapticDispatcher.cs`: 마우스·미리보기 Low 요청 억제, High 직렬 실행, 최근 결과·홈 상태 연결. 기존 플러그인 POST 경로와 공용 액션 실행기를 재사용한다.
- `Agents/AgentPipeline.cs`: 분류 결과와 무관하게 다음 hook 수신을 디스패처에 전달한다. 분류기·마우스 훅 파일은 변경하지 않는다.
- `Config/AgentMappings.cs`, `AppConfig.cs`: v5 옵션·범위 검증과 v4 자동 백업/마이그레이션. 이전 마우스 규칙과 에이전트 매핑은 그대로 보존한다.
- `UI/AgentMappingRow.xaml`, 연동·홈·이벤트 로그 페이지와 ViewModel: 반복 옵션, 덕킹 옵션, 상태 표시, `ducked` 필터, 반복 번호, 지연 테스트 버튼.
- `tests/AgentHooks.Tests/AlertDuckingTests.cs`: 가상 시계 큐·시간·반복·마이그레이션 및 실제 디스패처 통합 검증. UI·마우스·배포 smoke 도구도 v5에 맞춘다.
- [전체 v5 예시](src/JwHapticMapper/config.v5.example.json), [새 기본 설정](src/JwHapticMapper/config.default.json).

## 상태 흐름

유효한 에이전트 매핑 → High 큐 등록 → 즉시 Low 억제·대기 Low 비우기 → 앞 공백 → 기존 액션 실행기 → 재생 시간과 HTTP 작업이 모두 끝나면 다음 High 또는 뒤 정지 → Low 재개.

재생/앞 공백에 진입한 High는 교체하지 않는다. 뒤에 기다리는 High는 최대 3개이며, 초과하면 대기 중 가장 오래된 항목을 `dropped`로 기록한다. 뒤 정지 중 새 High가 오면 새로운 앞 공백부터 시작하고 마지막 알림 뒤까지 억제를 연장한다. 모든 High는 순서대로 실행하며 동일 규칙 재발동으로 진행 중 High를 취소하지 않는다.

Low는 마우스와 일반 패턴 미리보기다. 덕킹 중 수신·대기 항목은 `ducked`로 기록하고 나중에 재생하지 않는다. 이미 HTTP로 보낸 진동에 취소 API를 호출하지 않는다. 진행 중 Low 시퀀스는 다음 단계에서 중단하며, 긴 delay 뒤에 정지가 해제되더라도 예전 시퀀스를 재개하지 않는다. 마우스 입력 자체를 차단하는 기능이 아니다.

단일 웨이브폼은 가정 길이를 사용한다. 시퀀스는 각 delay의 합 + 각 waveform의 가정 길이를 합산해 정지 구간을 예약한다. 기존 시퀀스 실행 순서·간격은 변경하지 않는다. 실제 HTTP 작업이 더 오래 걸리면 완료까지 기다린 후 뒤 정지를 시작한다. 전체 off·설정 교체·종료 시에는 큐와 반복을 초기화한다.

## 기본값과 스키마

```json
{
  "version": 5,
  "agentMappings": {
    "options": {
      "ducking": {
        "enabled": true,
        "preGapMs": 150,
        "tailMs": 600,
        "waveformAssumedMs": 250
      },
      "repeat": {
        "approval": { "enabled": false, "intervalSec": 20, "maxRepeats": 3 },
        "question": { "enabled": false, "intervalSec": 20, "maxRepeats": 3 }
      }
    }
  }
}
```

위 조각은 추가 필드만 표시한다. 공통/에이전트별 패턴·프로젝트 조건과 다른 옵션은 전체 예시를 참고한다. 반복은 승인·질문 각각 Claude/Codex에 공통 적용하며, 연동의 **공통 패턴** 해당 행을 펼쳐 편집한다. `maxRepeats`는 첫 알림 이후 최대 추가 재생 횟수다. 최초 알림이 큐에 들어간 시점부터 간격을 측정한다. 반복도 High 큐를 거치고 로그에 `repeat 1/3`처럼 별도 표시한다.

반복은 같은 source/session의 다음 hook(분류 Unknown·중복 억제 포함), 대상 프로세스에 포그라운드가 들어온 뒤 새 사용자 입력, 또는 전체 off 시 중단된다. 대상 프로세스는 기존 `suppressWhenForeground.processNames`(기본 Code.exe, WindowsTerminal.exe)를 공유한다. 포그라운드 확인은 반복이 있을 때 최대 10Hz이며 GetLastInputInfo의 입력 시각으로 판단한다. 중지된 반복의 대기/앞 공백 요청도 제거하지만 이미 재생 중인 High는 완료한다. session_id가 없는 이벤트는 반복하지 않는다.

범위: 앞 공백 0–10000ms, 뒤 정지 0–60000ms, 가정 길이 1–10000ms, 반복 간격 1–3600초, 추가 횟수 1–100회. v4 파일 최초 로드 시 원본을 `config.v4.bak`으로 보존하고 v5로 저장한다. 같은 이름이 있으면 timestamp를 붙여 기존 백업을 보존한다. v1–v3도 기존 변환을 거쳐 v5로 올라간다.

## 확인 순서

1. 새 빌드 실행 후 연동 → 알림 옵션에서 덕킹 기본값을 확인한다.
2. 설정 저장 후 **클릭하면서 테스트**를 누른다. 3초 뒤 해당 source의 샘플 approval을 로컬 서버 :47801로 보내 분류→매핑→진동까지 실행한다.
3. 클릭을 계속하면서 알림 앞뒤로 마우스 진동만 억제되는지, 홈 정지 표시와 이벤트 로그의 `ducked` 필터를 확인한다. 실제 클릭 입력은 정상 동작해야 한다.
4. 공통 승인/질문 행에서 반복을 켜고 간격을 짧게 저장한다. 추가 재생 번호와 최대 횟수를 확인한다. 같은 세션의 다음 hook, 대상 앱으로 돌아간 뒤 입력, 전체 off로 각각 중지한다.
5. 덕킹을 끈 상태와 비교하고 기존 클릭·휠·제스처·마우스 시퀀스 동작을 확인한다.

검증은 가상 시계·임시 설정·가짜 플러그인으로 수행한다. 실제 사용자 config/hook과 실행 중인 Release 앱은 변경하지 않는다. 새 빌드 경로는 `src/JwHapticMapper/bin/Debug/net8.0-windows/JwHapticMapper.exe`이며 기존 앱 종료 후 실행하면 자동 마이그레이션된다.

검증 결과: `dotnet build JwHapticMapper.sln` 경고·오류 0, `dotnet test` 79개 통과. UI smoke 47개, 1600/1100/900px 레이아웃·바인딩 검사 542개, 마우스 smoke 25개, 배포 호환 smoke 8개 통과. 실행 중인 Release EXE의 파일 잠금을 피하기 위해 Debug 빌드를 사용했다.
