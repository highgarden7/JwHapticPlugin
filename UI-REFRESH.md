# UI 레이아웃·비주얼 2차 정리

마우스 입력, 디스패처, 에이전트 분류·수신·설치, 설정 스키마 및 플러그인 요청 코드는 변경하지 않았다. 홈의 ‘전체 로그 보기’는 기존 이벤트 로그 페이지로 이동하는 UI 명령만 추가했다.

## 변경 파일

- `UI/Pages/{Home,Rules,Waveforms,EventLog,Integrations,Settings}Page.xaml`: 페이지별 스크롤·레이아웃·행·타이포.
- `UI/Resources/DesignTokens.xaml`: 공통 폰트·크기·색·그룹·입력·버튼 스타일.
- `UI/AdaptiveGrid.cs`: 동일 폭 반응형 패널, 그룹 모서리 변환기, 버전 표시. 화면 배치만 담당한다.
- `UI/StatusWindow.xaml(.cs)`, `UI/HookPreviewWindow.xaml`, `UI/ViewModels/{Home,Shell}ViewModel.cs`: 최소 창 크기, 버전 footer, 내비 스타일 및 기존 로그 페이지 연결.
- `UI/Fonts/`, `JwHapticMapper.csproj`: Pretendard 4종, Cascadia Mono Regular, 라이선스 포함. 추가 NuGet 패키지는 없다.
- `tools/MapperUiSmoke/{Program,LayoutChecks}.cs`: 사용자 앱·훅을 실행하지 않는 렌더링 검증용 Application, 폭별 레이아웃/스크롤/글꼴 검사.

## 공통 리소스

| 리소스 | 적용 |
|---|---|
| `AppFont`, `MonoFont` | 내장 Pretendard / Cascadia Mono Regular |
| `PageBase` | 본문 14, Display/ClearType, pixel rounding; 페이지가 스크롤 소유 |
| `PageScroll`, `PageContent` | 수직 Auto, 좌우 32, 본문 최대 1200, 가운데 정렬 |
| `PageTitle`, `PageDescription` | 28 SemiBold / 14 Regular 보조색 |
| `SectionTitle`, `RuleSectionTitle` | 15 SemiBold, 규칙 섹션은 회색 |
| `RowTitle`, `Secondary` | 14 Medium / 12 Regular 보조색 |
| `Card`, `GroupRow`, `RuleExpander` | 중립 카드 / WPF-UI CardControl 행 / CardExpander 행 |
| `Chip`, `ChipText` | #2A2A30 / #D6D6DC, 모노 12 Normal, 테두리 없음 |
| `GhostButton`, `RoundPlay` | 36px 아이콘 전용 고스트 재생, hover 강조색 |
| `LinkButton` | 클릭 가능한 링크만 hover 강조색, 기본은 보조색 |
| `AccentButton` | 저장 버튼, 비활성 대비 유지 |
| `NumberInput`, `UnitLabel`, `RangeText` | 숫자 140×38, 단위와 범위 설명 |
| `NavigationViewItem` 스타일 | 채워진 선택 배경 + 왼쪽 강조 막대 |

강조색은 토글·주요 버튼·선택 표시·포커스와 재생 버튼 hover에만 사용한다. 그래프·칩·일반 정보는 중립색으로 바꿨다. 모든 텍스트 크기는 12/14/15/28이며 아이콘 크기는 별도다. Pretendard 및 Cascadia Mono의 [출처·라이선스](src/JwHapticMapper/UI/Fonts/README.md)를 포함한다.

## 창 폭별 확인

WPF 실제 페이지 컨트롤과 별도 테스트 창의 NavigationView에서 렌더링했다. 사용자 앱·사용자 설정은 수정하지 않는다.

| 창 폭 | 홈 상태 카드 | 웨이브폼 | 확인 |
|---|---:|---:|---|
| 1600 | 3열 | 4열 | 본문 최대 1200, 가운데 정렬, 마지막 행도 동일 폭 |
| 1100 | 3열 | 4열 | Frame 경계를 넘어 실제 창 폭으로 분기, 컨트롤 수평 넘침 없음 |
| 900 | 2열 | 2열 | 900×640 최소 창, 홈 하단 1열, 각 페이지 스크롤로 끝까지 접근 |

760 미만은 패널이 1열을 사용한다. 현재 창의 MinWidth는 900이다. 이벤트 로그는 자연 높이 표로 두고 페이지 스크롤을 사용하며, 열이 많을 때 표 내부의 가로 스크롤은 유지한다. 긴 이름은 줄바꿈/말줄임과 tooltip으로 처리한다. 규칙 펼침과 설정 하단도 별도로 렌더링했다.

```powershell
dotnet build JwHapticMapper.sln -c Release
dotnet test JwHapticMapper.sln -c Release
dotnet run --project tools/MapperUiSmoke -c Release
dotnet run --project tools/MapperUiSmoke -c Release -- --layout
```

Release 빌드 경고/오류 0, UI smoke 35개, 폭별 레이아웃 검사, 마우스 smoke 25개, 분류·설정·디스패처 xUnit 50개를 통과했다. 전체 `dotnet test` 중 네 전송 테스트는 실행 중인 사용자 앱과 47801 포트가 충돌해 실패했다. 해당 전송 테스트까지 실행하려면 먼저 트레이 앱을 종료해야 한다. 이번 UI 변경에서 수신 서버·전송 명령은 수정하지 않았다.

스크린샷은 `artifacts/UIRefreshLayout/`에 생성된다. `native-1600-*`, `native-1100-*`, `native-900-*`는 실제 NavigationView 렌더링이며, 페이지별 캡처에는 스크롤 하단·펼친 규칙도 포함한다. 실행 중인 기존 Debug 앱의 파일 잠금을 피해 Release 출력으로 빌드·검증했다.
