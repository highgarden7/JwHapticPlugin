# 진단 이벤트 로그

설정 맨 아래 **진단 → 이벤트 로그 열기**에서 연다. 사이드바 항목은 제거했다. 뒤로가기는 이전 페이지로 돌아간다. 연동의 Claude/Codex **최근 수신**은 해당 출처의 최근 5개 표시 행이며 누르면 출처 필터가 적용된 진단으로 이동한다.

## 변경 파일

- `UI/ViewModels/DiagnosticsBuffer.cs`: 표시 전용 500개 링 버퍼, 연속 1초 중복 그룹, 세션/원본 표시용 읽기 전용 수신 관찰. 원본 캐시는 최대 500개/4M 문자로 제한한다.
- `UI/ViewModels/EventLogViewModel.cs`: 250ms 배치·숨김 중 알림 중단·일시정지·새 이벤트 수·출처/결과/검색 필터·상세·원본 복사·로그 폴더 열기. 필터는 `%APPDATA%\JwHapticMapper\diagnostics-ui.json`에 보존한다. 햅틱 설정 스키마는 변경하지 않는다.
- `UI/Pages/EventLogPage.xaml(.cs)`: 별도 고정 뷰포트, 가상화 DataGrid, 6열/40px 행, 선택 시 오른쪽 320px 상세/좁으면 아래 배치. 바깥 공통 ScrollViewer는 없다.
- `UI/Pages/SettingsPage.xaml`, `IntegrationsPage.xaml`, 관련 ViewModel: 진단 진입점과 출처별 최근 수신.
- `UI/StatusWindow.xaml(.cs)`, `ShellViewModel.cs`: 사이드바 제거·내비게이션/뒤로가기·창이 숨겨져도 표시 버퍼 수집.
- `App.xaml.cs`: 기존 pipeline 처리 후 진단 표시용 원본 observer만 호출한다. observer 실패는 별도로 처리하며 분류/재생 결과를 바꾸지 않는다.
- `tools/MapperUiSmoke/DiagnosticsChecks.cs`, `LayoutChecks.cs`, `Program.cs`: 버퍼/배치/숨김/정지/복원/가상화/폭별 화면/성능 검사.

마우스 훅, 분류기, pipeline, 디스패처, 설정 모델, 파일 로그 수집 코드는 변경하지 않았다. **지우기**는 표시 버퍼만 비우고 기존 파일 로그에는 접근하지 않는다. 기본 필터는 Claude/Codex 모든 결과 + 마우스 문제(error/dropped/ducked/throttled)다. **마우스 문제만**을 해제하면 선택한 결과 종류의 마우스 정상/비활성도 확인할 수 있다.

## 가상화와 응답성 확인

```powershell
dotnet build JwHapticMapper.sln -c Release
dotnet test JwHapticMapper.sln -c Release
dotnet run --project tools/MapperUiSmoke
dotnet run --project tools/MapperUiSmoke -- --layout
```

표의 `EnableRowVirtualization/EnableColumnVirtualization/VirtualizingPanel.IsVirtualizing=True`, `VirtualizationMode=Recycling`, `ScrollUnit=Pixel`, `RowHeight=40`을 확인한다. smoke에서는 실제 WPF 창에 500개 서로 다른 행을 넣고 스크롤한 뒤 생성된 DataGridRow 수가 100개 미만인지 검사한다. 이번 검사에서는 **14/500개**만 생성됐다.

합성 휠 결과 15,360개를 128개씩 120번 배치 반영하며 목록을 스크롤했다. 250ms당 128개(512개/초) 기준이고 같은 방향·패턴·결과는 `×N`으로 합쳐진다. 마지막 검사에서 렌더+스크롤 P95는 **44.5ms**, 최대 **576.7ms**였다. 최대값은 초기 500개 개별 행에서 그룹 행으로 전환하는 구간을 포함한다. 실제 손으로 돌린 마우스의 지연 측정이 아닌 표시 계층의 합성 부하 검사다. 매우 큰 초기 목록 재구성에서는 순간 지연이 남을 수 있다.

1600/1100/900px, 설정 진입→뒤로가기, 연동→출처 필터, 오른쪽/아래 상세, 숨김/일시정지 중 컬렉션 고정, 필터 재실행 복원을 검사했다. 기존 기능 테스트 79개도 통과했다. 화면/스트레스 출력은 `artifacts/diagnostics-ui.txt`, `artifacts/diagnostics-layout.txt`, `artifacts/UIRefreshLayout/`에 생성된다.

## 표시 데이터의 정확도와 제한

기존 결과 모델에는 결과 발생 시각, session_id, 원본 JSON, 고유 상관 ID, 세부 폐기 사유가 없다. 수집 로직을 그대로 유지하기 위해 이를 새로 꾸며서 기록하지 않는다.

- 시각은 기본적으로 **표시 계층의 250ms 수집 시각**이다. 원본 후보가 유일하면 해당 hook의 수신 시각을 사용하며, 상세의 **시각 기준**에서 구분한다.
- source/hook/tool/분류/프로젝트가 최근 10초 안에 유일하게 일치하는 수신을 원본 후보로 연결한다. **상관 ID 없는 추정 연결**임을 상세에 표시한다. 후보가 여러 개면 session/JSON을 ‘확인 불가’로 표시하고 복사를 비활성화한다. 수신 전 과거 이벤트·반복 알림·캐시에서 제거된 원본도 일부 상세를 제공하지 못할 수 있다.
- 세부 원인이 없는 dropped/throttled/disabled는 가능한 원인 범위와 ‘원본 결과에 세부 구분 없음’을 표시한다. 파일 로그를 함께 확인한다.
- 원본 JSON 화면은 처음 32,000자까지만 표시한다. **복사**는 캐시에 남아 있는 원본 전체를 복사한다.
- 표시 버퍼는 기존 디스패처의 최근 200개 snapshot을 관찰해 500개까지 누적한다. 한 번의 관찰 사이에 200개보다 많은 결과가 사라지는 극단적인 부하에서는 모든 이벤트를 복원할 수 없다. 파일 로그 수집 정책은 변경하지 않는다.

실제 데스크톱 제어기의 상태 조회는 `foreground window did not report a process id` 오류로 완료하지 못했다. 페이지 이동/상세/스크롤 검증은 별도 WPF 렌더 하네스에서 수행하며, 실제 앱 재시작은 프로세스 경로·수신 서버 health·시작 로그로 확인한다.
