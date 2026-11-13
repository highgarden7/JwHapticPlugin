# JwHapticMapper 현행 동작 명세 — Rust + Tauri 재작성 기준

기준 코드: `ba84979` (`feat: reminder on mouse activation`), 조사일 2026-11-13. 이 문서는 현재 C# 코드와 테스트의 관찰 가능한 동작을 기술한다. 이전 요청문/보고서의 목표와 코드가 다르면 코드를 우선한다. **[추정]**은 코드·테스트로 확정할 수 없는 의도, 물리적 효과 또는 이식 제안이다. 미검증은 구현 부재와 구별한다. 이번 문서 작성에서는 제품 코드·설정·hook을 변경하거나 앱을 재시작하지 않았다.

## 1. 개요

MX Master 4의 햅틱을 Windows 마우스 이벤트 및 Claude Code/Codex hook 알림에 연결하는 트레이 앱이다. 매퍼가 OS 입력/에이전트 이벤트를 규칙과 매핑으로 해석하고, 별도 실행 중인 Logi 플러그인에 HTTP로 재생을 요청한다. 플러그인 자체를 Rust로 교체하는 것은 매퍼 재작성과 별도 범위다.

```text
Windows WH_MOUSE_LL ──────────────┐
                                 ├─ 매퍼 디스패처/액션 ─ HTTP → 플러그인 → Logi SDK/마우스
Claude/Codex stdin → 전달 script ─┘
                 ↓ HTTP 47801       UI / 트레이 / config / 진단
```

| 구성 | 주소/기술 | 역할 |
|---|---|---|
| 플러그인 HTTP | `http://127.0.0.1:47800/` | 파형 조회·재생 요청 수용 |
| 매퍼 hook HTTP | `http://127.0.0.1:47801/` | source별 원본 stdin JSON 수신 |
| 현재 앱 | .NET 8, WPF, WPF-UI 4.3.0, WinForms NotifyIcon | 입력·규칙·UI·트레이 |
| 단일 인스턴스 | `Local\JwHapticMapper` named Mutex | 중복 실행은 기존 창 활성화 없이 새 프로세스 종료 |
| 시계 | Stopwatch 기반 단조 시각, UTC/로컬 DateTimeOffset | 입력·스케줄링은 단조 시각, hook 수신/중복 억제는 DateTimeOffset |

스레드 경계: 전용 훅 메시지 루프 → bounded 마우스 channel → 5ms 디스패처; 별도 HTTP 수신/소비 작업; 별도 플러그인 probe; WPF UI Dispatcher의 250ms 갱신. 마우스 콜백에는 HTTP·파일 로그·대기 작업이 없어야 한다. 미리보기·알림도 공용 실행기를 사용한다.

정상 종료는 UI timer/watcher 중지 → 훅 해제 → hook 서버 dispose → 디스패처 취소/완료 대기 → 포그라운드 hook 해제 → 트레이/HTTP/Mutex 해제다. UI 미처리 예외는 기록 후 종료를 시작한다. background Task 예외는 기록하고 UnobservedTaskException은 observed 처리한다.

근거: [App.xaml.cs](../../src/JwHapticMapper/App.xaml.cs), [MouseHook](../../src/JwHapticMapper/Input/MouseHook.cs), [HapticDispatcher](../../src/JwHapticMapper/Haptics/HapticDispatcher.cs), [프로젝트](../../src/JwHapticMapper/JwHapticMapper.csproj).

## 2. 플러그인 API 계약

### 2.1 HTTP 계약과 실제 플러그인 확장

| 경로 | 매퍼 사용 | 저장소 플러그인이 받는 method | 성공/실패 |
|---|---|---|---|
| `/health` | GET | GET, HEAD | 200, JSON `{"ok":true}`; HEAD 본문 없음 |
| `/waveforms` | GET | GET, HEAD | 200, 문자열 배열; HEAD 본문 없음 |
| `/haptic/{name}` | POST, body 없음 | GET, POST | 알려진 이름이면 204/body length 0; 없는 이름이면 404 |
| 기타 | 사용 안 함 | — | 404 `{error:"not found",path:...}` |
| 지원 경로의 잘못된 method | 사용 안 함 | — | 405, `Allow`와 `{error:"method not allowed",allowed:...}` |
| 핸들러 예외 | — | — | 가능한 경우 500, 플러그인 전체를 종료하지 않음 |

플러그인은 경로의 마지막 `/`를 제거하고 경로/prefix를 대소문자 무시로 비교한다. 이름은 URL decode 후 **ordinal 대소문자 구분**한다. 없는 이름 응답은 `{error:"unknown waveform",waveform:...,available:[...]}`다. JSON은 UTF-8. 재생 API 성공은 callback을 호출했다는 뜻이며 물리적인 진동 완료/감지 응답은 없다. 재생 취소 API도 없다. GET 재생은 플러그인 구현의 편의 기능이며 매퍼는 POST를 사용한다. HTTP.sys는 framing 없는 일부 직접 POST를 411로 거절할 수 있다는 플러그인 코드 주석이 있다.

플러그인 내 정적 이름 목록(순서 포함): `sharp_state_change`, `damp_state_change`, `sharp_collision`, `damp_collision`, `subtle_collision`, `happy_alert`, `angry_alert`, `completed`, `square`, `wave`, `firework`, `mad`, `knock`, `jingle`, `ringing`. 매퍼의 권위 있는 목록은 실제 `/waveforms` 응답이다.

### 2.2 클라이언트와 복구

- 앱 전체 HttpClient 1개: BaseAddress 47800, timeout **500ms**, 기본 connection pooling/keep-alive. hook UI 테스트의 47801 absolute URL POST도 이 인스턴스를 쓴다.
- probe는 즉시 시작해 `GET health`(2xx 및 JSON `ok=true`) → `GET waveforms`(2xx 및 string[])를 직렬 수행한다. 둘 다 성공해야 connected다. 각 회차 후 **2000ms 대기**이므로 실제 주기는 2초 + 요청 시간이다.
- 연결 거절·timeout·invalid JSON·500 등은 로그 후 disconnected; 다음 probe로 재시도한다. 별도 지수 backoff/자동 요청 재전송은 없다.
- 실제 POST는 URI-escaped 이름으로 요청하며, 404 외에는 `EnsureSuccessStatusCode`를 사용한다. 따라서 코드상 모든 2xx를 성공으로 인정한다. 404는 해당 이름을 missing 집합에 넣고 `error`; 연결 상태는 그대로다. 다른 요청 예외는 `error`와 disconnected.
- probe 성공 때 missing 집합을 비우고 현재 설정의 모든 액션 이름을 목록과 대조한다. 없는 파형은 경고 후 실행 시 disabled 취급한다. **config의 enabled 값을 저장 변경하지 않는다.** 404도 다음 성공 probe에서 목록에 여전히 있으면 재시도 가능해진다.
- UI 재연결 버튼은 health만 요청하고 메시지를 표시한다. 디스패처의 connected를 직접 바꾸지 않으며 정기 probe가 상태를 확정한다.
- 요청은 단일 파형마다 수행한다. 전역 HTTP 직렬화는 없다. 서로 다른 Low 액션·probe·High의 이미 전송 중인 요청은 겹칠 수 있다.

근거: [플러그인 HTTP 서버](../../src/Haptics/HapticHttpServer.cs), [이름 목록](../../src/Haptics/HapticWaveforms.cs), [App](../../src/JwHapticMapper/App.xaml.cs), [ProbeLoop/Execute](../../src/JwHapticMapper/Haptics/HapticDispatcher.cs).

## 3. 설정 파일

### 3.1 파일과 직렬화

주 설정: `%APPDATA%\JwHapticMapper\config.json`, 최신 **version 6**. 별도 파일은 `agent-observations.json`(Codex 질문 도구 수신 확인), `diagnostics-ui.json`(진단 필터), `logs/yyyy-MM-dd.log`, `Hooks/JwHapticMapper-forward.ps1`다. 대기 리마인드·실행 중 시퀀스·최근 이벤트·통계는 저장하지 않는다.

JSON은 camelCase 속성, enum 문자열, 들여쓰기 사용. null 속성은 대개 생략하지만 `Profile.match` 및 dictionary의 common null 액션은 null로 기록한다. 프로퍼티명은 기본 case-sensitive이며 알려지지 않은 속성은 기본 deserializer가 무시한다. enum converter는 숫자 enum도 허용하나 검증에서는 정의된 값이어야 한다. 아래 표의 범위는 양 끝을 포함한다. 범위가 없으면 별도 제한 검사가 없다는 뜻이다. string 길이 검사는 C# UTF-16 Length 기준이다.

아래는 전체 필드가 드러나는 **유효한 예시**다. 조건·custom/off·추가 프로필은 설명을 위한 비기본값이다. [현행 예시](../../src/JwHapticMapper/config.v6.example.json)에 legacy timing 필드의 형태를 보여주는 common:stop 항목을 보탰다. 새 설정 기본값은 표와 [config.default.json](../../src/JwHapticMapper/config.default.json)을 따른다.

```json
{
  "version": 6,
  "agents": {
    "codexQuestionDetection": "auto",
    "questionEndings": [
      "할까요?",
      "할까요",
      "인가요",
      "인가요?",
      "주세요",
      "주시겠어요",
      "하시겠습니까",
      "할래요"
    ]
  },
  "agentMappings": {
    "common": {
      "approval": {
        "waveform": "ringing"
      },
      "question": {
        "sequence": [
          {
            "waveform": "knock"
          },
          {
            "delayMs": 120
          },
          {
            "waveform": "knock"
          }
        ]
      },
      "stop": {
        "waveform": "damp_state_change"
      },
      "idle": {
        "waveform": "knock"
      },
      "subagentStop": null
    },
    "claude": {
      "approval": {
        "mode": "inherit",
        "conditions": []
      },
      "question": {
        "mode": "inherit",
        "conditions": [
          {
            "cwdContains": "stayg",
            "action": {
              "sequence": [
                {
                  "waveform": "knock"
                },
                {
                  "delayMs": 80
                },
                {
                  "waveform": "damp_state_change"
                }
              ]
            }
          }
        ]
      },
      "stop": {
        "mode": "inherit",
        "conditions": []
      },
      "idle": {
        "mode": "inherit",
        "conditions": []
      },
      "subagentStop": {
        "mode": "inherit",
        "conditions": []
      },
      "raw.PreCompact": {
        "mode": "custom",
        "action": {
          "waveform": "damp_state_change"
        },
        "conditions": []
      }
    },
    "codex": {
      "approval": {
        "mode": "inherit",
        "conditions": []
      },
      "question": {
        "mode": "inherit",
        "conditions": []
      },
      "stop": {
        "mode": "custom",
        "action": {
          "waveform": "completed"
        },
        "conditions": []
      },
      "idle": {
        "mode": "off",
        "conditions": []
      },
      "subagentStop": {
        "mode": "off",
        "conditions": []
      },
      "raw.SubagentStop": {
        "mode": "off",
        "action": {
          "waveform": "completed"
        },
        "conditions": []
      }
    },
    "options": {
      "suppressWhenForeground": {
        "enabled": false,
        "processNames": [
          "Code.exe",
          "WindowsTerminal.exe"
        ],
        "activeInputSeconds": 10
      },
      "dedupe": {
        "enabled": true,
        "attentionMs": 1500,
        "codexQuestionMs": 3000
      },
      "ducking": {
        "enabled": true,
        "preGapMs": 150,
        "tailMs": 600,
        "waveformAssumedMs": 250
      },
      "reminder": {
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
      },
      "repeat": {
        "approval": {
          "enabled": false,
          "intervalSec": 20,
          "maxRepeats": 3
        },
        "question": {
          "enabled": false,
          "intervalSec": 20,
          "maxRepeats": 3
        }
      },
    "ruleOptions": {
      "common:stop": {
        "minIntervalMs": 300,
        "suppressWhenForeground": false
      }
    }
    }
  },
  "enabled": true,
  "profiles": [
    {
      "name": "Default",
      "match": null,
      "inheritDefault": true,
      "rules": [
        {
          "trigger": {
            "type": "LeftDown",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "subtle_collision"
          },
          "enabled": true,
          "minIntervalMs": 30
        },
        {
          "trigger": {
            "type": "LeftUp",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "subtle_collision"
          },
          "enabled": true,
          "minIntervalMs": 30
        },
        {
          "trigger": {
            "type": "RightDown",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "damp_collision"
          },
          "enabled": true,
          "minIntervalMs": 30
        },
        {
          "trigger": {
            "type": "RightUp",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "subtle_collision"
          },
          "enabled": false,
          "minIntervalMs": 30
        },
        {
          "trigger": {
            "type": "MiddleDown",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "subtle_collision"
          },
          "enabled": false,
          "minIntervalMs": 30
        },
        {
          "trigger": {
            "type": "WheelUp",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "subtle_collision"
          },
          "enabled": true,
          "minIntervalMs": 30
        },
        {
          "trigger": {
            "type": "WheelDown",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "subtle_collision"
          },
          "enabled": true,
          "minIntervalMs": 30
        },
        {
          "trigger": {
            "type": "X1Down",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "subtle_collision"
          },
          "enabled": false,
          "minIntervalMs": 30
        },
        {
          "trigger": {
            "type": "X2Down",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "subtle_collision"
          },
          "enabled": false,
          "minIntervalMs": 30
        },
        {
          "trigger": {
            "type": "DoubleClick",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "subtle_collision"
          },
          "enabled": true,
          "minIntervalMs": 30
        },
        {
          "trigger": {
            "type": "LongPress",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "subtle_collision"
          },
          "enabled": true,
          "minIntervalMs": 30
        },
        {
          "trigger": {
            "type": "DragStart",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "subtle_collision"
          },
          "enabled": true,
          "minIntervalMs": 30
        },
        {
          "trigger": {
            "type": "DragEnd",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "subtle_collision"
          },
          "enabled": true,
          "minIntervalMs": 30
        },
        {
          "trigger": {
            "type": "LeftDown",
            "modifiers": [
              "Ctrl"
            ],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "damp_collision"
          },
          "enabled": true,
          "minIntervalMs": 30
        }
      ],
      "wheel": {
        "windowMs": 200,
        "slowTicks": 4,
        "stopMs": 150,
        "endWaveform": "damp_state_change"
      },
      "longPressMs": 500,
      "sequenceMaxMs": 1500
    },
    {
      "name": "VS Code",
      "match": {
        "processNames": [
          "Code.exe"
        ]
      },
      "inheritDefault": true,
      "rules": [
        {
          "trigger": {
            "type": "X1Down",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "sequence": [
              {
                "waveform": "subtle_collision"
              },
              {
                "delayMs": 80
              },
              {
                "waveform": "damp_collision"
              }
            ]
          },
          "enabled": true,
          "minIntervalMs": 30
        }
      ],
      "wheel": {
        "windowMs": 200,
        "slowTicks": 4,
        "stopMs": 150
      },
      "longPressMs": 500,
      "sequenceMaxMs": 1500
    },
    {
      "name": "Browser",
      "match": {
        "processNames": [
          "chrome.exe",
          "msedge.exe",
          "firefox.exe"
        ]
      },
      "inheritDefault": true,
      "rules": [
        {
          "trigger": {
            "type": "RightDown",
            "modifiers": [],
            "source": "any",
            "ignoreWhenForeground": false
          },
          "action": {
            "waveform": "damp_state_change"
          },
          "enabled": true,
          "minIntervalMs": 30
        }
      ],
      "wheel": {
        "windowMs": 200,
        "slowTicks": 4,
        "stopMs": 150
      },
      "longPressMs": 500,
      "sequenceMaxMs": 1500
    }
  ],
  "fullscreenAutoDisable": true
}
```

### 3.2 루트·프로필·마우스 규칙·액션

| 필드 경로 | 타입 | 기본값 | 검증 범위/의미 |
|---|---|---|---|
| `version` | int | 6 | 현재 저장값은 6만 허용; 입력 1–5는 변환 |
| `enabled` | bool | true | 전체 햅틱 on/off; UI/tray 변경 시 저장 |
| `fullscreenAutoDisable` | bool | true | 마우스/미리보기 전체화면 일시 정지; 에이전트는 이 조건으로 정지하지 않음 |
| `profiles` | Profile[] | Defaults()가 Default 1개 생성 | 1–64, null 불가; 단순 모델 생성자의 배열 기본은 빈 배열이라 그대로는 invalid |
| `profiles[].name` | string | `Default` | 공백 불가, 대소문자 무시 unique; match=null 프로필 이름은 정확히 Default |
| `profiles[].match` | null 또는 object | null | null인 프로필 정확히 1개 |
| `match.processNames` | string[] | [] | match!=null이면 최소 1개, 공백·경로 불가; 전체 프로필에서 대소문자 무시 중복 불가 |
| `inheritDefault` | bool | true | 동일 trigger+modifier 키가 없을 때 Default fallback |
| `rules` | Rule[] | 일반 Profile은 []; Defaults()는 13개 | ≤256, null 불가; 같은 type+modifier 조합은 프로필 내 중복 불가; 비활성 규칙도 검증 |
| `wheel.windowMs` | int | 200 | 20–5000 |
| `wheel.slowTicks` | int | 4 | 1–1000 |
| `wheel.stopMs` | int | 150 | 20–5000 |
| `wheel.endWaveform` | string 또는 null | null | null=끝 진동 없음; 비공백, 목록 검증 인자가 있으면 존재해야 함 |
| `longPressMs` | int | 500 | 50–10000 |
| `sequenceMaxMs` | int | 1500 | 1–10000 |
| `rules[].trigger.type` | TriggerType | 모델 기본 LeftDown | §4의 13가지 마우스 트리거만 현행 rules에 허용 |
| `trigger.modifiers` | enum[] | [] | Ctrl/Shift/Alt, 중복 불가, null 불가 |
| `trigger.source` | enum | any | any/claude/codex 정의 검사만 함; 마우스 매칭에는 사용하지 않는 legacy 필드 |
| `trigger.ignoreWhenForeground` | bool | false | 마우스 규칙에서는 실행에 쓰지 않는 legacy 필드 |
| `rules[].action` | Action | subtle_collision | waveform/sequence 중 정확히 하나 |
| `rules[].enabled` | bool | true | Defaults()는 아래 트리거별로 재정의 |
| `rules[].minIntervalMs` | int | 30 | 0–60000 |
| `action.waveform` | string | 일반 Rule은 subtle_collision | 비공백, case-sensitive 이름; 범용 HapticAction 자체 기본은 null |
| `action.sequence` | Step[] | null | 1–128, 각 단계 null 불가; delay 합 제한 |
| `sequence[].waveform` | string 또는 생략 | null | delayMs와 정확히 하나; 비공백 |
| `sequence[].delayMs` | int 또는 생략 | null | waveform과 정확히 하나; ≥0, 개별 상한은 합 제한에 종속 |

새 기본 마우스 규칙은 모든 13개를 생성하고 간격은 모두 30ms다. LeftDown/LeftUp/RightDown/WheelUp/WheelDown만 enabled=true. RightDown은 damp_collision, 나머지 전부(비활성 포함) subtle_collision이다. LeftUp의 더 약한 별도 파형을 자동 선택하는 로직은 없다.

**중요한 현재 동작**: wheel/longPress/sequence 설정은 프로필마다 직렬화되지만, 실제 디스패처의 휠·longPress 시간·실행 sequence 상한과 마우스 검증은 **Default 프로필 값**을 사용한다. 다른 프로필 값이 독립 적용된다고 옮기면 현행과 달라진다.

### 3.3 에이전트 설정·매핑

| 필드 경로 | 타입 | 기본값 | 범위/의미 |
|---|---|---|---|
| `agents.codexQuestionDetection` | enum | auto | auto/tool/heuristic/off |
| `agents.questionEndings` | string[] | `할까요?`, `할까요`, `인가요`, `인가요?`, `주세요`, `주시겠어요`, `하시겠습니까`, `할래요` | ≤100개, 각 비공백/≤100자; 빈 배열 허용 |
| `agentMappings.common` | map<event,Action\|null> | 5개 기본 매핑 | normalized key만 허용; key 누락이면 fallback 액션 없음, null=공통 꺼짐 |
| `common.approval` | Action\|null | ringing | 승인 대기 |
| `common.question` | Action\|null | knock, delay120, knock | 질문 |
| `common.stop` | Action\|null | damp_state_change | 응답 종료; 작업 성공의 의미 아님 |
| `common.idle` | Action\|null | knock | Claude 입력 대기 |
| `common.subagentStop` | Action\|null | null | Claude 서브에이전트 완료 |
| `agentMappings.claude`, `.codex` | map<event,Entry> | {} | 알려진 normalized 또는 raw key; unsupported entry의 저장은 가능하지만 실행 불가 |
| `Entry.mode` | enum | inherit | inherit/custom/off; raw entry가 아예 없으면 off 취급 |
| `Entry.action` | Action 또는 생략 | null | custom은 필수; off/inherit도 보존 가능, 있으면 검증 |
| `Entry.conditions` | Condition[] | [] | ≤64, null 불가; 위에서 첫 매칭 |
| `Condition.cwdContains` | string | 빈 값(그대로 저장 시 invalid) | 비공백, ≤512자; trim하지 않고 전체 cwd에 ordinal-ignore-case contains |
| `Condition.action` | Action | 모델은 빈 Action | 유효 액션 필수 |

에이전트 액션 검증의 delay 합 상한은 10000ms다. 실행은 Default.sequenceMaxMs를 쓰므로 검증 성공 후 실행 제한에 걸릴 수 있다. action.waveform과 sequence가 동시에 있거나 둘 다 없으면 invalid다. agentMappings 액션 검증은 waveforms 목록을 인자로 전달하지 않으므로 외부 설정의 존재하지 않는 이름은 runtime Available/probe에서 막힌다.

### 3.4 알림 옵션

아래 경로의 공통 prefix는 `agentMappings.options`다.

| 필드 | 타입 | 기본값 | 범위/의미 |
|---|---|---|---|
| `suppressWhenForeground.enabled` | bool | false | 전체 에이전트 전경 억제 |
| `.processNames` | string[] | Code.exe, WindowsTerminal.exe | null/공백 원소 불가; 프로필 match와 달리 파일명/중복/개수 검사는 없음 |
| `.activeInputSeconds` | int | 10 | 0–3600; 실제 전경 앱의 마지막 시스템 입력 이후 시간 |
| `dedupe.enabled` | bool | true | false면 억제 상태도 지움 |
| `dedupe.attentionMs` | int | 1500 | 0–60000; 질문/승인 후 Done 억제, 0은 해당 창 비활성 |
| `dedupe.codexQuestionMs` | int | 3000 | 0–60000; Codex 질문 후 Done 추가 창 |
| `ducking.enabled` | bool | true | High 직렬 큐는 유지, false면 Low 억제/앞/뒤 공백 없음 |
| `ducking.preGapMs` | int | 150 | 0–10000 |
| `ducking.tailMs` | int | 600 | 0–60000 |
| `ducking.waveformAssumedMs` | int | 250 | 1–10000, 실제 파형 길이 측정값 아님 |
| `repeat` | map<event,Repeat> | approval/question 각 기본 Repeat | key는 approval/question만; 명시적 {}는 반복 항목 없음 |
| `repeat.<event>.enabled` | bool | false | 이벤트별 추가 반복 |
| `.intervalSec` | int | 20 | 1–3600 |
| `.maxRepeats` | int | 3 | 1–100, 최초 알림 이후 추가 횟수 |
| `ruleOptions` | map<string,LegacyOptions> | {} | ≤512; scope:event 형태, scope=common/claude/codex; 알려진 event key만 |
| `ruleOptions.<key>.minIntervalMs` | int | 300 | 0–60000; v3 개별 간격 보존 |
| `.suppressWhenForeground` | bool | false | v3 개별 전경 조건 보존; 전체 억제와 OR |
| `reminder.enabled` | bool | true | 신규/이전 버전 변환에서 기본 켜짐 |
| `.idleSec` | int | 20 | 1–3600 |
| `.activateMovePx` | int | 15 | 1–1000; 순변위 |
| `.activateDelayMs` | int | 400 | 0–10000; High 큐/앞 공백은 별도 |
| `.reactionWindowMs` | int | 2000 | 0–60000; 0이면 반응 인정 창 없음 |
| `.countTicks` | bool | true | 나머지 개수 표시, 최대 3틱 |
| `.maxPendingMin` | int | 30 | 1–1440, approval/question 만료 |
| `.stopExpireMin` | int | 10 | 1–1440, idle/stop/subagentStop 만료 |
| `.events` | map<normalized event,bool> | approval/question/idle=true; stop/subagentStop=false | normalized key만; 누락 key는 대상 아님 |

### 3.5 로드·변경 감시·마이그레이션

| 입력 버전 | 당시 구조/추가 | 현재 변환 |
|---|---|---|
| 무버전/1 | enabled + mappings[{event,waveform,enabled,minIntervalMs}] | Default의 마우스 rules로 변환; v1에 없는 새 마우스 규칙은 자동 추가하지 않음 |
| 2 | profiles/rules, wheel/제스처/sequence/fullscreen | 부족한 기존 AgentDefaults를 Default rules에 추가한 뒤 에이전트 분리 |
| 3 | agents + rules의 Agent* trigger/source/ignoreWhenForeground | any→common, source별→custom 또는 off; 개별 시간/전경 옵션 보존; 모든 profiles.rules에서 agent 제거 |
| 4 | agentMappings(common/claude/codex/options) | 파형/조건/마우스 보존; 없는 ducking/repeat/reminder는 생성자 기본으로 채움 |
| 5 | ducking/repeat | reminder 기본 추가 |
| 6 | reminder + CancelSignal 예약 | 그대로 검증, 재마이그레이션 없음 |

1–5 변환 공통: `raw.PostToolUse`, `raw.UserPromptSubmit` entry 및 대응 ruleOptions는 취소 전용 예약으로 제거한다. 원본은 backup에 남는다. v3 agent rule이 앱 프로필에 있거나 modifiers가 있거나 중복/범위 오류면 변환 실패다. legacy agents.foregroundProcesses/activeInputSeconds는 새 suppress 옵션으로 옮긴다. 공통 비활성 규칙은 null, source 비활성은 action 보존한 off다.

파일 없음: Defaults 생성/저장. 시작 시 invalid: 오류를 기록하고 원본을 보존한 채 메모리 기본값 사용. 마이그레이션은 Parse/Validate 성공 후 `config.v{원래버전}.bak` 복사, 같은 이름이 있으면 `-yyyyMMdd-HHmmss-fff-<6hex>`를 붙이고 v6 저장. 저장은 `config.json.tmp`를 쓴 뒤 overwrite move. backup은 최초 입력 버전 한 개이며 중간 버전별 backup을 연쇄 생성하지 않는다.

FileSystemWatcher는 config.json의 Changed/Created/Renamed를 보고 300ms debounce한다. 유효하면 UI Dispatcher에 적용하고, invalid면 현재 메모리 설정 유지. 삭제 이벤트는 구독하지 않는다. 현재 config와 JSON 및 enabled가 같으면 앱은 재적용하지 않는다. UI 저장은 모든 페이지가 공유하는 draft를 검증→파일 저장→런타임 Apply하고, 되돌리기는 현재 런타임 값으로 draft를 다시 만든다. 외부 유효 설정 재로드는 draft도 재로드한다.

근거: [AppConfig](../../src/JwHapticMapper/Config/AppConfig.cs), [AgentMappings](../../src/JwHapticMapper/Config/AgentMappings.cs), [ConfigWatcher](../../src/JwHapticMapper/Config/ConfigWatcher.cs), [EditorWorkspace](../../src/JwHapticMapper/UI/ViewModels/EditorWorkspace.cs), [마이그레이션 테스트](../../tests/AgentHooks.Tests/MigrationAndInstallTests.cs).

### 3.6 별도 상태 파일

`agent-observations.json`은 `{"codexQuestionToolObserved":true}` 형태의 bool 하나다. 파일 없음/읽기 오류는 false(오류 로그), 실제 질문 도구 수신 뒤 true를 temp+overwrite move로 저장한다. 현재 UI에는 false로 되돌리는 reset 버튼이 없다.

`diagnostics-ui.json`은 주 설정과 달리 기본 JsonSerializer를 써 **PascalCase**다. 예시(모두 기본값):

```json
{
  "Sources": ["mouse", "claude", "codex"],
  "Results": ["normal", "problems", "disabled"],
  "MouseProblemsOnly": true,
  "Search": ""
}
```

Sources/Results는 선택 이름의 string 배열, MouseProblemsOnly는 bool, Search는 string이며 UI 필터만 바꾼다. 미지 선택 이름을 재생 규칙으로 해석하지 않는다. 읽기/저장 실패는 로그 후 기존/default UI 상태를 유지하고 주 config를 변경하지 않는다.

## 4. 마우스 입력

### 4.1 수집과 지원 트리거

WH_MOUSE_LL(14)을 전용 thread의 PeekMessage/GetMessage 루프에 설치하고 종료 시 WM_QUIT 후 join/unhook한다. callback delegate 수명을 유지한다. `LLMHF_INJECTED`(flags mask 1, 즉 `(Flags & 1) != 0`) 입력은 무시한다. callback 예외는 atomic counter만 증가시키고 UI timer가 집계 로그를 쓴다. 마지막에는 CallNextHookEx를 반환해 실제 입력을 소비하지 않는다.

| 설정 trigger | 표시명 | 원시 조건 |
|---|---|---|
| LeftDown / LeftUp | 왼쪽 클릭 · 누름 / 뗌 | WM_LBUTTONDOWN 0x201 / UP 0x202 |
| RightDown / RightUp | 오른쪽 클릭 · 누름 / 뗌 | 0x204 / 0x205 |
| MiddleDown | 가운데 클릭 | 0x207 |
| X1Down / X2Down | 뒤로 버튼 / 앞으로 버튼 | 0x20B, mouseData high word 1/2 |
| WheelUp / WheelDown | 휠 위로 / 아래로 | 0x20A, signed high-word delta 누적, ±120당 1개 |
| DoubleClick | 더블클릭 | 아래 왼쪽 클릭 상태 머신 |
| LongPress | 길게 누르기 | 아래 왼쪽 홀드 상태 머신 |
| DragStart / DragEnd | 드래그 시작 / 끝 | 처음 누른 버튼의 드래그 상태 머신 |

Move/MiddleUp/X1Up/X2Up은 내부 원시 이벤트지만 독립 설정 trigger가 아니다. 수평 휠은 마우스 햅틱 trigger로 지원하지 않으며 활동 추적에는 입력으로 기록될 수 있다. WM_MOUSEMOVE는 버튼이 없으면 규칙 channel로 보내지 않는다. 리마인드 활동 추적은 별도 atomic 상태만 갱신한다.

마우스 channel은 32개 DropOldest, SingleReader/Writer다. drop callback은 dropped 수를 올리고 별도 32개 DropOldest overflow channel에 알림을 넣는다. 디스패처는 일반 입력을 회차당 최대 32개 소비한다. 150ms보다 오래된 입력, on/off epoch 또는 전경 변경 시각보다 이전인 입력은 dropped. 정지 중 Low는 나중에 재생하지 않고 ducked다.

### 4.2 수식키와 throttle

callback이 Ctrl/Shift/Alt의 GetAsyncKeyState를 읽어 bitset(1/2/4)을 저장한다. 이는 기존 마우스 modifier 매칭이며 리마인드 키보드 활동 추적이 아니다. **정확히 같은 bitset만 매칭**한다. 빈 modifiers는 아무 수식키도 없는 입력이다. Ctrl 규칙은 Ctrl+Shift에 fallback하지 않는다. 프로필 자체 규칙이 동일 type+bitset을 덮어쓰고, 없을 때만 Default 상속한다. 현재 집합 일치 방식에는 부분집합의 ‘더 구체적 우선’ 비교가 없다.

throttle은 처리 시각(Stopwatch 현재 시각) 기준 `elapsed < minIntervalMs`이면 throttled, 경계값은 허용한다. 키는 `profileName/triggerType:modifierBitset`. 실행을 시작하기 직전에 last를 갱신하므로 이후 POST 실패도 간격을 소비한다. disabled/연결 불가 판정은 throttle 갱신보다 먼저다.

### 4.3 휠 속도

Default.wheel 사용. 양방향 합산한 최근 tick queue에서 `age > windowMs`만 제거하므로 정확히 200ms 경계의 tick은 남는다. 현재 tick을 넣은 개수가 slowTicks(4)를 **초과**하면 fast가 된다. fast는 tick 수가 다시 줄어도 정지 전까지 latched다. 빠른 tick은 throttled이며 일반 wheel rule을 실행하지 않는다.

마지막 tick부터 `>=stopMs`(150ms) 무입력이면 reset한다. fast였을 때만 optional endWaveform을 한 번 실행한다. 느린 휠 종료에는 끝 파형이 없다. 다음 tick이 150ms 이상 뒤에 오면 먼저 reset하고 새 burst를 시작한다. EndWaveform은 별도 WheelStop 액션으로, 활성 프로필 rule/modifiers/minInterval을 조회하지 않고 Available/전체 on/전경·fullscreen 조건을 확인한다.

### 4.4 제스처 상태 머신

기준값은 앱 시작 때 OS에서 읽는다: GetDoubleClickTime, SM_CXDOUBLECLK(36)/SM_CYDOUBLECLK(37), SM_CXDRAG(68)/SM_CYDRAG(69). 테스트의 500ms/4px는 주입값이며 OS 값의 고정 상수가 아니다.

- Process는 원시 enum과 TriggerType 이름이 일치하면 해당 trigger부터 즉시 emit한다. **첫 LeftDown/두 번째 LeftDown의 재생을 DoubleClick 판정 때문에 지연시키지 않는다.**
- 왼쪽 DoubleClick: 첫 down을 click 후보로 저장; 유효한 LeftUp이 있어야 두 번째 down을 비교한다. down→down 시간 `<=OS double time`, |dx|/|dy|가 각각 `max(1, OS double metric/2)` 이내이면 두 번째 down과 함께 DoubleClick 추가. modifier는 두 번째 입력의 값이다. double 성공 시 후보를 비워 triple의 세 번째는 새 첫 클릭이 된다.
- LongPress: 왼쪽 down 이후 1px라도 이동하면 moved가 latched되어 취소된다. 원위치 복귀도 취소를 되돌리지 않는다. 미이동 상태에서 `>=Default.longPressMs`면 1회, click 후보 제거. emit 위치/modifier는 down에서, timestamp는 tick 시각에서 가져온다.
- Drag: L/R/Middle/X1/X2 중 **먼저 누른 버튼**을 기준으로 corresponding release를 저장한다. 이동에서 |dx|>=dragX **또는** |dy|>=dragY이면 DragStart 1회, click 후보 제거. 저장한 release가 오면 DragEnd 1회/상태 해제. DragStart의 modifier는 Move 시점, DragEnd는 release 시점이다.
- 마우스 overflow, 전경 변화, 설정/epoch 변경, 덕킹 시작 등에서 gesture/wheel을 reset한다. 정지 중 놓친 drag/longPress를 나중에 보충하지 않는다.

근거: [MouseHook](../../src/JwHapticMapper/Input/MouseHook.cs), [MouseEvent](../../src/JwHapticMapper/Input/MouseEvent.cs), [GestureMachine/WheelMachine](../../src/JwHapticMapper/Input/GestureMachine.cs), [ForegroundMonitor](../../src/JwHapticMapper/Input/ForegroundMonitor.cs), [마우스 smoke](../../tools/MapperSmoke/Program.cs).

## 5. 액션

Waveform 하나 또는 waveform/delayMs 단계 리스트. 단계는 순서대로 실행하고 waveform의 HTTP 응답 뒤 다음 단계로 넘어간다. 물리적 파형 종료까지 기다리는 단계는 없다. delay=0과 delay만 있는 유효 sequence도 코드상 가능하다. 검증 상한은 **delay 합**이며 파형 수/물리적 길이를 더하지 않는다. 실행 중 sequence는 CancellationTokenSource.CancelAfter(Default.sequenceMaxMs)로 제한하므로 HTTP 소요 시간도 실행 제한에 들어간다.

같은 Low 키(마우스 규칙, wheel-end, preview)가 재발동하면 이전 작업의 token을 취소하고 새 작업을 시작한다. 다른 키는 비동기로 병행하며 한 sequence의 delay가 입력 소비를 막지 않는다. 취소된 작업은 dropped로 기록될 수 있다. 마우스 작업은 각 단계 전 enabled/connected/config 객체/epoch/전경 Window+process/fullscreen 조건을 재확인한다. 덕킹 generation이 달라지면 뒤늦게 delay가 끝나더라도 이전 Low sequence를 ducked로 종료한다. 이미 전송한 플러그인 진동을 되돌릴 수는 없다.

High는 같은 규칙이어도 재발동으로 진행 중 작업을 교체하지 않는다. 별도 직렬 큐에 쌓는다. 에이전트 단계는 전경 프로필/fullscreen을 검사하지 않으나 enabled/connected/config/epoch 및 해당 전경 무시 정책을 검사한다. 리마인드 배치만 Default.sequenceMaxMs에 360ms를 더해 개수 틱의 최대 추가 지연을 허용한다.

미리보기는 action 검증 후 최대 32개 큐에 넣고 Task가 즉시 완료된다. 이것은 물리적 재생 완료 응답이 아니다. 큐가 가득 차면 error/로그. preview는 Low이고 global off/fullscreen/ducking 영향을 받는다.

근거: [ValidateAction](../../src/JwHapticMapper/Config/AppConfig.cs), [Start/Execute/PlayAlert](../../src/JwHapticMapper/Haptics/HapticDispatcher.cs), [ActionEditor](../../src/JwHapticMapper/UI/ViewModels/ActionEditorViewModel.cs).

## 6. 프로필

EVENT_SYSTEM_FOREGROUND(3) WinEventHook callback은 dirty flag만 설정한다. 별도 worker가 50ms마다 확인하고, dirty가 없어도 3 tick마다 재검사한다. hook 설치 실패 시 polling은 계속한다. process 이름은 `.exe`를 붙여 비교하며 match.processNames는 case-insensitive다. 처음 일치하는 프로필, 없으면 Default. 실제 마우스 규칙은 own 동일 키 우선이며 비활성 own도 Default를 가린다. inheritDefault=false이면 own에 없는 키는 실행하지 않는다.

자기 PID가 foreground이면 null 결과로 **직전 외부 process/window/fullscreen**을 유지한다. 현재 앱으로 프로필 만들기도 그 외부 process를 사용한다. 다른 PID 조회 오류는 로그 후 빈 process/fullscreen=false로 바꾼다.

전체화면은 shell/desktop/minimized 창을 제외하고 DWM extended frame bounds(실패 시 GetWindowRect)가 MonitorFromWindow의 **전체 monitor rect**를 좌/상 이하, 우/하 이상으로 덮는지 판정한다. work area가 아니고 별도 허용 오차가 없다. 프로세스가 같아도 window handle/fullscreen을 포함한 context가 바뀌면 마우스 작업·제스처·휠이 reset된다. 에이전트 High는 단순 전경 변경으로 취소하지 않는다.

‘VS Code’/‘Browser’는 예시·사용자 프리셋의 이름이며 신규 Defaults()가 자동 만드는 프로필은 Default 하나다. UI 새 프로필은 빈 규칙 + 상속 true, 프로세스 미입력 상태에서는 저장 검증에 실패한다. 같은 전경 프로세스 프로필이 이미 있으면 생성 대신 선택한다. Default 삭제/이름변경은 허용하지 않는다.

근거: [ForegroundMonitor](../../src/JwHapticMapper/Input/ForegroundMonitor.cs), [SelectProfile/Resolve/CanRun](../../src/JwHapticMapper/Haptics/HapticDispatcher.cs), [RulesViewModel](../../src/JwHapticMapper/UI/ViewModels/RulesViewModel.cs).


## 7. 에이전트 연동

### 7.1 매퍼 HTTP 수신 계약

고정 loopback `127.0.0.1:47801`만 bind한다. wildcard/인증 token/CORS 정책은 구현하지 않는다. 테스트는 별도 port를 주입할 수 있다. 서버 실패는 State/로그로 남기고 마우스 앱 시작을 중단하지 않는다.

| 요청/조건 | 결과 |
|---|---|
| GET `/health` | 200 `{"ok":true}`; 플러그인 연결이나 실제 진동 성공을 뜻하지 않음 |
| POST `/agent/claude`, `/agent/codex` | UTF-8 stdin JSON **원문**을 queue에 넣으면 즉시 202 |
| 위 agent 경로에 다른 method | 405 |
| 다른 경로/source, GET health가 아닌 `/health` 요청 | 404 |
| body > 1,048,576 bytes | 413; Content-Length와 chunked 모두 검사 |
| 동시 request slot 16 또는 payload queue 128 포화 | 503 |
| 읽기 등 request 처리 제한 1500ms 초과 | 가능한 경우 408 |
| request 처리 예외 | 로그, 가능한 경우 400 |
| JSON 파싱/분류 실패 | 이미 받은 202를 바꾸지 않음; worker에서 로그 후 다음 요청 계속 |

경로는 case-sensitive이며 trailing slash를 정리하지 않는다. Content-Type 검증은 없다. 수신 시각은 body를 다 읽은 뒤 UTC now. 한 consumer가 payload를 순서대로 처리하고 source별 마지막 수신/분류/프로젝트를 별도 상태로 유지한다.

### 7.2 입력 필드

| stdin 필드 | 쓰임 | 누락/타입 불일치 |
|---|---|---|
| `hook_event_name` | 분류와 raw event | string 아니면 빈 문자열 |
| `session_id` | source/session dedupe·반복/리마인드 취소 | 빈 값이면 dedupe/반복 등록/세션 취소 불가 |
| `cwd` | 조건 매칭의 전체 경로, 로그 프로젝트 | 빈 문자열; 폴더명은 `\`→`/`, 끝 `/` 제거 후 마지막 segment |
| `tool_name` | 질문 도구 판정, 표시 | 빈 문자열 |
| `notification_type` | Claude Notification 종류 | 빈 문자열 |
| `last_assistant_message` | Stop 질문 휴리스틱 | 빈 문자열 |
| `transcript_path` | Claude Stop 메시지 없음 fallback | 안전 조건 불충족/읽기 실패면 빈 텍스트 |
| `jwHapticMapperTest` | 앱이 만든 테스트 marker | JSON true일 때만 실제 Codex 도구 관측 상태 저장을 막음 |
| `tool_input`, `tool_response`, `tool_use_id`, `turn_id`, `prompt`, `permission_mode` 등 | 원문 캐시에 있을 수 있으나 현행 분류/취소의 세부 상관관계에는 사용하지 않음 | 분류에 영향 없음 |

### 7.3 분류 우선순위와 이벤트 목록

| source | 원본 조건 | 정규화 kind / 매핑 key |
|---|---|---|
| Claude | Notification + notification_type=`permission_prompt` | AgentApproval / approval |
| Claude | Notification + `idle_prompt` | AgentIdle / idle |
| Claude | 기타 Notification | Unknown, 무시(disabled 표시) |
| Claude | PreToolUse + 정확히 `AskUserQuestion` | AgentQuestion / question |
| Claude | 기타 PreToolUse | Unknown |
| Claude | Stop + 질문 휴리스틱 true | AgentQuestion / question |
| Claude | 그 외 Stop | AgentDone / stop |
| Claude | SubagentStop | AgentSubagentDone / subagentStop |
| Codex | PermissionRequest | AgentApproval / approval; 승인 결과가 아닌 요청 |
| Codex | PreToolUse + 질문 tool matcher + 모드 auto/tool | AgentQuestion / question |
| Codex | Stop + 휴리스틱 모드가 유효하고 질문 true | AgentQuestion / question |
| Codex | 그 외 Stop | AgentDone / stop; 표시명 ‘응답 종료’ |
| 양쪽 | PostToolUse 또는 UserPromptSubmit | **CancelSignal**, 매핑 없이 취소 제어 경로 |
| source별 | 위 분류에 안 걸리고 아래 catalog raw 이름과 일치 | Raw / `raw.<hook_event_name>` |
| 기타 | 나머지 | Unknown |

문자열 비교는 원본 event/tool/notification 이름의 대소문자를 구분한다. CancelSignal은 raw fallback보다 우선하며 catalog에는 포함하지 않는다.

**현재 코드의 raw catalog**(도구 최신 버전 지원 보증이 아니라 이식할 고정 목록):

- Claude: SessionStart, Setup, UserPromptExpansion, PermissionRequest, PermissionDenied, PostToolUseFailure, PostToolBatch, MessageDisplay, SubagentStart, TaskCreated, TaskCompleted, StopFailure, TeammateIdle, InstructionsLoaded, ConfigChange, CwdChanged, DirectoryAdded, FileChanged, WorktreeCreate, WorktreeRemove, PreCompact, PostCompact, PreModelSwitch, PostModelSwitch, Elicitation, ElicitationResult, SessionEnd.
- Codex: SessionStart, SessionEnd, PreCompact, PostCompact, SubagentStart, SubagentStop, PreModelRequest, PostModelRequest, Interrupt.
- Claude FileChanged/WorktreeCreate는 catalog에 있어도 Supports=false로 표시·설치·실행을 막는다. 저장소의 이유 문자열은 각각 filename matcher 필요, 기본 worktree 생성 대체 위험이다.
- Codex normalized idle/subagentStop은 지원 안 함. Codex SubagentStop은 **raw opt-in 경로**다. Claude PermissionRequest 역시 raw이며 기본 approval은 Notification permission_prompt다.
- raw 기본은 off. MessageDisplay는 활성화 시 무음 관찰 command를 등록하며 displayContent/결정 출력은 보내지 않는다.

### 7.4 Codex 질문 모드·휴리스틱·transcript

질문 tool matcher: `(^|__)(request_user_input|request_user_input_async)$` (culture-invariant). `request_user_input`, `mcp__x__request_user_input`, `functions__request_user_input_async` 등을 받으며 `not_request_user_input`, `request_user_input_extra`는 제외한다.

| 모드 | PreToolUse 질문 도구 | Stop |
|---|---|---|
| auto | 질문 | 실제 질문 도구를 한 번도 관측하지 않았으면 휴리스틱, 관측 후 Done |
| tool | 질문 | Done |
| heuristic | 이 경로로 질문 판정 안 함 | 휴리스틱 |
| off | 이 경로로 질문 판정 안 함 | Done |

실제 Codex 질문 PreToolUse는 **현재 분류 모드와 별개로** 관측 flag를 true로 만들고 `%APPDATA%/JwHapticMapper/agent-observations.json`의 `codexQuestionToolObserved:true`에 저장한다. 재시작 후 유지한다. synthetic marker true면 이를 바꾸지 않는다. Stop 샘플은 도구 관측을 확인하지 않는다. 실제 도구 hook 수신 여부는 사용자 검증 대상이다.

휴리스틱은 `\r` 제거 후 줄 단위로 처리한다. ``` 또는 ~~~로 시작하는 fence는 같은 문자·원래 길이 이상으로 닫힐 때까지 제외한다. 원본 줄의 시작이 4 spaces 또는 tab이면 제외한다. 그 외 마지막 비어 있지 않은 trim된 줄이 `?`/`？`로 끝나거나 questionEndings 중 하나로 ordinal-ignore-case 끝나면 true다. custom ending 목록이 비어도 두 물음표 규칙은 남는다. 질문 뒤 ‘완료’ 같은 마지막 일반 줄이 있으면 false다. 문장 의미/인용 여부를 해석하는 모델은 없다.

Claude Stop의 last_assistant_message가 없거나 비문자열/빈 값이면 transcript fallback. 절대 경로, UNC(`\\`) 아님, `.jsonl` 확장자여야 읽는다. tail 최대 2MiB, 중간부터 읽었으면 첫 줄 폐기, FileShare ReadWrite/Delete. 잘못된 JSON 줄은 건너뛴다. type=assistant, message.content가 string 또는 type=text 블록 배열인 항목 중 마지막 비공백 텍스트를 사용한다. tool_use/user/빈 assistant는 무시한다. 실패는 로그 후 빈 텍스트이므로 보통 Done. Codex는 transcript fallback을 쓰지 않는다.

### 7.5 중복 억제와 매핑 해석

source+session_id가 상태 키다. 질문/승인의 마지막 attention 시각과 별도 마지막 question 시각을 저장한다. Done만 억제한다. `Done>=attention`이고 elapsed가 attentionMs **이하**이거나, Codex question의 codexQuestionMs **이하**이면 dropped. 뒤에 승인이 와도 이전 Codex question 시각을 지우지 않는다. 빈 session은 억제하지 않는다. 오래된 상태는 큰 window+1000ms보다 지나면 삭제하고 4096개 포화 시 dictionary를 비운다. 중복 억제된/Unknown hook도 반복 정리에 전달된다.

매핑 순서:

1. source/event 지원 검사 → 아니면 ‘지원 안 함’/액션 없음.
2. source entry가 없으면 normalized=inherit, raw=off.
3. off면 조건도 실행하지 않음.
4. 조건을 위에서부터 case-insensitive 전체 cwd contains로 검사, 첫 일치 액션/‘조건: 문자열’.
5. custom이면 자체 액션/‘직접’, inherit이면 common 값/‘공통’. common이 null이어도 일치 조건은 우선한다.

에이전트는 현재 앱 프로필과 무관하게 Default 알림으로 처리한다. minInterval은 기본 300ms, throttle key는 `agent/source/eventKey`다. **session/조건은 키에 없으므로 서로 다른 프로젝트/세션도 같은 source/event의 간격을 공유한다.** legacy timing은 inherit이면 common scope, custom/off면 source scope 우선 후 common fallback이다.

전경 무시 조건은 global enabled OR legacy rule 옵션. 실제 foreground 프로세스 이름이 processNames에 있고 GetLastInputInfo로 본 시스템 idleSeconds가 activeInputSeconds **이하**면 disabled. 이 기존 시스템 입력에는 키보드도 포함되며 리마인드 MouseActivityTracker와 다르다. 이 도우미는 자기 프로세스를 제외하는 ForegroundMonitor와 별개라 실제 mapper가 foreground면 mapper 이름을 반환한다.

근거: [AgentHttpServer](../../src/JwHapticMapper/Agents/AgentHttpServer.cs), [Classifier/DuplicateFilter](../../src/JwHapticMapper/Agents/AgentEventClassifier.cs), [Pipeline](../../src/JwHapticMapper/Agents/AgentPipeline.cs), [TranscriptReader](../../src/JwHapticMapper/Agents/AgentTranscriptReader.cs), [Resolver](../../src/JwHapticMapper/Agents/AgentMappingResolver.cs), [AgentForeground](../../src/JwHapticMapper/Agents/AgentForeground.cs).

## 8. hook 설치/제거

### 8.1 파일·등록·소유권

| source | 대상 | 기본 등록 |
|---|---|---|
| claude | `%USERPROFILE%\.claude\settings.json` | Stop, Notification, PreToolUse(matcher=AskUserQuestion), SubagentStop, PostToolUse, UserPromptSubmit |
| codex | `%USERPROFILE%\.codex\hooks.json` | Stop, PermissionRequest, PreToolUse(matcher=`(^|__)(request_user_input|request_user_input_async)$`), PostToolUse, UserPromptSubmit |

Stop/Codex PermissionRequest/취소용 두 이벤트에는 matcher를 넣지 않는다. 여기에 지원되는 raw entry가 off가 아니고 `(custom이며 action 존재) 또는 conditions 있음`이면 해당 hook을 추가한다. raw inherit에 action만 보존된 경우는 설치하지 않는다.

Plan은 파일을 쓰지 않고 Before/After와 forwarding script 변경을 만들어 미리보기에 보여준다. UI에서 확인 후 Apply. saved mapping이 아닌 dirty draft로 설치하는 것은 막는다. Apply는 설정/script의 현재 내용이 Before와 정확히 같고 예상 경로/source/script인지 재검사한다. JSON root 또는 hooks가 object가 아니거나 hooks.<event>가 array가 아니면 파괴적으로 교체하지 않고 실패한다.

소유 handler는 type=command이면서 command 또는 commandWindows에 **`& rem JwHapticMapper:agent-hooks:v1`**가 들어 있는 것만이다. 문자열 JwHapticMapper가 우연히 들어간 타인 command는 제거하지 않는다. 소유 handler만 제거하고 빈 group은 키가 matcher/hooks뿐일 때만 제거한다. 타인의 group/handler/다른 설정은 보존한다. 빈 event array/property는 남을 수 있다. 재설치는 기존 소유 handler를 정리 후 재생성하므로 테스트 조건에서 idempotent다. 제거 시 forwarding script는 보존한다.

변경 전 `<path>.bak-yyyyMMdd-HHmmss-fff-<6hex>`로 복사하고 GUID temp 파일(UTF-8 no BOM)을 overwrite move한다. script도 내용이 달라지면 같은 방식으로 먼저 갱신한다. 설정+script 두 파일에 대한 전체 transaction은 없다.

### 8.2 실제 Windows JSON과 command

아래 블록은 소유 항목만 있고 raw opt-in을 추가하지 않은 기본 설치의 **전체 결과**다. §3의 예시처럼 raw.PreCompact를 켜고 설치하면 같은 handler의 PreCompact 항목도 추가된다. 예시 경로의 USER는 생성 당시 Windows 사용자 폴더다. 기존 설정이 있으면 이 handler들만 병합된다. `command`는 cmd.exe를 실행하고 `-EncodedCommand`는 UTF-16LE Base64 PowerShell의 `try { & '<forward.ps1>' -Source '<source>' } catch {} ; exit 0`를 담는다. Claude는 shell=powershell, Codex는 같은 Windows command를 commandWindows에도 기록한다.

Claude:

```json
{
  "hooks": {
    "Stop": [
      {
        "hooks": [
          {
            "type": "command",
            "command": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAGwAYQB1AGQAZQAnACAAfQAgAGMAYQB0AGMAaAAgAHsAfQAgADsAIABlAHgAaQB0ACAAMAA= >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\"",
            "timeout": 3,
            "shell": "powershell"
          }
        ]
      }
    ],
    "Notification": [
      {
        "hooks": [
          {
            "type": "command",
            "command": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAGwAYQB1AGQAZQAnACAAfQAgAGMAYQB0AGMAaAAgAHsAfQAgADsAIABlAHgAaQB0ACAAMAA= >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\"",
            "timeout": 3,
            "shell": "powershell"
          }
        ]
      }
    ],
    "PreToolUse": [
      {
        "hooks": [
          {
            "type": "command",
            "command": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAGwAYQB1AGQAZQAnACAAfQAgAGMAYQB0AGMAaAAgAHsAfQAgADsAIABlAHgAaQB0ACAAMAA= >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\"",
            "timeout": 3,
            "shell": "powershell"
          }
        ],
        "matcher": "AskUserQuestion"
      }
    ],
    "SubagentStop": [
      {
        "hooks": [
          {
            "type": "command",
            "command": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAGwAYQB1AGQAZQAnACAAfQAgAGMAYQB0AGMAaAAgAHsAfQAgADsAIABlAHgAaQB0ACAAMAA= >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\"",
            "timeout": 3,
            "shell": "powershell"
          }
        ]
      }
    ],
    "PostToolUse": [
      {
        "hooks": [
          {
            "type": "command",
            "command": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAGwAYQB1AGQAZQAnACAAfQAgAGMAYQB0AGMAaAAgAHsAfQAgADsAIABlAHgAaQB0ACAAMAA= >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\"",
            "timeout": 3,
            "shell": "powershell"
          }
        ]
      }
    ],
    "UserPromptSubmit": [
      {
        "hooks": [
          {
            "type": "command",
            "command": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAGwAYQB1AGQAZQAnACAAfQAgAGMAYQB0AGMAaAAgAHsAfQAgADsAIABlAHgAaQB0ACAAMAA= >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\"",
            "timeout": 3,
            "shell": "powershell"
          }
        ]
      }
    ]
  }
}
```

Codex:

```json
{
  "hooks": {
    "Stop": [
      {
        "hooks": [
          {
            "type": "command",
            "command": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAG8AZABlAHgAJwAgAH0AIABjAGEAdABjAGgAIAB7AH0AIAA7ACAAZQB4AGkAdAAgADAA >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\"",
            "timeout": 3,
            "commandWindows": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAG8AZABlAHgAJwAgAH0AIABjAGEAdABjAGgAIAB7AH0AIAA7ACAAZQB4AGkAdAAgADAA >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\""
          }
        ]
      }
    ],
    "PermissionRequest": [
      {
        "hooks": [
          {
            "type": "command",
            "command": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAG8AZABlAHgAJwAgAH0AIABjAGEAdABjAGgAIAB7AH0AIAA7ACAAZQB4AGkAdAAgADAA >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\"",
            "timeout": 3,
            "commandWindows": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAG8AZABlAHgAJwAgAH0AIABjAGEAdABjAGgAIAB7AH0AIAA7ACAAZQB4AGkAdAAgADAA >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\""
          }
        ]
      }
    ],
    "PreToolUse": [
      {
        "hooks": [
          {
            "type": "command",
            "command": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAG8AZABlAHgAJwAgAH0AIABjAGEAdABjAGgAIAB7AH0AIAA7ACAAZQB4AGkAdAAgADAA >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\"",
            "timeout": 3,
            "commandWindows": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAG8AZABlAHgAJwAgAH0AIABjAGEAdABjAGgAIAB7AH0AIAA7ACAAZQB4AGkAdAAgADAA >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\""
          }
        ],
        "matcher": "(^|__)(request_user_input|request_user_input_async)$"
      }
    ],
    "PostToolUse": [
      {
        "hooks": [
          {
            "type": "command",
            "command": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAG8AZABlAHgAJwAgAH0AIABjAGEAdABjAGgAIAB7AH0AIAA7ACAAZQB4AGkAdAAgADAA >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\"",
            "timeout": 3,
            "commandWindows": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAG8AZABlAHgAJwAgAH0AIABjAGEAdABjAGgAIAB7AH0AIAA7ACAAZQB4AGkAdAAgADAA >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\""
          }
        ]
      }
    ],
    "UserPromptSubmit": [
      {
        "hooks": [
          {
            "type": "command",
            "command": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAG8AZABlAHgAJwAgAH0AIABjAGEAdABjAGgAIAB7AH0AIAA7ACAAZQB4AGkAdAAgADAA >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\"",
            "timeout": 3,
            "commandWindows": "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand dAByAHkAIAB7ACAAJgAgACcAQwA6AFwAVQBzAGUAcgBzAFwAVQBTAEUAUgBcAEEAcABwAEQAYQB0AGEAXABSAG8AYQBtAGkAbgBnAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAFwASABvAG8AawBzAFwASgB3AEgAYQBwAHQAaQBjAE0AYQBwAHAAZQByAC0AZgBvAHIAdwBhAHIAZAAuAHAAcwAxACcAIAAtAFMAbwB1AHIAYwBlACAAJwBjAG8AZABlAHgAJwAgAH0AIABjAGEAdABjAGgAIAB7AH0AIAA7ACAAZQB4AGkAdAAgADAA >nul 2>&1 & rem JwHapticMapper:agent-hooks:v1\""
          }
        ]
      }
    ]
  }
}
```

forward script는 다음과 같다. stdin bytes를 Console.OpenStandardInput→curl stdin으로 그대로 복사해 한글/인용/`&`/`$`/backtick을 보존한다. stdout/stderr는 읽고 폐기하며 command wrapper도 `>nul 2>&1`이다. API 결정/차단 JSON은 출력하지 않는다. **curl network timeout=1초**, child wait=1300ms 후 kill, 외곽 hook timeout=3초다. 엄격한 end-to-end 1초 보장은 아니다.

```powershell
param([ValidateSet('claude','codex')][string]$Source)
$ErrorActionPreference = 'SilentlyContinue'
$process = $null
try {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = Join-Path $env:SystemRoot 'System32\curl.exe'
    $info.Arguments = '-s -m 1 -X POST http://127.0.0.1:47801/agent/' + $Source + ' -H "Content-Type: application/json" --data-binary @-'
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $info
    [void]$process.Start()
    $out = $process.StandardOutput.ReadToEndAsync()
    $err = $process.StandardError.ReadToEndAsync()
    [Console]::OpenStandardInput().CopyTo($process.StandardInput.BaseStream)
    $process.StandardInput.Close()
    if (-not $process.WaitForExit(1300)) { try { $process.Kill() } catch {} }
} catch {} finally { if ($process) { $process.Dispose() } }
exit 0
```

Codex hook 변경 뒤 `/hooks` 신뢰 검토는 사용자가 해야 한다. 앱이 신뢰 절차를 자동 승인하지 않는다. 취소용 hook을 기존 설치에 적용하려면 설치를 다시 실행해야 한다.

**다른 OS 메모 [추정]**: Windows command/script/NotifyIcon/WH_MOUSE_LL/WinEventHook/GetLastInputInfo/Mutex prefix와 `.exe` 매칭을 그대로 사용할 수 없다. macOS/Linux용 입력·전경·트레이·설정 경로·forward command와 도구 신뢰 절차를 별도 설계해야 한다. commandWindows는 Windows용으로 유지하고 다른 OS command는 해당 shell용으로 생성해야 한다. Tauri의 구체 API/version/권한 선택은 현재 C# 코드로 확정하지 않는다.

근거: [HookInstaller/ForwardScript](../../src/JwHapticMapper/Agents/HookInstaller.cs), [HookPreviewWindow](../../src/JwHapticMapper/UI/HookPreviewWindow.xaml), [IntegrationsViewModel](../../src/JwHapticMapper/UI/ViewModels/IntegrationsViewModel.cs), [설치 테스트](../../tests/AgentHooks.Tests/MigrationAndInstallTests.cs), [Windows transport 테스트](../../tests/AgentHooks.Tests/TransportTests.cs).

## 9. 디스패처

### 9.1 큐와 루프

| 경로 | 용량/정책 |
|---|---|
| 입력 마우스 | 32 DropOldest, 회차 최대 32 소비 |
| overflow 진단 | 32 DropOldest, gesture/wheel reset |
| 미리보기 | 32, TryWrite 실패 시 error |
| 에이전트 수신 후 inbox | 128, TryWrite 실패 시 dropped/로그; 회차 최대 128 소비 |
| CancelSignal 제어 | 128, 우선 소비; 포화 시 observe inbox fallback |
| High scheduler | 시작/앞 공백 현재 1개 + 대기 최대 3개; 초과 시 대기 중 가장 오래된 것 dropped |
| 반복 상태 | 최대 128, 포화 시 가장 오래 등록된 상태 제거 |
| 리마인드 대기 | 최대 128, 초과 시 가장 오래된 항목 expired/capacity |
| 리마인드 completion | unbounded, 실행 Task가 (IDs,성공)을 보내 디스패처가 정리 |

5ms PeriodicTimer 회차: 완료 Low/retired job 정리 → config/epoch/전경 변화 처리 → CancelSignal → agent inbox(반복 Observe, pending Observe, 일반 mapping dispatch) → TickReminders → TickAlerts → overflow/마우스 → LongPress/휠 종료 → preview. 네트워크/sequence delay를 루프에서 await하지 않고 job으로 실행한다.

### 9.2 우선순위·덕킹

HapticPriority enum: Low=Mouse/일반 preview, High=Agent/추가 반복/리마인드. 유효 매핑/연결/간격 판정을 통과해 High가 들어오면 즉시 Ducking 상태, 기다리는 Low/preview/overflow를 ducked로 비운다. 새 Low도 ducked. 기존 Low sequence는 다음 단계에서 duck generation 변경을 보고 종료한다. 이미 전송한 POST/물리적 진동에 취소 명령을 보내지 않는다.

High 상태: `Enqueued→PreGap→Executing+DurationHold→다음 High PreGap 또는 Tail→해제`. 앞 공백도 현재 작업으로 취급하며 뒤 요청이 이를 교체하지 않는다. 각 High에 preGap을 적용한다. 실행 Task가 끝났고 예약 duration도 지나야 완료한다. duration은 waveformAssumedMs(단일), sequence는 `각 delay + 각 waveform의 assumed 길이` 합이다. HTTP/실행이 더 오래 걸리면 그 완료를 기다린다. 완료 처리 시점부터 tail을 계산한다. Tail 중 새 High가 오면 새 preGap부터 시작해 마지막 작업 tail까지 연장한다. ducking=false도 High의 직렬/가정 길이 hold는 남고 Low 억제/공백만 사라진다.

설정 교체 또는 전체 on/off epoch 변경은 High/Low token·큐·반복을 reset한다. 전경만 변경되면 Low만 취소한다. queued High의 재발동은 이전 High 취소 규칙을 사용하지 않는다.

### 9.3 반복 알림

approval/question별 enabled 때 최초 유효 알림이 **High 큐에 등록된 시점**부터 interval을 계산한다. session_id가 비면 등록하지 않는다. 최초 이후 maxRepeats회(1/3…3/3)다. 반복 시각이 지나면 횟수를 증가시키고 next=현재+interval로 설정하므로 놓친 시간만큼 한 번에 몰아 재생하지 않는다. disconnected/Unavailable/foreground 무시로 재생하지 못한 due도 횟수를 소비할 수 있다.

다음 같은 source/session의 hook은 Unknown·dedupe된 Done·CancelSignal도 반복 상태를 지운다. 대상 앱이 foreground로 관측된 뒤 GetLastInputInfo로 본 **새 입력 시각**이 foreground 진입 이후면 중지한다. 이미 입력했거나 앱만 활성인 경우는 중지하지 않는다. 이 확인은 반복 상태가 있을 때 최대 10Hz다. global off/reset도 중지. 이미 재생 중 High는 완료하고 아직 시작하지 않은 invalid repeat는 scheduler에서 제거한다. 상태가 max에 도달해도 queued/running repeat가 남아 있으면 ID를 유효하게 유지한다.

### 9.4 마우스 활성화 리마인드 — 구현된 범위

현재 **코드 구현은 존재**하며 별도 tracker/queue/UI/마이그레이션 및 13개의 xUnit 실행 case가 있다. ‘물리 장치와 실제 도구에서 실검증까지 완료’로 해석하면 안 된다.

- MouseActivityTracker는 마지막 **비주입 마우스** 입력을 기록한다. 초기 마지막 시각=tracker 생성 시각, 훅 시작 때 GetCursorPos로 좌표 seed. `now-last>=idleSec*1000`이면 Idle, 그 전 Active.
- 보통 이동은 시각/기준 좌표만 저장하고 queue/할당/거리 계산을 하지 않는다. pending이 있을 때 Monitor를 켜고 순변위 dx/dy를 누적한다. `(dx²+dy²)>=activateMovePx²` 또는 클릭/휠 등 non-move로 activation counter/time을 publish하고 변위를 reset한다. 1px 왕복은 합산 경로 길이가 커도 활성화하지 않는다. 느린 한 방향 8+7px는 활성화한다. keyboard hook/키보드 idle을 새 판정에 쓰지 않는다.
- 유효한 최초 High가 실제 실행을 시작할 때(기존 preGap 이후), RepeatId=0이고 Idle이면 대상 event만 pending 등록한다. **HTTP 성공 전 등록**이다. Active면 최초 재생만 한다. register 시 생성 시각·반응 만료·최종 만료를 저장한다.
- activation 시각이 `[Created, ReactionUntil]`에 포함되고 창 길이가 >0이면 그 pending만 acknowledged. 그 외 남아 있던 항목은 activation+activateDelay 뒤 batch 후보가 된다. 추가 activation이 원래 due를 미루지 않는다.
- 같은 source/비어 있지 않은 session의 CancelSignal은 pending approval/question만 cancelled/handled. Stop 또는 새 approval/question은 이전 attention pending을 cancelled/superseded. idle/stop/subagentStop pending은 이 세션 규칙으로 지우지 않는다.
- 늦게 실행되는 오래된 초기 High가 pending을 다시 만들지 않도록 세션 signal 시각을 기억한다. handled signal은 `>=원래 수신 시각`, superseded signal은 `>원래 수신 시각`일 때 뒤늦은 attention register를 막는다. 상태 cap은 4096이다.
- 매 tick 만료 `now>=Expires`이면 expired/timeout. attention은 maxPendingMin, 나머지는 stopExpireMin. manual clear/cfg apply/off는 각각 cancelled/manual, settings, off.
- due batch는 그 activation 전에 생성된 항목만 포함한다. scheduler 대기 중 취소/만료를 다시 확인하고 실제 시작 시 priority를 다시 뽑는다. approval→question→idle→stop→그 외, 같은 순위는 최신 Created 우선이다.
- 가장 높은 액션 1회, optional subtle_collision을 나머지 수만큼 최대 3회/각 120ms 앞 delay로 붙인다. 파형 미지원이면 틱 생략. High 덕킹 적용. 단일 배치의 HTTP/sequence 성공 후 completion channel로 해당 ID들을 reminded 처리하고 지운다. assumed physical hold/tail 종료보다 목록이 먼저 비워질 수 있다.
- 이미 시작한 High는 처리 신호가 와도 플러그인 취소를 시도하지 않고 끝까지 간다. 사라진 batch의 늦은 completion이 새 batch의 queued 상태를 해제하지 않도록 ID를 비교한다. 실패/High overflow는 대기를 남겨 다음 activation으로 재시도한다. 재시작 복원은 없다.
- reminder enabled이며 **Idle 또는 pending이 하나라도 있으면** 반복 due를 보류한다(횟수 비소비). acknowledged/reminded/cancelled 및 batch 전송은 해당 source/session 반복을 정리한다.

### 9.5 리마인드 미완성·검증 대기 경계

| 항목 | 현재 사실 / 남은 범위 |
|---|---|
| 실제 MX Master 4 wake/파형 체감 | 자동 테스트는 fake plugin; 400ms가 장치 절전 유실을 해결한다는 증거 없음 **[추정]**. 실제 테스트 필요 |
| 실제 Claude/Codex 취소 hook | 설치 생성/transport/classifier는 자동 검증. 실제 도구 버전·trust 검토·session 상관 확인은 사용자 검증 필요 |
| 전체 앱의 키보드 비의존 | reminder tracker는 마우스 전용이지만 기존 modifier/foreground suppression/repeat 중지에는 키보드 상태/시스템 입력이 남아 있음 |
| Active로 시작한 반복이 나중에 Idle이 되는 경우 | repeat emission은 보류하지만 pending을 새로 생성하지 않는다. pending이 없으면 복귀 시 기존 repeat가 재개될 수 있어 **항상 ‘리마인드 1회로 대체’가 되는 것은 아니다**. 테스트는 최초부터 Idle인 경로만 다룸 |
| 실패·장기 sequence·경합 | 성공 FakeHTTP 및 대표 race는 검증. 실제 timeout/404와 reminder 실패 재시도, 전경/설정 변경을 섞은 장기 부하는 미검증 |
| ‘느낌/처리 완료’의 정확도 | mouse activation=느낌, 같은 session PostToolUse/UserPromptSubmit=처리 완료는 정책상 **[추정]**. 물리적 감지·특정 질문의 답변 ID 결합은 미구현 |
| 저장/자동 설치 | pending 영속화와 hook 자동 갱신은 미구현; 의도된 현재 범위. 기존 설치는 사용자가 재설치해야 함 |

근거: [HapticDispatcher](../../src/JwHapticMapper/Haptics/HapticDispatcher.cs), [AlertScheduling](../../src/JwHapticMapper/Haptics/AlertScheduling.cs), [MouseActivityTracker](../../src/JwHapticMapper/Input/MouseActivityTracker.cs), [PendingReminderQueue](../../src/JwHapticMapper/Haptics/PendingReminderQueue.cs), [ReminderTests](../../tests/AgentHooks.Tests/ReminderTests.cs).

## 10. UI

### 10.1 셸·공유 편집·트레이

1280×900 기본 창, min 900×640. 왼쪽 pane 216px, 상단 titlebar 40px, sidebar footer는 assembly version 한 줄. 메뉴 홈/규칙/웨이브폼, footer 연동/설정. 이벤트 로그는 sidebar에서 제거하고 settings 진단에서 이동한다. 창 닫기는 Hide이며 트레이 종료만 앱 종료다. 트레이 더블클릭/상태 창 열기로 창 표시·정상 크기 복원·활성화한다.

트레이 메뉴: 상태 창 열기 / 햅틱 켜기·끄기 / 종료. connected green, disconnected error, disabled gray+slash icon. pending이 있으면 connected/disconnected icon 위 warning 점을 표시하며 tooltip에 대기 알림을 덧붙인다. global off는 pending을 비운다. 배지 이미지는 미리 생성하고 종료 시 해제한다.

대부분 페이지는 단일 세로 ScrollViewer + auto-height content, padding32, max width1200, 중앙 배치다. AdaptiveGrid는 **창 전체 폭** >=1100이면 홈3열/파형4열, >=760이면 2열, 그 미만1열; gap16, 동일 폭/전체 자식 중 최대 높이, 마지막 줄도 동일 폭이다. minWidth 때문에 실제 앱에서 <760 분기는 보통 도달하지 않는다. 진단만 bounded grid 자체 스크롤이다.

EditorWorkspace가 rules/settings/agent mappings의 draft·Save/Revert를 공유한다. dirty면 저장 활성, 원래 값으로 되돌리면 비활성. 저장 시 전체 검증과 파일 저장 후 즉시 Apply, Revert는 현재 런타임 값. 테스트 ▶는 draft 액션을 Low preview로 넣지만 source 그룹 HTTP 테스트는 저장된 설정만 사용한다. 공통 off는 null로 저장하므로 reload 뒤 이전 액션 자체가 사라질 수 있다(다시 켤 때 UI fallback=대개 knock, subagentStop=completed).

### 10.2 페이지 요소

| 페이지 | 요소/동작 |
|---|---|
| 홈 | 전체 on/off ToggleSwitch, 플러그인 connected/address/최근 응답 수, 활성 profile/process/상속 표시, 평균/최대/최근100 통계/폐기 수, 최근 지연20개 막대, sent 최근6행(52px), 전체 로그 보기, 빠른 테스트4개(subtle_collision/damp_collision/damp_state_change/completed), 웨이브폼 이동 |
| 홈 리마인드 | pending>0일 때 ‘대기 중인 알림 N개 · 마우스를 움직이면 알려드려요’ + 지금 비우기. ducking 중 별도 일시 정지 문구 |
| 규칙 | profile chips, 추가/선택/메뉴에서 rename/delete/processNames/inherit/외부 앱으로 생성; 클릭/휠/제스처 그룹; 마우스만 편집 |
| 규칙 행 | 입력 아이콘/한글명(+Ctrl/Shift/Alt prefix), interval/휠 요약, waveform dropdown 또는 sequence mini chips, ▶, toggle. group 행 2px 간격, 첫/마지막 모서리. 한 번에 규칙 하나 펼침 |
| 펼친 규칙 | trigger dropdown, Ctrl/Shift/Alt 토글, interval slider(기존 큰 값이면 최대를 60000까지 확장), action kind, shared sequence editor, 규칙 삭제. off 행 opacity .55 |
| 공용 action editor | Waveform/Sequence 선택, 단계 리스트, 파형 추가, delay 기본80 추가, 삭제/상하 이동, timeline. mini chip은 첫4단계 +N, 파형은 `_` 앞부분 최대6자; 실제 실행 timeline이 아니라 delay clamp(8..100), waveform24 시각화 |
| 웨이브폼 | 이름/식별자 case-insensitive 검색, 4/2/1열 card, Title Case 이름/원본 ID/선택 설명, ghost play. API에만 있는 이름은 기타 |
| 웨이브폼 그룹 | 정밀 보조=subtle/damp/sharp_collision,damp_state_change; 진행=sharp_state_change,completed,mad,firework; 알림=knock,ringing,jingle; 나머지 기타 |
| 웨이브폼 설명 | subtle=가벼운 접촉/휠 노치, damp_collision=중간 세기/부드러운 감쇠, sharp_collision=강한 충돌감, damp_state_change=부드러운 전환, sharp_state_change=짧고 또렷한 펄스, completed=작업 완료, knock=질문·확인, ringing=급한 알림; 그 외 없음 |
| 연동 상단 | receiver 상태 한 줄, shared Save/Revert, 공통 normalized 5행 |
| Claude/Codex 그룹 | 등록 상태/last received/event/project/path, hook 설치/제거/테스트, 클릭하면서 테스트(3초 뒤 approval), 리마인드 테스트, 최근 수신5행(출처 진단으로 이동), 샘플 event/cwd, source별 5행 inherit/custom/off, 조건 편집/순서/▶, Codex detection 상태/모드/검증 안내 |
| 고급 원본 이벤트 | 접힌 그룹, source별 raw opt-in/액션/조건, unsupported row 비활성 및 이유 |
| 알림 옵션 | reminder 토글/6 numeric 값/틱/5대상, ducking 토글/pre/tail/가정 길이, foreground suppression/processes/입력 기준, dedupe/두 창, questionEndings 편집. 반복 옵션은 공통 approval/question 행을 펼쳐 enabled/간격/추가 횟수 편집 |
| 리마인드 테스트 | dirty면 거절, reminder/approval 대상 켜짐 필요. mouse idle가 idleSec가 될 때까지 250ms polling하고 sample approval 송신. 계속 입력하면 idleSec+60초에 취소. ‘반응 시간 지난 뒤 움직이기’ 안내. mouse detector가 아니라 테스트용 타이머만 UI Task 사용 |
| 설정 | wheel window/ticks/stop/end 파형, longPress/sequence 한도, fullscreen, plugin 주소/재연결, 맨 아래 진단→이벤트 로그 열기 |
| 진단 | §11의 별도 page/back, toolbar/필터/가상화 목록/선택 상세 |

on/off는 draft 저장과 독립적으로 즉시 런타임에 반영하고 config에도 저장한다. profile/rule 편집과 알림 옵션은 shared 저장이 필요하다. 실제 없는 단축키/시작 프로그램 기능 안내는 없다.

### 10.3 현재 디자인 토큰

| 항목 | 현재 값 |
|---|---|
| Accent | #5EB8FF; 선택 표시/주요 저장/켜진 toggle/focus 중심 |
| background/sidebar/card/border/expanded | #18181B / #1F1F23 / **#222227** / **#2C2C32** / #202025 |
| primary/secondary/divider | #F2F2F4 / #A8A8B3 / #2E2E34 |
| chip bg/text | #2A2A30 / #D6D6DC, border 없음 |
| history graph | **#66666F**; 최신은 accent, 폭6/간격3/최소 높이4, 최대40 |
| navigation selected/disabled button | #2B2B30 / #2C2C32 |
| connected/warning/error | #6CCB5F / #F2B84B / #FF8A80 |
| 카드/버튼/칩 radius | 14 / 8 / 7; grouped 행 모서리는 12 |
| padding/gap | page32/card20/group16, section24 등 8배수 중심; grouped 행 간2px는 예외 |
| 폰트 | embedded Pretendard Regular/Medium/SemiBold/Bold(OFL), embedded Cascadia Mono Regular(OFL). Fluent glyph는 Segoe Fluent Icons→Segoe MDL2 Assets |
| 크기 | 제목28 SemiBold, 설명14 Regular, section15 SemiBold, row14 Medium, body14, secondary12, mono12 Normal |
| rendering | TextFormattingMode Display, ClearType, UseLayoutRounding |
| target 높이 | 버튼/checkbox/숫자36 이상; group row min64, 최근 홈52, 진단40, 검색40 |
| 아이콘 | Fluent SymbolIcon; click/버튼은 Mouse glyph E962, wheel 위/아래, TapDouble/Timer/Drag/CheckmarkCircle, agent Bot+badge; 재생은 test용 Play. 진단 출처는 Mouse/Bot/Code |

underscores는 TextBlock 또는 RecognizesAccessKey=false로 보존한다. ghost play 기본 아이콘 중립색, hover 배경 #2F2F36/아이콘 accent. disabled 저장 텍스트 대비 >=3:1을 검사하며 실제 테스트 값은 약5.89:1이다.

App은 dark 고정/Mica 인자로 ThemeManager를 호출하지만 StatusWindow XAML은 WindowBackdropType=None 및 불투명 배경이다. **[추정]** 실제 composition 효과는 WPF-UI/OS에 의존할 수 있으므로 Mica 요구가 완전히 적용됐다고 간주하지 않는다. 이식의 확정값은 현재 토큰과 화면 구조다. 명시적인 Segoe UI 본문 fallback은 토큰에 없으며 font fallback은 플랫폼 확인 대상이다.

근거: [StatusWindow](../../src/JwHapticMapper/UI/StatusWindow.xaml), [Pages](../../src/JwHapticMapper/UI/Pages), [ViewModels](../../src/JwHapticMapper/UI/ViewModels), [DesignTokens](../../src/JwHapticMapper/UI/Resources/DesignTokens.xaml), [AdaptiveGrid](../../src/JwHapticMapper/UI/AdaptiveGrid.cs), [TrayIcons](../../src/JwHapticMapper/UI/TrayIcons.cs).

## 11. 진단 로그

### 11.1 수집과 결과

기존 native Recent 최대200, latency 최근100개(모든 latency 있는 POST 단계)를 보존한다. 평균/max는 이벤트 단위가 아닌 POST 응답 sample 기준이다. mouse 발생 시각→각 응답의 경과 시간이고 sequence는 뒤 단계 delay도 포함한다. agent는 receivedAt을 Stopwatch timestamp로 환산한다. dropped 수에는 queue/stale/sequence token 취소 등이 포함되지만 모든 suppressed/ducked 행을 무조건 더하는 것은 아니다.

| result | 현재 의미/표시 사유 |
|---|---|
| sent | HTTP 2xx, 물리적 완료 확인 아님 |
| throttled | minInterval 또는 빠른 wheel; 기존 결과에 두 원인의 세부 코드 없음 |
| dropped | 오래된/overflow/High 대기 초과/dedupe/token 취소 등, 원본 결과만으로 원인 모두 구분 불가 |
| disabled | 매핑/전체 off/전경·fullscreen/파형/지원 없음 등 |
| error | 연결/HTTP/404/preview 거절 등 |
| ducked | High 알림 억제 구간의 Low |
| pending | reminder 등록, DetailReason=idle |
| acknowledged | 반응 창 내 마우스 활성화, reason=reaction |
| cancelled | handled/superseded/off/manual/settings |
| expired | timeout 또는 capacity |
| reminded | 성공한 batch 정리, reason=mouse activation |

EventResult에는 event/waveform/latency/result/profile/source/project/classification/hookEvent/toolName/appliedMapping/repeat/detailReason이 있다. 기본 native 결과에는 원본 발생 DateTimeOffset, session_id, raw JSON, 고유 상관 ID가 없다. 파일 로그는 AppLog가 일자별 append하고 에러/설정/프로브/agent 분류 등을 기록한다. **모든 sent 마우스 행이나 raw JSON 전체를 파일에 기록하는 구현은 아니다.** 파일 로그 실패는 swallow하며 rotation/보존기한 정책은 없다.

### 11.2 표시 버퍼·가상화·필터

- UI 전용 ring 500개, object reference로 기존 native snapshot을 dedupe. 250ms batch. hidden이면 Rows/컬렉션 변경 알림을 중단하나 capture는 계속한다. 다시 visible이면 한 번 동기화한다.
- Pause는 표시 Rows를 고정하고 새 이벤트 N을 증가시킨다. N은 필터/그룹 전 raw 새 결과 수이며 ring에서 사라진 개수도 포함할 수 있다. Resume 후 한 번에 동기화한다.
- 자체 DataGrid scroll, recycling/pixel/row+column virtualization, 40px 고정 행. 공통 page ScrollViewer가 없다. 열 6개: 시간 HH:mm:ss.fff / 결과 점+문자 / 출처 Mouse·Claude·Codex / 이벤트(+×N) / 패턴 / 오른쪽 정렬 지연(ms). header nowrap, overflow ellipsis+tooltip.
- 원래 시간순에서 **연속한 두 항목**의 source/event/waveform/result가 같고 인접 시간차가 0..1초면 합친다. 고정 1초 bucket이 아니므로 긴 연속 run도 하나가 된다. 그룹당 최신 항목을 상세로 보여주고 첫 ID를 stable selection key로 쓴다. profile/project/session/repeat/사유는 grouping key가 아니다.
- source chips 3개 복수 선택; result chips 정상/문제/비활성. 문제=error/dropped/ducked/throttled. 정상=sent와 reminder lifecycle 5종. 기본 sources 모두 선택+모든 결과 그룹 선택+mouseProblemsOnly=true → agent 전부, mouse 문제만.
- search는 한글 표시/원본 event, pattern, project의 case-insensitive contains. source 최근 수신에서 열면 해당 source만 선택, result 모두, search 빈 값. filters/sources/mouseProblemsOnly/search를 diagnostics-ui.json에 보존한다. pause/selection/buffer는 저장하지 않는다.
- 지우기는 화면 buffer+raw cache만 비우며 기존 native Recent/Home 통계/파일 로그를 지우지 않는다. 이전 snapshot이 다시 표시되지 않도록 seen 상태를 유지한다. tooltip에 파일 유지 안내. 로그 폴더 열기는 explorer.exe로 logs 경로를 연다.

### 11.3 상세와 정확도 제한

선택 시 오른쪽320px. 결과 영역 폭<1000이면 아래200px로 이동하며 선택 없으면 목록이 전체 폭을 쓴다. hook/tool/session 앞8/project/적용 매핑/분류 근거/억제 사유/반복 marker/raw JSON fold+copy를 표시한다.

raw 캐시는 callback 이후 읽기 전용 관찰이며 최대500개/4Mi 문자다. source/hook/tool/project/classification이 같고 수신 후 10초 이내인 후보가 **하나**일 때 연결한다. 고유 상관 ID가 없어 **[추정] 연결**임을 시각 기준에 명시한다. 여러 후보면 session/JSON 확인 불가. 후보가 없으면 표시 capture 시각(최대250ms 간격)을 쓴다. original cache 만료/clear 후 copy 불가. 화면 JSON은32000자까지, copy는 원문 전체다. CancelSignal receipt/행은 숨긴다.

질문 근거는 tool 질문이면 tool 이름, Stop 질문이면 휴리스틱/원문 후보의 '?' 등을 설명한다. 상세 원인이 없는 기존 dropped/throttled/disabled는 가능한 원인 범위만 표시한다. native 200개가 capture 사이에 밀려 사라지면 500 ring도 이를 복원하지 못한다. 원본 파일 로그를 재생해 buffer를 복원하는 기능은 없다.

근거: [DiagnosticsBuffer](../../src/JwHapticMapper/UI/ViewModels/DiagnosticsBuffer.cs), [EventLogViewModel](../../src/JwHapticMapper/UI/ViewModels/EventLogViewModel.cs), [EventLogPage](../../src/JwHapticMapper/UI/Pages/EventLogPage.xaml), [AppLog](../../src/JwHapticMapper/Config/AppLog.cs), [진단 테스트](../../tools/MapperUiSmoke/DiagnosticsChecks.cs).

## 12. 테스트 케이스 목록 — 입력 → 기대 결과

### 12.1 범위와 실행 방법

`tests/AgentHooks.Tests`의 xUnit discovery 결과는 **92개 실행 케이스**다. 아래 C/M/I/D/A/R/T 번호는 theory의 각 입력까지 별도 행으로 펼친 92개와 대응한다. 하나의 Fact가 여러 assert를 포함하면 그 행의 기대 결과를 모두 보존해야 한다. HTTP/시계/포그라운드 입력의 fake를 Rust 테스트에서도 주입해야 하며 실제 햅틱 장치가 필요하지 않다. 이번 문서 작성에서는 `--list-tests`로 목록을 대조했으며 **테스트를 새로 실행한 결과로 기술하지 않는다**.

```powershell
dotnet build JwHapticMapper.sln
dotnet test tests/AgentHooks.Tests
dotnet run --project tools/MapperSmoke
dotnet run --project tools/MapperUiSmoke
dotnet run --project tools/Distribution/Smoke
powershell -NoProfile -File tools/Distribution/Test-Bootstrap.ps1
```

UI smoke는 Windows/WPF/STA 및 실제 레이아웃 루프가 필요하다. 아래 UI/배포 smoke는 xUnit 92개에 포함되지 않는 추가 회귀 계약이다. 물리적 마우스 체감/실제 Claude·Codex hook 전송은 자동 테스트와 구분한다.

### 12.2 분류기: 43개

근거: [ClassifierTests.cs](../../tests/AgentHooks.Tests/ClassifierTests.cs). 각 입력 JSON은 `hook_event_name`/`last_assistant_message`/`tool_name`/`notification_type`에 표의 값을 넣는다. 기본 fixture의 `cwd` 폴더명은 `한글 project`이며 source·원본 hook·tool·프로젝트가 보존됨도 검사한다.

`NormalizesDocumentedInputs`:

| ID | 입력 | 기대 결과 |
|---|---|---|
| C01 | Claude Stop, `Done.` | AgentDone |
| C02 | Claude Stop, `Continue?` | AgentQuestion |
| C03 | Claude Notification, permission_prompt | AgentApproval |
| C04 | Claude Notification, idle_prompt | AgentIdle |
| C05 | Claude Notification, auth_success | Unknown |
| C06 | Claude PreToolUse, AskUserQuestion | AgentQuestion |
| C07 | Claude PreToolUse, Bash | Unknown |
| C08 | Claude SubagentStop | AgentSubagentDone |
| C09 | Codex PermissionRequest, Bash | AgentApproval |
| C10 | Codex Stop, `Finished` | AgentDone |
| C11 | Codex PreToolUse, functions__request_user_input_async | AgentQuestion |
| C12 | Codex UserPromptSubmit, `Question?` | CancelSignal(질문 판별 안 함) |
| C13 | Codex Notification, permission_prompt | Unknown |

`LastNonCodeLineHeuristic`(fixture 어미 `인가요`, `주세요`, `할까요`):

| ID | 입력 텍스트(`\n`은 줄바꿈) | 기대 질문 여부 |
|---|---|---|
| C14 | `Question?\n\n` | true |
| C15 | `진행할까요` | true |
| C16 | `맞는 것인가요` | true |
| C17 | `확인해 주세요` | true |
| C18 | `Continue？` | true |
| C19 | `Question?\nFinished.` | false |
| C20 | `Done` 다음 csharp fence 안에 `Question?` | false |
| C21 | `Question?` 다음 fence 안에 `ignored` | true |
| C22 | `Done` 다음 `~~~` fence 안에 `Question?` | false |
| C23 | `Done\n    Question?` | false(4칸 들여쓰기 제외) |
| C24 | 닫히지 않은 fence 안의 `Question?`만 | false |
| C25 | 빈 문자열 | false |

`CodexDetectionModes`(Stop `Continue?`)와 `CodexToolMatcher`:

| ID | 입력 | 기대 결과 |
|---|---|---|
| C26 | auto, tool 미관측 | AgentQuestion |
| C27 | auto, tool 관측됨 | AgentDone |
| C28 | tool, 미관측 | AgentDone |
| C29 | heuristic, 관측됨 | AgentQuestion |
| C30 | off, 미관측 | AgentDone |
| C31 | request_user_input | tool matcher true |
| C32 | request_user_input_async | true |
| C33 | mcp__x__request_user_input | true |
| C34 | functions__request_user_input_async | true |
| C35 | not_request_user_input | false |
| C36 | request_user_input_extra | false |

| ID | 테스트 메서드 / 입력 | 기대 결과 |
|---|---|---|
| C37 | `MalformedPayloadThrowsPurely`: `{`, `[]` | 순수 분류기 JsonException; 서버의 예외 격리는 별도 계약 |
| C38 | `TranscriptIsFallbackOnlyForClaude`: 빈 Claude Stop+fallback `Continue?`; 빈 Codex; 명시 Claude `Done.`; JSONL의 bad/user/non-text 블록 | 각각 Question/Done/Done; 마지막 유효 assistant text만 사용 |
| C39 | `SessionAttentionSuppression`: Claude Question 후 Done +1400ms | 억제; 다른 source/session은 억제 안 함 |
| C40 | 같은 Claude 입력 +1600ms | 억제 안 함 |
| C41 | 같은 Codex 입력 +2900ms | 억제 |
| C42 | 같은 Codex 입력 +3100ms | 억제 안 함 |
| C43 | `ApprovalUsesOnePointFiveSecondsAndDoesNotEraseCodexQuestion`: Q t0→Approval t1s→Done t2.8/3.1; 별도 Approval→Done1.4/1.6 | true/false; true/false. Approval이 Codex Q의 3초 기록을 지우지 않음 |

### 12.3 매핑 해석기: 16개

근거: [MappingResolverTests.cs](../../tests/AgentHooks.Tests/MappingResolverTests.cs).

| ID | 테스트 메서드 / 입력 | 기대 결과 |
|---|---|---|
| M01 | `ModeAndSourceResolution`: Claude inherit | common damp_state_change, origin 공통; Codex 영향 없음 |
| M02 | 같은 custom knock | knock, origin 직접 |
| M03 | 같은 off | action null, origin 끄기 |
| M04 | `ConditionsWinInOrderEvenOverInheritedNullButOffWinsEverything`: common stop null; STAYG/stayg-pms 두 조건, 순서 변경, no-match, off | 대소문자 무시 첫 조건; 역순이면 다른 action; no-match null; off면 조건도 무시 |
| M05 | `UnsupportedAndUnsafeEventsNeverResolve`: Codex idle/normalized subagentStop, Claude FileChanged/WorktreeCreate에 action/조건 | 전부 재생 안 함 |
| M06 | `RawIsOptInAndCodexSubagentStopUsesRawPath`: Codex raw.SubagentStop 기본→custom completed | 기본 off; 활성 시 Raw 분류→completed |
| M07 | `NewCustomPatternRetainsMigratedCommonTimingUntilAStoredSourceOverrideExists`: common81ms/suppress true 후 source custom; source metadata99/false 추가 | 처음 81/true 상속, 명시 override 후99/false |
| M08 | `ValidationAndSerializationKeepCommonNullAndRejectInvalidCustomOrConditions`: common null/custom no-action/공백 조건/정상 stayg/common raw | null 직렬화 유지·마우스에 Agent rule 없음; 잘못된 항목 거부·stayg 허용·common raw 거부 |
| M09 | `V3MigrationPreservesMouseRulesOverridesIntervalsForegroundAndBackup`: wheel8·common completed71/true·Claude knock99/false·Codex question off·legacy custom.exe/17s | 마우스 동일, v6 변환과 metadata/foreground 보존, 원본 backup; 재읽기 backup 추가 없음, 다시 v3 넣으면 별도 backup |
| M10 | `InstallerRegistersOnlyEnabledSafeRawAndKeepsNormalizedHooks`: Claude SessionStart custom/PreCompact off/WorktreeCreate | 안전한 SessionStart만 추가, Stop 유지; 끄고 재설치 시 SessionStart 빈 배열 가능 |
| M11 | 같은 Codex 입력 | 동일 opt-in 규칙 및 기본 hook 유지 |
| M12 | `AllSupportedSamplesClassifyToTheirCatalogKey`: Claude 지원 catalog 전 항목 sample | 모든 sample이 해당 key로 분류 |
| M13 | 같은 Codex 지원 catalog | 동일 |
| M14 | `MessageDisplayObserverRegistersWithoutDecisionOrReplacementOutput`: MessageDisplay 설치 | observer 등록만, displayContent/hookSpecificOutput 생성 안 함 |
| M15 | `SyntheticCodexQuestionDoesNotConfirmRealToolDetection`: synthetic question tool | Question 분류 가능하나 관측 flag/파일 생성 안 함 |
| M16 | `DedupeWindowsAreConfigurableAndCanBeDisabled`: attention10ms/question50ms, Done40/60; Enabled false; 두 창0 | true/false; disable 시 기록 초기화·억제 없음; 0도 억제 없음 |

### 12.4 마이그레이션·설치: 4개

근거: [MigrationAndInstallTests.cs](../../tests/AgentHooks.Tests/MigrationAndInstallTests.cs).

| ID | 테스트 메서드 / 입력 | 기대 결과 |
|---|---|---|
| I01 | `V2MigrationBacksUpAndPreservesMouseValues`: enabled false/wheel9/min47/seqMax50의 v2 | 값 보존·v6·원본v2 backup, Agent rule 분리·common5개·stop damp_state_change; 재읽기 멱등 |
| I02 | `InstallAndRemoveOnlyOwnedHandlers`: Claude, foreign custom keep42와 우연히 JwHapticMapper 포함 command | 6개 owned 기본 hook; preview 무변경, Apply backup+script, 재설치 동일, foreign 보존, 제거는 owned만 |
| I03 | 같은 Codex | 5개 owned 기본 hook; commandWindows; PermissionRequest/Stop matcher 없음, PreToolUse 지정 regex; foreign 보존 |
| I04 | `PreviewConflictAndInvalidJsonNeverOverwrite`: preview 후 외부 수정; 대상 `{` | 전자는 IOException·script 생성 안 함; 후자는 JSON 오류·원본 덮어쓰기 없음 |

### 12.5 HTTP→분류→디스패치: 4개

근거: [DispatcherTests.cs](../../tests/AgentHooks.Tests/DispatcherTests.cs).

| ID | 테스트 메서드 / 입력 | 기대 결과 |
|---|---|---|
| D01 | `HttpSamplesClassifyResolveConditionsAndUseExistingSequenceEngine`: Claude stayg question, Codex stop custom, Claude raw.SessionStart, 이후 global off | 202→조건 ringing/20ms/completed, Codex knock, raw completed, 매핑 origin 기록; off 후 추가 POST 없음 |
| D02 | `AgentsUseDefaultAcrossFullscreenAndProfileSwitches`: Code 전체화면에서 Question 시퀀스, 중간 브라우저로 전환 | Default 기준 knock 두 번 완료; 프로필/전체화면으로 Agent 중단 안 함 |
| D03 | `SourceSpecificRulesAndActiveInputFilter`: Code 입력1초/15초, Codex stop off, Claude Done | 1초 suppressed,15초 ringing 허용; Codex off, Claude damp 허용 |
| D04 | `AutoToolObservationPersistsButStopTestDoesNotConfirmIt`: Stop 후 진짜 Codex 질문 tool 수신·상태 재생성 | Stop만으로 flag 안 켜짐; 진짜 tool은 파일 저장·재로드, auto Stop `Continue?`→Done |

### 12.6 덕킹·반복: 8개

근거: [AlertDuckingTests.cs](../../tests/AgentHooks.Tests/AlertDuckingTests.cs). 시간은 fake clock ms다.

| ID | 테스트 메서드 / 입력 | 기대 결과 |
|---|---|---|
| A01 | `GapPlaybackTailAndThreeWaitingAlertsDropOldest`: pre150/duration250/tail600; 실행1+대기4 | 대기 oldest 폐기·3개 유지;149 시작 안 함/150 시작,399 미완료;400에서도 Task 미완료면 대기. 이후 시작550/950/1350, 마지막 완료1600,2199 duck/2200 해제; Low<High |
| A02 | `NewHighDuringTailExtendsPauseAndDisabledDuckingHasNoGaps`: 첫150→400, tail 중900에 새 High; duck off | 새1050→1300,1900 해제; off는 gap/Low 정지 없음. 단일 길이250, wave+120+wave620 |
| A03 | `RepeatStopsOnlyOnSameSourceSessionOrFreshTargetInputOrOff`:1초/max3; 다른 source/session hook, 같은 hook, Code 진입 전/후 입력, off | 1000 repeat1/3; 다른 식별자는 유지, 같은 것은 취소; 진입 전 입력 유지·진입 후 새 입력 취소; off 모두 취소 |
| A04 | `RepeatLimitsCountAndCancelsQueuedRepeatBeforePlayback`: interval1/max2;999/1000/2000/3000; 대기 repeat 취소 | 없음/1/2/없음; outstanding 동안 상태 유지 후 prune; 취소된 대기는 재생 안 함; 기본 off 등록 안 함 |
| A05 | `V4MigrationBacksUpAndPreservesMappingsAndMouseRules`: v4에 duck/repeat 없음, custom knock | v6·backup·mouse/mapping 보존; duck true/repeat off; 멱등; 음수 preGap 거부 |
| A06 | `InFlightMouseSequenceNeverResumesAfterHighArrives`: Low subtle→120ms→damp, 지연 중 High ringing 후 duck 끝 | 이미 진행한 subtle 이후 Low damp는 영구 취소, ducked |
| A07 | `DispatcherDucksQueuedAndNewMouseThenResumesAfterTail`: 시작 전 Low+High, 정지 중 Right,pre150 | 기존/신규 Low ducked;149 POST0/150 ringing;999 정지/1000 재개 후 Left subtle |
| A08 | `UnknownNextHookCancelsRepeatsThroughPipelineWithoutChangingClassification`: approval 반복 후 같은 세션 Unknown hook | Unknown은 disabled 상태로 남고 다음 반복은 취소 |

### 12.7 마우스 활성화 리마인드: 13개

근거: [ReminderTests.cs](../../tests/AgentHooks.Tests/ReminderTests.cs). CancelSignal의 4개 theory 입력을 별도 행으로 표시한다.

| ID | 테스트 메서드 / 입력 | 기대 결과 |
|---|---|---|
| R01 | `MouseIdleBoundaryDisplacementJitterAndClicks`: idle20;19999/20000;1px 왕복100번;8+7px;클릭;monitor off 10000 Observe | Active/Idle, 왕복 활성화 없음,15px 활성화·클릭 활성화; 일반 관찰 heap 할당0 |
| R02 | `ReactionAcknowledgesButLaterActivationWaitsConfiguredDelay`: pending0→활성1999; 새 pending3000→활성5001 | 첫 acknowledged 제거; 둘째5400 없음/5401 한 batch, 중복 Take 없음, 완료 reminded·pending0 |
| R03 | `CancelSignalsAreSilentAndClearOnlyMatchingAttention`: Claude PostToolUse | CancelSignal·catalog 제외; 같은 세션 approval/question만 handled 취소, idle/다른 세션 유지 |
| R04 | 같은 Claude UserPromptSubmit | 동일 |
| R05 | 같은 Codex PostToolUse | 동일 |
| R06 | 같은 Codex UserPromptSubmit | 동일 |
| R07 | `SessionProgressSupersedesAndLateRegistrationCannotReviveHandledAlert`: 옛 approval→새 approval→Stop; 처리 신호 뒤 늦은 옛 알림 등록 | 이전 superseded, Stop attention 제거, tombstone이 늦은 등록 방지 |
| R08 | `ExpiryOffPriorityAndCountTicks`: stop/idle/question/approval, attention1분/other2분,20개 대기 | approval 최우선;60000에 attention2개만 만료;off 비움; 추가 tick≤3·지연합360; 옵션off/파형없음은 suffix 없음 |
| R09 | `RepeatsDeferWithoutConsumingCountAndCancelOnReplacement`:5000까지 defer 후 해제·Observe | defer 동안0회, 해제 첫 반복1번; 다음 hook 취소 |
| R10 | `ActivationDuringQueuedBatchIsRetainedOnlyForAlertsAlreadyCreated`: delay/reaction0, batch1 대기 중 새 pending+activation | 새 activation은 이미 생성된 알림에만 적용, batch1 완료 뒤 batch2; 옛 completion이 새 batch guard 해제 안 함; off 비움 |
| R11 | `V5BackupPreservesMouseAndRemovesNowReservedRawMappings`: v5 raw.PostToolUse custom | v5 원본 backup, mouse 보존, reserved mapping 제거, reminder 기본 true; idle0 거부 |
| R12 | `IdleStillPlaysImmediatelyDefersRepeatsThenRemindsOnceOnMouseActivation`:idle1/reaction200/gap0/tail0/assumed1/min0 | Active 첫 POST1/pending0;2000 Idle POST2/pending1;4000 반복 보류;14px 무반응·15px 활성;4399 없음/4400 POST3/reminded0;10000 추가 없음 |
| R13 | `ControlSignalCannotSoundOrReviveQueuedPending`:30000 Approval 대기,30001 PostToolUse 뒤 Run | 원래 initial POST1은 발생하나 pending0; CancelSignal 진동/결과행/대기 부활 없음 |

### 12.8 전송: 4개

근거: [TransportTests.cs](../../tests/AgentHooks.Tests/TransportTests.cs).

| ID | 테스트 메서드 / 입력 | 기대 결과 |
|---|---|---|
| T01 | `AcknowledgesBeforeConsumptionAndEnforcesSize`: 소비 block, malformed 첫/둘째 POST, health; length/chunked 1MiB+1; 다른 source | 먼저 모두202·health200; oversized413·source404; 소비 해제 뒤 첫 예외 격리, 다음 payload도 처리 |
| T02 | `WindowsForwarderPreservesBytesAndIsSilent`: Claude PowerShell, 한글/따옴표/&/$/backtick/개행 UTF-8 stdin | 원본 bytes·source 정확, 종료0/stdout·stderr 빈 값; offline도0/무출력 |
| T03 | 같은 Codex PowerShell | 동일 |
| T04 | 같은 Codex cmd | 동일 |

### 12.9 MapperSmoke — 입력/실행기 25개 추가 검사

근거: [Program.cs](../../tools/MapperSmoke/Program.cs). 아래 번호는 파일의 Check 순서와 대응한다.

| ID | 입력 | 기대 결과 |
|---|---|---|
| S01 | 첫 LeftDown | 즉시 LeftDown |
| S02 | Down0/Up20/Down100, double500/폭4 | 두 번째 LeftDown+DoubleClick |
| S03 | 누름 후499/510/700 | long 없음/1회/추가 없음 |
| S04 | 누름 후1px 이동 | long 취소 |
| S05 | 누른 채5px 이동 후 release | DragStart→DragEnd |
| S06 | 4ticks/30ms,5번째45ms, stop250/260 | 4개 느림·5번째 빠름; stop1회만 |
| S07 | v1 enabled false/min42 | backup·v6·값 보존 |
| S08 | 변환된 설정 재읽기 | 멱등 |
| S09 | waveform/80ms/waveform JSON | root waveform null·3단계 유지 |
| S10 | Code profile own LeftDown+Default LeftUp | process 대소문자 무시·own override/inherit |
| S11 | Ctrl 규칙에 Ctrl, Ctrl+Shift | 전자만 매칭 |
| S12 | 음수 interval | 검증 거부 |
| S13 | LeftDown1000ms 과거 | POST 없음·Dropped1 |
| S14 | interval100에 연속 Down2개 | sent1/throttled1·latency sample1 |
| S15 | global off 후 LeftUp | POST 없음 |
| S16 | fullscreen pause | POST 없음 |
| S17 | Code profile 전환 | 자체 damp 사용 |
| S18 | plugin offline 후 probe 회복 | 예외 격리·재연결 |
| S19 | Right subtle/250ms/damp 중 LeftUp | LeftUp이 마지막 damp보다 먼저 실행 |
| S20 | 같은 시퀀스70ms 후 재발동 | 이전 마지막 damp 취소 |
| S21 | 재발동 시퀀스 완료 대기 | 새 damp 실행 |
| S22 | 진행 중 fullscreen | 뒤 damp 취소 |
| S23 | 404 후 같은 파형 재요청, 이후 probe | probe 전 retry 안 함·probe 후 재평가 |
| S24 | seqMax100에250ms delay | 검증 거부 |
| S25 | cancellation | dispatcher Task 정상 종료 |

### 12.10 UI smoke — 제품 동작/레이아웃/진단

아래는 xUnit 외 **기존 모든 Check의 검증 내용을 묶은 표**다. 동적 폭/페이지/font loop는 표의 입력 집합 전체를 실행한다. Rust에서는 UI 구조가 달라도 사용자 관찰 결과를 보존하고 WPF 전용 assert는 대응 프런트엔드 검사로 바꾼다.

근거: [UI Program.cs](../../tools/MapperUiSmoke/Program.cs).

| 입력 | 기대 결과 |
|---|---|
| 초기 editor; 기존 interval5000 | clean·Save 불가; slider maximum이5000 이상 |
| draft waveform 변경, 다시 원래 값, Ctrl 선택 | runtime 불변·dirty/Save 가능→clean/Save 불가; Ctrl+label |
| 두 규칙 순서대로 펼치기 | 마지막 하나만 펼침 |
| 3단계 sequence, 이후6단계 | serialize/timeline3; 미니4개+`+2`, subtle 축약 |
| LeftDown/X1Down, 휠/제스처6종, Preview | mouse glyph E962; 나머지6종 서로 다른 아이콘; Preview에 Play 아이콘 사용 안 함 |
| subtle_collision/new_waveform | 지정 설명/빈 설명 |
| Settings LongPress700→Revert | 공통 draft dirty,500/clean 복원 |
| approval/question/stop repeat,interval25 | 앞2개만 편집 가능;25 직렬화·dirty |
| duck pre200→Revert | roundtrip200→150,repeat off/clean |
| reminder defaults→idle35→Revert | enabled20/15·approval true/stop false;35 roundtrip·dirty→20/clean |
| catalog/규칙 그룹/공통 action editor | CancelSignal 없음; 에이전트 그룹은 규칙 페이지에 없음; 마우스·agent 같은 editor 타입 |
| custom question+stayg condition; unsupported Codex raw.PermissionDenied | roundtrip 보존; 미지원 항목 readonly이나 저장 보존 |
| 조건2개 순서 변경→삭제 | serialize 순서 반영; 삭제 후1개 |
| Codex idle; agents tool/foreground10; 감지off | idle disabled; 설정 roundtrip; 꺼짐/응답 종료 표기 |
| 그룹 test event question+cwd C:/stayg, 이후 draft dirty | 정상 chosen event/cwd 전달; dirty면 전송 차단(행 preview와 다름) |
| 검색 NEW_의 other waveform→no-match | 대소문자 무시 검색·기타 그룹·빈 상태 |
| Mouse sent+disabled 기본→MouseProblemsOnly false | 처음0행→2행 |
| latency graph | 각 높이≥4, 마지막 하나만 IsLatest |
| clear→값이 같은 새 객체→결과 filter 조합 | 현재0행; 새 객체 표시; 여러 결과 동시 표시 |
| 6페이지 Measure/Arrange | XAML/layout 유효 |
| 중앙 Accent token/disabled Save template | #5EB8FF; 대비≥3:1, 지정 배경·글자색/Opacity1 유지 |
| Button/CheckBox/Slider | 공통 MinHeight≥36 |
| UI 검사 전체 후 runtime config serialize | 시작 설정과 동일 |

근거: [DiagnosticsChecks.cs](../../tools/MapperUiSmoke/DiagnosticsChecks.cs).

| 입력 | 기대 결과 |
|---|---|
| capture 후100ms/300ms flush | 250ms 이내 개별 publish 없음;300ms 한 batch |
| 600개 capture | ring500·첫 ID101 |
| hidden flush→visible→pause+new1→resume→hidden | hidden Rows notify0;복귀1회/500;pause 동일 Rows 참조·새1 표시;resume1회·카운트 비움;hidden 갱신 중지 |
| clear 후 새 capture | 화면 buffer만 제거·새 항목 정상 |
| Claude만/search stayg/MouseProblemsOnly false 저장 후 VM 재생성 | 필터만 복원·haptic 설정 불변 |
| 같은 key0/800ms와3초 뒤 | 앞 둘만×2, 총2그룹 |
| 유일 receipt와 prefix12345678, 이후 같은 후보 추가 | 첫 raw/session 연결; 둘 이상이면 Receipt null로 추정하지 않음 |
| native viewport에500행 | 실제 생성된 row<100 |
| selection, 넓은/좁은 viewport, deselect | 상세 오른쪽320→아래→숨김·목록 전체폭 |
| DataGrid | 6열/40px/virtualization/recycling/pixel scroll |
| 빠른 synthetic wheel128×120=15360개 | ring500, 같은 결과1그룹×500, batch P95<250ms(현재 환경 측정으로 보장한 값 아님) |

근거: [LayoutChecks.cs](../../tools/MapperUiSmoke/LayoutChecks.cs).

| 입력 집합 | 기대 결과 |
|---|---|
| Pretendard Regular/Medium/SemiBold/Bold | 앱 내장 glyph typeface, 정확한 weight |
| 폭1600/1100/900, 각 페이지 | 단일 세로 scroll/내용≤1200·양수폭·컨트롤 내용폭 안·맨 아래 도달 가능 |
| 같은 폭 Home/Waveforms adaptive grid | wide3/4 또는 mid2, 마지막 미완성 행도 동일 폭 |
| 진단 페이지 | 공통 ScrollViewer 대신 Grid/DataGrid 자체 scroll·40/recycling/pixel·행/열 가상화 |
| 규칙 펼침·agent sequence/conditions/raw·approval repeat 펼침 | 필요한 editor 표시, repeat 입력2개와 toggle binding |
| reminder/duck 설정 펼침 | reminder 숫자6개 표시, enabled/countTicks toggle 기본 checked |
| MainWindow | Min900×640 |
| navigation→Settings OpenLog→Back→source Codex 최근 수신 | sidebar 진단 없음·설정에서 열림·뒤로 설정 복귀·Codex 단독 필터 |
| native NavigationView frame, 각 폭·페이지 | outer dynamic scroll 비활성, 페이지 렌더, 같은 breakpoint |

### 12.11 배포 회귀 검사

근거: [Distribution Smoke](../../tools/Distribution/Smoke/Program.cs), [Test-Bootstrap.ps1](../../tools/Distribution/Test-Bootstrap.ps1).

| 입력 | 기대 결과 |
|---|---|
| 첫 실행 preset 없음 | preset copy true, 읽으면 유효v6 |
| 기존 config 존재 | copy false·bytes 보존 |
| 같은 빈 target에4개 동시 준비 | 정확히1회 copy·유효v6 |
| invalid preset JSON | 쓰기 전 거부·target directory 없음 |
| plugin health+waveforms | healthy 및 subtle_collision capability 검사 |
| offline / cancellation | false·예외 격리 / OperationCanceledException 유지 |
| runtime directory 없음 | desktop runtime 미충족 |
| .NETCore8.0.1만 | 미충족 |
| Desktop10.0.15 추가 | .NET8 대체 불가 |
| Desktop8.0.99-preview 추가 | preview 제외 |
| stable core+desktop8.0.1 | 충족 |
| minimum8.0.34 요청에8.0.1만 | 미충족 |

## 13. 알려진 문제와 미완성 항목

### 13.1 마우스 활성화 리마인드: 구현됨 / 제한 / 검증 필요

**구현됨:** v6 모델·v5 포함 마이그레이션/backup, 저할당 MouseActivityTracker, pending·reaction·handled/superseded·expiry/off 정리, 활성화 지연·우선 패턴/개수 tick, High/ducking 재사용, Idle 반복 보류, 취소 hook 설치/제거, 홈/트레이/연동/진단 UI, 테스트 버튼 및 12.7의 자동 테스트가 존재한다. 진행 중 목표만 있고 빈 skeleton인 기능으로 분류하면 안 된다.

**요구를 완전히 충족하지 않는 경계:**

- Active에서 최초 알림을 받아 pending을 만들지 않은 뒤 Idle이 되는 경우, 반복은 보류하지만 pending으로 전환되지 않는다. 다시 활성화되면 일반 반복이 재개될 수 있어 「항상 400ms 뒤 한 번의 리마인드로 대체」가 모든 전이에 성립하지 않는다.
- 이동 기준은 경로 길이 합이 아니라 관찰 구간의 **순변위**다. 왕복 손 떨림은 무시한다. 요구문에서 말한 누적 거리와 다르지만 테스트가 현 동작을 고정한다.
- pending은 High 실제 시작 시 등록하며, HTTP 성공/물리 진동 확인 뒤가 아니다. disconnected/404 등의 실패여도 pending이 남을 수 있다. 반대로 global off/매핑off/필터/스로틀/미지원/queue discard 때문에 처음부터 High가 만들어지지 않으면 pending도 없다. 「항상 즉시」는 기존 게이트와 preGap/High 대기열 범위 안에서만 성립한다.
- handled가 이미 시작된 High를 취소하지 않으며, 대기 중이던 원래 알림도 한 번 울릴 수 있다(R13). 취소 신호는 pending/반복 정리이며 플러그인 진동 취소가 아니다.
- pending은 메모리 전용이다. 앱 재시작/설정 적용 때 보존하지 않는다. 실패한 reminder는 다음 활성화에 재시도할 수 있으며 부분 시퀀스 성공분까지 다시 재생될 수 있다.

**사용자/장치 검증 필요:** 실제 Claude/Codex의 PostToolUse·UserPromptSubmit payload 및 session 상관, Codex 질문 도구 PreToolUse 수신, 설치 후 도구 재로딩/신뢰 승인, 무선 절전 후400ms 지연 효과, 물리적 체감과 tray badge. 자동 테스트는 샘플 JSON/가짜 HTTP·clock을 검증하며 실제 hook 도구와 장치 실행을 증명하지 않는다. [추정] PostToolUse는 해당 approval/question에 대한 응답일 가능성이 높으나 tool_use_id와 결합하지 않아 동일 세션의 다른 도구 실행도 attention을 취소한다.

### 13.2 현행 동작을 조용히 바꾸지 말아야 할 제한

| 영역 | 현재 제한/불일치 | 이식 시 주의 |
|---|---|---|
| 프로필 | 임계값이 각 profile에 저장되지만 runtime은 Default 사용 | UI상 저장 가능하다는 이유로 앱별 적용을 추가하지 않기 |
| 시퀀스 | 설정 검증은 delay 합, ducking은 가정 waveform 길이까지 합; Agent 검증10초와 실행 Default cap도 다름 | 검증·실행·reservation을 같은 길이로 합치면 동작 변경 |
| click/long | double은 첫·둘째 LeftDown 추가로 발생; long은1px만 움직여도 취소 | 단일 click 지연/보류, 이동 tolerance를 임의 추가하지 않기 |
| 취소/전달 | 202는 수신 접수, 2xx는 HTTP 완료이며 실제 햅틱 전달 확인 아님 | 소리/진동 완료 피드백이 있는 것으로 UI·로직 설계하지 않기 |
| High | 큐 대기 최대3, 오래된 것 폐기; 완료는 Task와 추정 길이로 판정 | 실제 파형별 길이 정보는 현재 API에 없음 |
| 설정 오류 | startup invalid이면 메모리 기본값, watcher invalid이면 현재값 유지 | 이후 명시적 저장/전체 on-off 저장은 설정 파일을 바꿀 수 있음 |
| 미지원 매핑 | 저장·편집왕복으로 남을 수 있어도 resolver는 거부 | 불필요하다고 일괄 삭제하면 사용자 설정 보존 계약 위반 |
| 진단 손실 | core recent200→UI polling500 buffer, polling 사이200개 초과는 복원 불가 | 500개 무손실 이벤트 수집기로 오해하지 않기 |
| 진단 상관/묶음 | 고유 event ID 없음; raw 연결은 유일 후보만, group key는 session/project/profile 제외 | 다른 세션이 묶일 수 있고 raw/session은 빈 값일 수 있음 |
| 진단 성능 | synthetic P95 목표는 있으나 시작/강제 full layout의 지연 상한을 보장하지 않음 | 실제 장치·렌더러별 responsiveness 별도 측정 |
| 파일 로그 | 모든 sent/원본 JSON의 영구 archive가 아니며 자동 보존기간/rotation 정책 없음 | UI ring을 파일 재생으로 복구하는 기능 없음 |
| 전송 | loopback 고정 주소·인증 없음, 두 프로세스 HTTP 서비스 | 외부 IP/포트·원격수신 설정은 현행 기능 아님 |
| 외형 | 앱 theme 설정 Mica와 Window의 None/opaque 설정 공존 | 실제 backdrop 효과는 [추정]; 토큰/렌더 결과 기준 검증 |
| 실행 | 두 번째 instance는 종료만 함 | 기존 창 활성화/자동시작/설치프로그램은 별도 기능 |

### 13.3 Rust/Tauri 이식과 근거의 한계

- 문서의 source별 raw 목록은 **현재 catalog/설치기/테스트가 지원하는 목록**이다. 도구 공식 지원이 미래에도 동일하다는 보장은 없다. 특히 신규/희귀 hook은 샘플 테스트만으로 실제 발생을 확정할 수 없다. 이번 조사에서 외부 문서를 재검증한 것으로 표시하지 않는다.
- [추정] Tauri에서도 Windows 전용 저수준 hook/foreground/last-input/monitor API를 Rust에서 호출하고 프런트엔드에는 집계 snapshot을 보내는 구성이 대응된다. 이는 구현 제안이며 현 제품 계약이 아니다. 키보드 hook을 추가할 필요는 없다.
- Windows 설정 경로·cmd/PowerShell/Win32 임계값·폰트/Mica·NotifyIcon은 OS 전용이다. 다른 OS의 경로·hook 실행 명령·입력 권한·tray는 별도 결정 사항이다. macOS/Linux를 이미 지원하는 것으로 간주하지 않는다.
- 이번 산출물은 SPEC.md뿐이며 코드/사용자 config/hook을 변경하지 않았다. 이식 중 발견한 현행 결함을 수정하려면 호환성 변경으로 명시하고 해당 회귀 테스트를 함께 조정해야 한다.
