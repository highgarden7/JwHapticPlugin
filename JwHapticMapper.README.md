# JwHapticMapper — Step 3 MVP

Windows / .NET 8 WPF 트레이 앱. 외부 NuGet 패키지를 사용하지 않습니다.

## 실행

```powershell
dotnet build JwHapticMapper.sln
dotnet run --project src/JwHapticMapper/JwHapticMapper.csproj
```

상태 창을 닫으면 트레이에 남습니다. 트레이 더블클릭 또는 `상태 창 열기`로 다시 열고, `종료`로 훅을 해제하며 끝냅니다. 두 번째 인스턴스는 종료됩니다.

## 구조와 동작

```text
JwHapticMapper.sln
src/
  Directory.Build.targets           기존 플러그인에서 mapper 하위 파일 제외
  JwHapticMapper/
    JwHapticMapper.csproj
    Directory.Build.props           독립 bin/obj
    App.xaml(.cs)                   수명주기, Mutex, NotifyIcon
    Input/                          enum, 전용 메시지 루프 스레드와 WH_MOUSE_LL
    Haptics/                        Channel 소비, HTTP, 지연 통계
    Config/                         JSON 설정, 파일 로그
    UI/                             WPF 읽기 전용 상태 창
tools/MapperSmoke/                  패키지 없는 디스패처 검증 프로그램
```

- 훅 전용 스레드는 injected 입력을 무시하고 값 형식 이벤트를 Channel에 TryWrite한 뒤 CallNextHookEx로 전달합니다. 콜백에서 HTTP나 파일 로그를 실행하지 않습니다. 휠 델타는 부호 있는 값으로 누적해 ±120마다 이벤트를 생성합니다.
- 디스패처는 스레드풀에서 비동기로 실행됩니다. 큐는 32개/DropOldest, 이벤트 나이는 150ms 제한, 이벤트 종류별 throttle을 적용합니다. 빠른 휠에서는 throttle로 일부 칸의 요청이 생략될 수 있습니다.
- 앱 전체에서 HttpClient 하나를 재사용하며 요청 타임아웃은 500ms입니다. 약 2초마다 health와 waveforms를 확인합니다. 연결 실패는 로그 후 disconnected로 표시하고 이후 probe로 복구합니다.
- 없는 waveform은 경고 로그 후 런타임 매핑을 비활성화합니다. 연결 복구 후 목록에 다시 나타나면 원래 enabled 설정에 따라 복원합니다. 런타임 검증 결과는 원본 JSON의 enabled를 덮어쓰지 않습니다.
- UI는 250ms마다 스냅샷을 표시합니다. 최근 이벤트 10개와 최근 HTTP 응답 100개의 평균/최대 지연을 유지합니다. 지연은 훅 이벤트 수신부터 HTTP 응답까지이며 물리적인 진동 시작 시각은 아닙니다. 응답 없는 실패/비활성/throttle/만료는 통계에서 제외합니다.
- 전체 토글은 config에 저장되며 껐다 켤 때 이전 입력을 재생하지 않습니다. 종료 시 훅 스레드에 WM_QUIT를 보내고 finally에서 UnhookWindowsHookEx를 수행한 후 디스패처를 취소합니다.

## 기본 설정

`%APPDATA%\JwHapticMapper\config.json`은 최초 실행에 생성됩니다. 전체 enabled=true, 모든 매핑의 waveform=subtle_collision, minIntervalMs=30입니다. LeftDown, RightDown, WheelUp, WheelDown만 enabled=true이고 나머지 다섯 이벤트는 false입니다. 완전한 JSON 예시는 `src/JwHapticMapper/config.default.json`에 있습니다. 설정 파일의 수동 변경은 앱 종료 후 수행하고 다시 실행하세요.

로그: `%APPDATA%\JwHapticMapper\logs\yyyy-MM-dd.log`.

## 확인 순서

1. 플러그인을 켜고 앱 실행 → connected 및 기본 매핑 확인.
2. 왼쪽/오른쪽 클릭, 휠 위/아래 한 칸씩 → 진동 체감, sent와 지연 값 확인. 빠른 휠에서는 throttled 확인.
3. 전체 햅틱 끄기 → 진동이 멈추는지 확인. 다시 켠 뒤 새 입력에만 진동하는지 확인.
4. 상태 창 닫기 → 다른 앱에서도 진동 유지. 트레이 더블클릭으로 복원.
5. 플러그인 끄기 → disconnected와 입력 정상 동작 확인. 다시 켜고 약 2초 뒤 connected 및 진동 복구 확인.
6. 앱을 한 번 더 실행 → 인스턴스 하나만 유지. 트레이 종료 후 진동이 멈추는지 확인.

자동 디스패처 검증:

```powershell
dotnet run --project tools/MapperSmoke/MapperSmoke.csproj
```

가짜 HTTP 핸들러로 없는 waveform, 만료 이벤트, throttle, 전체 off, 통신 실패, health 재연결, 404 및 취소를 검증합니다. 실제 플러그인을 중단하지 않습니다. 자동화로 주입한 마우스 입력은 의도적으로 무시하므로 물리 클릭·휠 체감은 직접 확인해야 합니다.
