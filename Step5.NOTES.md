# Step 5

변경: App.xaml.cs, Config/AppConfig.cs 및 ConfigWatcher.cs, Input/MouseEvent.cs/MouseHook.cs/GestureMachine.cs/ForegroundMonitor.cs, Haptics/HapticDispatcher.cs, UI/StatusWindow.xaml(.cs)/RuleEditor.cs, 기본/예시 JSON, tools/MapperSmoke, README.

전체 v2 스키마 예시: `src/JwHapticMapper/config.v2.example.json`. 새 기본 파일: `config.default.json`. 기존 사용자 v1은 config.v1.bak 백업 후 값 그대로 Default 규칙으로 옮깁니다.

구조: 전용 훅 스레드 → bounded 원시 입력 Channel → 디스패처 상태 머신 → 규칙별 취소 가능한 비동기 실행. 별도 health 루프, WinEvent 변경 플래그 및 포그라운드 검사 worker, WPF UI 스냅샷. 수식키는 정확히 일치하며 프로필 규칙이 Default의 같은 키를 덮어씁니다. 프로필/창/설정/전체화면/토글 전환은 남은 액션을 취소합니다.

검증: 경고/오류 없는 앱 빌드, MapperSmoke의 제스처/휠/마이그레이션/프로필 상속/수식키/통신 복구/시퀀스 비차단·재시작/전체화면 취소/404/정상 종료 검사. 실제 앱 실행, v1 백업과 변환, 행 ▶의 Preview sent 응답, 외부 JSON 오류 시 기존 설정 유지 및 정상 복원 후 재로드를 확인했습니다.

전체 직접 테스트 체크리스트는 JwHapticMapper.README.md에 있습니다. 물리적 진동 체감과 실제 OS 앱/전체화면 전환 검증은 수동 확인 항목입니다.
