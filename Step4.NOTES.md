# Step 4

매핑 표에 waveform 선택, 활성, 간격, 행별 테스트를 추가했습니다. 저장은 검증 후 원자적으로 파일을 교체하고 즉시 적용합니다. 되돌리기는 현재 적용된 설정을 복원합니다. 외부 파일 변경은 FileSystemWatcher에서 300ms debounce 후 재로드하며 잘못된 설정은 로그 후 기존 설정을 유지합니다.

최근 200개 이벤트 중 필터에 맞는 마지막 10개를 표시합니다. 결과는 sent/throttled/dropped/disabled/error이고 기본 필터는 sent입니다. 큐 폐기는 별도 bounded Channel로 전달하므로 훅에서 UI/로그 잠금을 잡지 않습니다.

새 기본값만 LeftUp 활성, RightDown damp_collision으로 변경했습니다. Logi 공식 waveform 문서에서 low-intensity인 subtle_collision보다 약하다고 명시된 waveform은 없어 LeftUp도 subtle_collision을 사용합니다. 기존 파일은 보존합니다.

변경: Config/AppConfig.cs, Config/ConfigWatcher.cs, Haptics/HapticDispatcher.cs, UI/StatusWindow.*, App.xaml.cs, config.default.json.

검증: dotnet build JwHapticMapper.sln (경고/오류 0), MapperSmoke 통신/스로틀/만료/복구 검사.

직접 테스트: 매핑 수정→저장→즉시 적용, 수정→되돌리기, 음수/문자 간격 거부, 행 ▶ 및 전체 미리느끼기, sent 필터 해제 후 결과 색상, 외부 config 수정/잘못된 JSON 입력 후 기존 설정 유지.
