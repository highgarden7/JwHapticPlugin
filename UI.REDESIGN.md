# Fluent UI redesign

직접 추가한 패키지는 NuGet 최신 안정판 `WPF-UI 4.3.0` 하나입니다. 라이브러리 필수 전이 의존성은 `WPF-UI.Abstractions 4.3.0`입니다. 공식 자료:

- https://wpfui.lepo.co/documentation/themes
- https://github.com/lepoco/wpfui/blob/4.3.0/src/Wpf.Ui.Gallery/Views/Windows/MainWindow.xaml
- https://www.nuget.org/packages/WPF-UI/4.3.0

## 구조 / 변경 파일

- `App.xaml`: WPF-UI theme/control dictionary, 공통 토큰 연결.
- `UI/Resources/DesignTokens.xaml`: 색상, 강조색, 폰트, 카드·버튼·칩 모서리 및 공통 다크 컨트롤 스타일. Button 템플릿의 ContentPresenter는 RecognizesAccessKey=False이며 파형 식별자는 TextBlock으로 렌더링합니다.
- `UI/StatusWindow.xaml(.cs)`: Mica FluentWindow, 왼쪽 NavigationView, 캐시된 페이지 제공자. 창 닫기=숨김 유지. 코드비하인드는 화면 생성/탐색/수명주기 연결만 담당합니다.
- `UI/Pages/HomePage`, `RulesPage`, `WaveformsPage`, `EventLogPage`, `SettingsPage`: 각 페이지 XAML. 각 코드비하인드는 InitializeComponent 한 줄입니다.
- `UI/ViewModels`: 직접 구현한 INotifyPropertyChanged/명령과 다섯 페이지 ViewModel. ShellViewModel은 스냅샷을 전달합니다. EditorWorkspace와 ProfileViewModel/RuleViewModel은 페이지 간 공유하는 설정 초안을 관리합니다. 기존 RuleEditor는 대체했습니다.
- `App.xaml.cs`, `UI/TrayIcons.cs`: 연결/끊김/꺼짐 아이콘 3종. 기존 UI DispatcherTimer의 250ms(4Hz) 갱신을 유지합니다. 설정의 재연결 버튼은 기존 단일 HttpClient로 health 한 번을 확인하며 기존 자동 재연결 루프는 유지합니다.
- `Input/ForegroundMonitor.cs`: 요청된 버그 수정으로 자기 PID 창은 무시하고 직전 외부 앱/프로필을 유지합니다. 포그라운드 앱으로 프로필 생성도 이 외부 앱을 사용합니다.
- `tools/MapperUiSmoke`: 추가 패키지 없는 UI ViewModel 및 5페이지 XAML/layout 검사.

훅, 디스패처, 제스처·휠 상태 머신, 설정 스키마/직렬화, 플러그인 소스는 변경하지 않았습니다. 현재 사용자 설정 파일도 UI 리디자인으로 덮어쓰지 않습니다.

## 확인 체크리스트

- 홈: 다크/Mica, 전체 토글, 연결점·프로필·평균/최대·폐기, 지연 막대, sent 최근 6개, 빠른 테스트 및 전체 파형 이동.
- 규칙: 프로필 칩 선택, … 프로필 설정/이름변경/삭제/외부 앱 캡처, 클릭·휠·제스처 그룹, 한 카드씩 펼침, Ctrl/Shift/Alt, 간격, 활성 토글, ▶. 편집 전 저장 비활성 → 변경 시 활성 → 원래 값으로 복원 시 비활성. 페이지 이동 후 초안 유지. 저장/되돌리기 확인.
- 시퀀스: 파형·지연 추가, 선택 단계 위/아래 이동 및 삭제, 단계 칩/타임라인, ▶. 저장 전 실행 규칙이 바뀌지 않는지 확인.
- 웨이브폼: 4열 및 좁은 창 줄바꿈, 검색/빈 결과, 자동 그룹/기타, Title Case와 식별자, 모든 밑줄 유지, ▶.
- 이벤트 로그: 다섯 결과 필터 조합, 색 점, 지우기 후 새 이벤트만 표시. 홈/지연 통계는 지우지 않음.
- 설정: 임계값 숫자 및 검증 메시지, 전체화면 정지, 저장/되돌리기, 주소/재연결 확인.
- 트레이/포그라운드: 연결·끊김·꺼짐 아이콘, 닫기 후 트레이 유지와 더블클릭 복원, 편집 창을 활성화해도 직전 외부 앱/프로필 유지.

## 검증

```powershell
dotnet build JwHapticMapper.sln
dotnet run --project tools/MapperUiSmoke/MapperUiSmoke.csproj
dotnet run --project tools/MapperSmoke/MapperSmoke.csproj
dotnet run --project src/JwHapticMapper/JwHapticMapper.csproj
```

UI 검사 22개, 기존 동작 회귀 검사 25개 통과. 초기 Fluent 창과 홈/규칙 페이지는 실제 화면에서 확인했고 제목·드롭다운 스타일을 보완했습니다. 이후 화면 자동 조작은 사용자의 물리적 Escape 입력으로 중단하여 추가 조작하지 않았습니다. 최종 XAML은 코드 기반 5페이지 레이아웃 검사로 확인했습니다.
