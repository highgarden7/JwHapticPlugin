# C# SPEC 테스트 대응표

기준 문서는 SPEC 12장이며 비교 기준 Rust 커밋은 `634e087`이다. theory 입력은 C# 행 기준으로 세고, 여러 기대값이 있는 행은 보강 검사를 함께 연결한다. 기존 Rust 테스트 30개 중 대응하는 검사를 재사용했다. [SPEC.md](SPEC.md)

## 대응 현황

| 범위 | C# 행 수 | 기존 대응 | 이번 추가·보강 | 대응 구현 없음 | 플랫폼 적용 제외 |
|---|---:|---:|---:|---:|---:|
| C/M/I/D/A/R/T 실행 케이스 | 92 | 29 | 63 | 0 | 0 |
| S 입력·실행기 smoke | 25 | 6 | 19 | 0 | 0 |
| U/G/L UI·진단·레이아웃 | 43 | 0 | 43 | 0 | 0 |
| B 배포 회귀 | 12 | 0 | 0 | 6 | 6 |
| 전체 | 172 | 35 | 125 | 6 | 6 |

번호가 있는 핵심 117개는 기존 35개와 신규·보강 82개로 대응했다. U/G/L/B 번호는 SPEC에 번호가 없는 표의 행 순서다. UI 42행은 Rust 테스트에서 DOM 러너를 호출하고, G02는 Rust 수집 버퍼를 직접 검사한다. 케이스 수와 Rust `#[test]` 함수 수는 집계 단위가 다르다.

## 시간·실행 환경

- 순수 상태 머신은 밀리초 인자를 주입한다. 신규 디스패처 검사는 일시 정지한 Tokio 시계와 `advance`를 사용하며, 단위 테스트용 OS 어댑터에 전경 프로세스·전체화면·입력 유휴 시간을 주입한다.
- `cfg(test)` 안에서 pipeline task를 테스트 Tokio runtime에 연결하고 수신 포트를 임시 loopback 포트로 배정한다. 임시 디렉터리에 설정·hook 전달기를 만들고 실제 로컬 TCP 요청으로 검증한다.
- UI는 Playwright clock으로 250ms 배치를 진행하고 DOM·계산된 CSS·폰트 로드를 검사한다. `playwright-core` 1.65.0은 테스트용 devDependency다. Node, `jwhaptic/app`의 `npm ci`, Windows Edge 또는 macOS Chrome이 필요하다. 다른 Chromium 경로는 `JWHAPTIC_TEST_BROWSER`로 지정한다.
- 전송 subprocess의 8초 안전 제한과 IO 진행 확인용 5초 제한, 렌더링 P95 측정은 실제 경과 시간을 사용한다. 기능의 스로틀·덕킹·반복·리마인드 시간은 주입 시계로 검사한다.
- T02–T04는 Windows 전용이다. macOS에서는 `cfg(windows)`에 따라 실행 대상에서 제외된다. 이번 실행 환경은 Windows다.

## 핵심 케이스 117개

작업 전 열의 `없음`은 새 테스트를 추가한 항목이다. `부분`은 기존 복합 검사의 빠진 기대값을 보강한 항목이며 신규·보강 수에 포함했다.

### 분류기

| C# 케이스·입력 | 작업 전 | 현재 Rust 테스트 파일::함수 | 결과 |
|---|---|---|---|
| C01 Claude Stop, `Done.` | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::documented_events_and_cancel_signals](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C02 Claude Stop, `Continue?` | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::documented_events_and_cancel_signals](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C03 Claude Notification, permission_prompt | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::c03_permission_notification](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C04 Claude Notification, idle_prompt | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::c04_idle_notification](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C05 Claude Notification, auth_success | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::c05_other_notification](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C06 Claude PreToolUse, AskUserQuestion | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::documented_events_and_cancel_signals](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C07 Claude PreToolUse, Bash | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::c07_other_pretool](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C08 Claude SubagentStop | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::documented_events_and_cancel_signals](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C09 Codex PermissionRequest, Bash | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::documented_events_and_cancel_signals](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C10 Codex Stop, `Finished` | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::c10_codex_finished](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C11 Codex PreToolUse, functions__request_user_input_async | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::documented_events_and_cancel_signals](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C12 Codex UserPromptSubmit, `Question?` | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::documented_events_and_cancel_signals](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C13 Codex Notification, permission_prompt | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::c13_codex_notification](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C14 `Question?\n\n` | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::last_non_code_line_heuristic](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C15 `진행할까요` | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::last_non_code_line_heuristic](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C16 `맞는 것인가요` | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::last_non_code_line_heuristic](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C17 `확인해 주세요` | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::last_non_code_line_heuristic](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C18 `Continue？` | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::last_non_code_line_heuristic](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C19 `Question?\nFinished.` | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::last_non_code_line_heuristic](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C20 `Done` 다음 csharp fence 안에 `Question?` | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::last_non_code_line_heuristic](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C21 `Question?` 다음 fence 안에 `ignored` | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::last_non_code_line_heuristic](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C22 `Done` 다음 `~~~` fence 안에 `Question?` | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::last_non_code_line_heuristic](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C23 `Done\n    Question?` | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::last_non_code_line_heuristic](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C24 닫히지 않은 fence 안의 `Question?`만 | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::last_non_code_line_heuristic](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C25 빈 문자열 | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::last_non_code_line_heuristic](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C26 auto, tool 미관측 | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::detection_modes_and_transcript_fallback](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C27 auto, tool 관측됨 | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::detection_modes_and_transcript_fallback](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C28 tool, 미관측 | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::detection_modes_and_transcript_fallback](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C29 heuristic, 관측됨 | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::detection_modes_and_transcript_fallback](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C30 off, 미관측 | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::detection_modes_and_transcript_fallback](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C31 request_user_input | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::documented_events_and_cancel_signals](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C32 request_user_input_async | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::c32_c33_question_tool_names](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C33 mcp__x__request_user_input | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::c32_c33_question_tool_names](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C34 functions__request_user_input_async | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::documented_events_and_cancel_signals](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C35 not_request_user_input | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::documented_events_and_cancel_signals](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C36 request_user_input_extra | 기존 | [jwhaptic/crates/core/src/agents.rs::tests::documented_events_and_cancel_signals](../jwhaptic/crates/core/src/agents.rs) | 통과 |
| C37 `MalformedPayloadThrowsPurely`: `{`, `[]` | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::c37_malformed_payloads_are_pure_errors](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C38 `TranscriptIsFallbackOnlyForClaude`: 빈 Claude Stop+fallback `Continue?`; 빈 Codex; 명시 Claude `Done.`; JSONL의 bad/user/non-text 블록 | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::c38_transcript_fallback_preserves_explicit_text_and_ignores_non_text](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C39 `SessionAttentionSuppression`: Claude Question 후 Done +1400ms | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::c39_claude_1400](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C40 같은 Claude 입력 +1600ms | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::c40_claude_1600](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C41 같은 Codex 입력 +2900ms | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::c41_codex_2900](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C42 같은 Codex 입력 +3100ms | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::c42_codex_3100](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| C43 `ApprovalUsesOnePointFiveSecondsAndDoesNotEraseCodexQuestion`: Q t0→Approval t1s→Done t2.8/3.1; 별도 Approval→Done1.4/1.6 | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::c43_approval_window_does_not_erase_codex_question](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |

### 매핑

| C# 케이스·입력 | 작업 전 | 현재 Rust 테스트 파일::함수 | 결과 |
|---|---|---|---|
| M01 `ModeAndSourceResolution`: Claude inherit | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::m01_inherit_source_isolation](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| M02 같은 custom knock | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::m02_custom_source_isolation](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| M03 같은 off | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::m03_off_source_isolation](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| M04 `ConditionsWinInOrderEvenOverInheritedNullButOffWinsEverything`: common stop null; STAYG/stayg-pms 두 조건, 순서 변경, no-match, off | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::m04_condition_order_null_fallback_and_off](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| M05 `UnsupportedAndUnsafeEventsNeverResolve`: Codex idle/normalized subagentStop, Claude FileChanged/WorktreeCreate에 action/조건 | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::m05_unsupported_and_unsafe_events_never_resolve_even_conditions](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| M06 `RawIsOptInAndCodexSubagentStopUsesRawPath`: Codex raw.SubagentStop 기본→custom completed | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::m06_raw_subagent_stop_is_opt_in](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| M07 `NewCustomPatternRetainsMigratedCommonTimingUntilAStoredSourceOverrideExists`: common81ms/suppress true 후 source custom; source metadata99/false 추가 | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::m07_custom_retains_common_timing_until_explicit_override](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| M08 `ValidationAndSerializationKeepCommonNullAndRejectInvalidCustomOrConditions`: common null/custom no-action/공백 조건/정상 stayg/common raw | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::m08_validation_and_null_serialization](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| M09 `V3MigrationPreservesMouseRulesOverridesIntervalsForegroundAndBackup`: wheel8·common completed71/true·Claude knock99/false·Codex question off·legacy custom.exe/17s | 부분 | [jwhaptic/app/src-tauri/src/config_store_parity.rs::m09_v3_migration_preserves_mouse_source_metadata_and_backups](../jwhaptic/app/src-tauri/src/config_store_parity.rs) | 통과 |
| M10 `InstallerRegistersOnlyEnabledSafeRawAndKeepsNormalizedHooks`: Claude SessionStart custom/PreCompact off/WorktreeCreate | 없음 | [jwhaptic/crates/agent/tests/spec_installer.rs::m10_claude_installs_only_safe_enabled_raw](../jwhaptic/crates/agent/tests/spec_installer.rs) | 통과 |
| M11 같은 Codex 입력 | 없음 | [jwhaptic/crates/agent/tests/spec_installer.rs::m11_codex_installs_only_safe_enabled_raw](../jwhaptic/crates/agent/tests/spec_installer.rs) | 통과 |
| M12 `AllSupportedSamplesClassifyToTheirCatalogKey`: Claude 지원 catalog 전 항목 sample | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::m12_claude_supported_catalog](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| M13 같은 Codex 지원 catalog | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::m13_codex_supported_catalog](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| M14 `MessageDisplayObserverRegistersWithoutDecisionOrReplacementOutput`: MessageDisplay 설치 | 없음 | [jwhaptic/crates/agent/tests/spec_installer.rs::m14_message_display_is_observer_only](../jwhaptic/crates/agent/tests/spec_installer.rs) | 통과 |
| M15 `SyntheticCodexQuestionDoesNotConfirmRealToolDetection`: synthetic question tool | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::m15_d04_synthetic_question_does_not_observe_but_real_tool_persists](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| M16 `DedupeWindowsAreConfigurableAndCanBeDisabled`: attention10ms/question50ms, Done40/60; Enabled false; 두 창0 | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::m16_configurable_dedupe_and_disable_clears_history](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |

### 마이그레이션·설치

| C# 케이스·입력 | 작업 전 | 현재 Rust 테스트 파일::함수 | 결과 |
|---|---|---|---|
| I01 `V2MigrationBacksUpAndPreservesMouseValues`: enabled false/wheel9/min47/seqMax50의 v2 | 없음 | [jwhaptic/app/src-tauri/src/config_store_parity.rs::i01_v2_migration_preserves_values_and_is_idempotent](../jwhaptic/app/src-tauri/src/config_store_parity.rs) | 통과 |
| I02 `InstallAndRemoveOnlyOwnedHandlers`: Claude, foreign custom keep42와 우연히 JwHapticMapper 포함 command | 부분 | [jwhaptic/crates/agent/tests/spec_installer.rs::i02_claude_install_remove_preserves_foreign_and_backup](../jwhaptic/crates/agent/tests/spec_installer.rs) | 통과 |
| I03 같은 Codex | 부분 | [jwhaptic/crates/agent/tests/spec_installer.rs::i03_codex_install_remove_preserves_foreign_and_matchers](../jwhaptic/crates/agent/tests/spec_installer.rs) | 통과 |
| I04 `PreviewConflictAndInvalidJsonNeverOverwrite`: preview 후 외부 수정; 대상 `{` | 부분 | [jwhaptic/crates/agent/tests/spec_installer.rs::i04_conflict_and_invalid_json_never_write_script_or_settings](../jwhaptic/crates/agent/tests/spec_installer.rs) | 통과 |

### HTTP·pipeline

| C# 케이스·입력 | 작업 전 | 현재 Rust 테스트 파일::함수 | 결과 |
|---|---|---|---|
| D01 `HttpSamplesClassifyResolveConditionsAndUseExistingSequenceEngine`: Claude stayg question, Codex stop custom, Claude raw.SessionStart, 이후 global off | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::d01_http_classification_conditions_sequences_raw_and_off](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| D02 `AgentsUseDefaultAcrossFullscreenAndProfileSwitches`: Code 전체화면에서 Question 시퀀스, 중간 브라우저로 전환 | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::d02_agents_finish_across_fullscreen_and_profile_switch](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| D03 `SourceSpecificRulesAndActiveInputFilter`: Code 입력1초/15초, Codex stop off, Claude Done | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::d03_source_mapping_and_active_foreground_filter](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| D04 `AutoToolObservationPersistsButStopTestDoesNotConfirmIt`: Stop 후 진짜 Codex 질문 tool 수신·상태 재생성 | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::m15_d04_synthetic_question_does_not_observe_but_real_tool_persists](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |

### 덕킹·반복

| C# 케이스·입력 | 작업 전 | 현재 Rust 테스트 파일::함수 | 결과 |
|---|---|---|---|
| A01 `GapPlaybackTailAndThreeWaitingAlertsDropOldest`: pre150/duration250/tail600; 실행1+대기4 | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::a01_priority_order](../jwhaptic/crates/core/tests/spec_parity.rs)<br>[jwhaptic/crates/core/src/scheduling.rs::tests::high_gap_three_waiting_drop_oldest_duration_and_tail](../jwhaptic/crates/core/src/scheduling.rs) | 통과 |
| A02 `NewHighDuringTailExtendsPauseAndDisabledDuckingHasNoGaps`: 첫150→400, tail 중900에 새 High; duck off | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::a02_waveform_and_sequence_duration](../jwhaptic/crates/core/tests/spec_parity.rs)<br>[jwhaptic/crates/core/src/scheduling.rs::tests::new_high_during_tail_extends_and_disabled_has_no_gap](../jwhaptic/crates/core/src/scheduling.rs) | 통과 |
| A03 `RepeatStopsOnlyOnSameSourceSessionOrFreshTargetInputOrOff`:1초/max3; 다른 source/session hook, 같은 hook, Code 진입 전/후 입력, off | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::a03_repeat_identity_foreground_input_and_off](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| A04 `RepeatLimitsCountAndCancelsQueuedRepeatBeforePlayback`: interval1/max2;999/1000/2000/3000; 대기 repeat 취소 | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::a04_repeat_limit_outstanding_prune_and_queued_cancellation](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| A05 `V4MigrationBacksUpAndPreservesMappingsAndMouseRules`: v4에 duck/repeat 없음, custom knock | 없음 | [jwhaptic/app/src-tauri/src/config_store_parity.rs::a05_v4_migration_preserves_mapping_and_adds_duck_repeat_defaults](../jwhaptic/app/src-tauri/src/config_store_parity.rs) | 통과 |
| A06 `InFlightMouseSequenceNeverResumesAfterHighArrives`: Low subtle→120ms→damp, 지연 중 High ringing 후 duck 끝 | 기존 | [jwhaptic/app/src-tauri/src/runtime.rs::tests::interrupted_low_sequence_never_resumes_after_short_duck](../jwhaptic/app/src-tauri/src/runtime.rs) | 통과 |
| A07 `DispatcherDucksQueuedAndNewMouseThenResumesAfterTail`: 시작 전 Low+High, 정지 중 Right,pre150 | 부분 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::a07_queued_and_new_mouse_duck_until_tail_boundary](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| A08 `UnknownNextHookCancelsRepeatsThroughPipelineWithoutChangingClassification`: approval 반복 후 같은 세션 Unknown hook | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::a08_unknown_hook_cancels_repeat_through_real_http_pipeline](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |

### 리마인드

| C# 케이스·입력 | 작업 전 | 현재 Rust 테스트 파일::함수 | 결과 |
|---|---|---|---|
| R01 `MouseIdleBoundaryDisplacementJitterAndClicks`: idle20;19999/20000;1px 왕복100번;8+7px;클릭;monitor off 10000 Observe | 부분 | [jwhaptic/crates/core/tests/mouse_activity_allocations.rs::r01_idle_boundary_jitter_click_and_zero_allocations](../jwhaptic/crates/core/tests/mouse_activity_allocations.rs) | 통과 |
| R02 `ReactionAcknowledgesButLaterActivationWaitsConfiguredDelay`: pending0→활성1999; 새 pending3000→활성5001 | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::r02_reaction_and_later_activation_delay](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| R03 `CancelSignalsAreSilentAndClearOnlyMatchingAttention`: Claude PostToolUse | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::r03_claude_post_tool_cancel](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| R04 같은 Claude UserPromptSubmit | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::r04_claude_prompt_cancel](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| R05 같은 Codex PostToolUse | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::r05_codex_post_tool_cancel](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| R06 같은 Codex UserPromptSubmit | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::r06_codex_prompt_cancel](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| R07 `SessionProgressSupersedesAndLateRegistrationCannotReviveHandledAlert`: 옛 approval→새 approval→Stop; 처리 신호 뒤 늦은 옛 알림 등록 | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::r07_superseded_stop_and_late_registration](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| R08 `ExpiryOffPriorityAndCountTicks`: stop/idle/question/approval, attention1분/other2분,20개 대기 | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::r08_priority_expiry_off_and_count_ticks](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| R09 `RepeatsDeferWithoutConsumingCountAndCancelOnReplacement`:5000까지 defer 후 해제·Observe | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::r09_deferred_repeat_does_not_consume_count](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| R10 `ActivationDuringQueuedBatchIsRetainedOnlyForAlertsAlreadyCreated`: delay/reaction0, batch1 대기 중 새 pending+activation | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::r10_queued_batches_keep_new_activation_and_ignore_old_completion](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| R11 `V5BackupPreservesMouseAndRemovesNowReservedRawMappings`: v5 raw.PostToolUse custom | 없음 | [jwhaptic/app/src-tauri/src/config_store_parity.rs::r11_v5_migration_removes_reserved_raw_and_keeps_mouse_backup](../jwhaptic/app/src-tauri/src/config_store_parity.rs) | 통과 |
| R12 `IdleStillPlaysImmediatelyDefersRepeatsThenRemindsOnceOnMouseActivation`:idle1/reaction200/gap0/tail0/assumed1/min0 | 부분 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::r12_active_and_idle_play_immediately_then_one_mouse_reminder](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| R13 `ControlSignalCannotSoundOrReviveQueuedPending`:30000 Approval 대기,30001 PostToolUse 뒤 Run | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::r13_control_before_dispatch_is_silent_and_prevents_pending_revival](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |

### 전송

| C# 케이스·입력 | 작업 전 | 현재 Rust 테스트 파일::함수 | 결과 |
|---|---|---|---|
| T01 `AcknowledgesBeforeConsumptionAndEnforcesSize`: 소비 block, malformed 첫/둘째 POST, health; length/chunked 1MiB+1; 다른 source | 없음 | [jwhaptic/crates/agent/tests/spec_transport.rs::t01_acknowledges_before_consumer_and_recovers_from_malformed_json](../jwhaptic/crates/agent/tests/spec_transport.rs) | 통과 |
| T02 `WindowsForwarderPreservesBytesAndIsSilent`: Claude PowerShell, 한글/따옴표/&/$/backtick/개행 UTF-8 stdin | 없음 | [jwhaptic/crates/agent/tests/spec_transport.rs::windows::t02_claude_powershell_bytes_silence_and_offline](../jwhaptic/crates/agent/tests/spec_transport.rs) | 통과 |
| T03 같은 Codex PowerShell | 없음 | [jwhaptic/crates/agent/tests/spec_transport.rs::windows::t03_codex_powershell_bytes_silence_and_offline](../jwhaptic/crates/agent/tests/spec_transport.rs) | 통과 |
| T04 같은 Codex cmd | 없음 | [jwhaptic/crates/agent/tests/spec_transport.rs::windows::t04_codex_cmd_bytes_silence_and_offline](../jwhaptic/crates/agent/tests/spec_transport.rs) | 통과 |

### 입력·실행기

| C# 케이스·입력 | 작업 전 | 현재 Rust 테스트 파일::함수 | 결과 |
|---|---|---|---|
| S01 첫 LeftDown | 기존 | [jwhaptic/crates/core/src/rules.rs::tests::immediate_double_and_long_once](../jwhaptic/crates/core/src/rules.rs) | 통과 |
| S02 Down0/Up20/Down100, double500/폭4 | 기존 | [jwhaptic/crates/core/src/rules.rs::tests::immediate_double_and_long_once](../jwhaptic/crates/core/src/rules.rs) | 통과 |
| S03 누름 후499/510/700 | 기존 | [jwhaptic/crates/core/src/rules.rs::tests::immediate_double_and_long_once](../jwhaptic/crates/core/src/rules.rs) | 통과 |
| S04 누름 후1px 이동 | 기존 | [jwhaptic/crates/core/src/rules.rs::tests::movement_cancels_long_and_drag_ends](../jwhaptic/crates/core/src/rules.rs) | 통과 |
| S05 누른 채5px 이동 후 release | 기존 | [jwhaptic/crates/core/src/rules.rs::tests::movement_cancels_long_and_drag_ends](../jwhaptic/crates/core/src/rules.rs) | 통과 |
| S06 4ticks/30ms,5번째45ms, stop250/260 | 기존 | [jwhaptic/crates/core/src/rules.rs::tests::wheel_latches_until_one_stop](../jwhaptic/crates/core/src/rules.rs) | 통과 |
| S07 v1 enabled false/min42 | 없음 | [jwhaptic/app/src-tauri/src/config_store_parity.rs::s07_s08_v1_mouse_values_backup_and_idempotence](../jwhaptic/app/src-tauri/src/config_store_parity.rs) | 통과 |
| S08 변환된 설정 재읽기 | 없음 | [jwhaptic/app/src-tauri/src/config_store_parity.rs::s07_s08_v1_mouse_values_backup_and_idempotence](../jwhaptic/app/src-tauri/src/config_store_parity.rs) | 통과 |
| S09 waveform/80ms/waveform JSON | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::s09_sequence_roundtrip_has_null_root_waveform_and_three_steps](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| S10 Code profile own LeftDown+Default LeftUp | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::s10_s11_profile_override_inherit_and_exact_ctrl](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| S11 Ctrl 규칙에 Ctrl, Ctrl+Shift | 부분 | [jwhaptic/crates/core/tests/spec_parity.rs::s10_s11_profile_override_inherit_and_exact_ctrl](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| S12 음수 interval | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::s12_negative_interval_rejected](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| S13 LeftDown1000ms 과거 | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::s13_stale_mouse_drops_without_post](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| S14 interval100에 연속 Down2개 | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::s14_throttle_counts_one_response_latency_sample](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| S15 global off 후 LeftUp | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::s15_off_blocks_left_up](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| S16 fullscreen pause | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::s16_fullscreen_blocks_mouse](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| S17 Code profile 전환 | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::s17_profile_switch_uses_own_waveform](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| S18 plugin offline 후 probe 회복 | 부분 | [jwhaptic/crates/plugin/tests/http_contract.rs::s18_offline_probe_failure_then_recovery](../jwhaptic/crates/plugin/tests/http_contract.rs) | 통과 |
| S19 Right subtle/250ms/damp 중 LeftUp | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::s19_sequence_delay_does_not_block_another_event](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| S20 같은 시퀀스70ms 후 재발동 | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::s20_s21_retrigger_cancels_old_tail_and_finishes_new_sequence](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| S21 재발동 시퀀스 완료 대기 | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::s20_s21_retrigger_cancels_old_tail_and_finishes_new_sequence](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| S22 진행 중 fullscreen | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::s22_fullscreen_cancels_in_flight_mouse_tail](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| S23 404 후 같은 파형 재요청, 이후 probe | 부분 | [jwhaptic/crates/plugin/tests/http_contract.rs::s23_404_blocks_repeated_post_until_successful_probe](../jwhaptic/crates/plugin/tests/http_contract.rs) | 통과 |
| S24 seqMax100에250ms delay | 없음 | [jwhaptic/crates/core/tests/spec_parity.rs::s24_sequence_delay_over_configured_cap_rejected](../jwhaptic/crates/core/tests/spec_parity.rs) | 통과 |
| S25 cancellation | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::s25_shutdown_joins_dispatcher_normally](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |

## UI·진단·레이아웃 43개

42개 DOM 케이스의 Cargo 진입점은 아래 Rust 함수다. 각 행에는 해당 함수가 실행하는 러너 ID를 함께 표시했다. 설정의 모델 직렬화는 `draft_settings_and_agent_options_round_trip_without_changing_baseline` 검사도 함께 사용한다. [ui_spec.rs](../jwhaptic/app/src-tauri/src/ui_spec.rs)

| C# 케이스·입력 | 작업 전 | 현재 Rust 테스트 파일::함수 | 결과 |
|---|---|---|---|
| U01 초기 editor; 기존 interval5000 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U01](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U02 draft waveform 변경, 다시 원래 값, Ctrl 선택 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U02](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U03 두 규칙 순서대로 펼치기 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U03](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U04 3단계 sequence, 이후6단계 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U04](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U05 LeftDown/X1Down, 휠/제스처6종, Preview | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U05](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U06 subtle_collision/new_waveform | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U06](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U07 Settings LongPress700→Revert | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U07](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U08 approval/question/stop repeat,interval25 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U08](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U09 duck pre200→Revert | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U09](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U10 reminder defaults→idle35→Revert | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U10](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U11 catalog/규칙 그룹/공통 action editor | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U11](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U12 custom question+stayg condition; unsupported Codex raw.PermissionDenied | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U12](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U13 조건2개 순서 변경→삭제 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U13](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U14 Codex idle; agents tool/foreground10; 감지off | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U14](../jwhaptic/app/tests/spec-parity.mjs) | 차이 발견 |
| U15 그룹 test event question+cwd C:/stayg, 이후 draft dirty | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U15](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U16 검색 NEW_의 other waveform→no-match | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U16](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U17 Mouse sent+disabled 기본→MouseProblemsOnly false | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U17](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U18 latency graph | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U18](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U19 clear→값이 같은 새 객체→결과 filter 조합 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U19](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U20 6페이지 Measure/Arrange | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U20](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U21 중앙 Accent token/disabled Save template | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U21](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U22 Button/CheckBox/Slider | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U22](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| U23 UI 검사 전체 후 runtime config serialize | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM U23](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| G01 capture 후100ms/300ms flush | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM G01](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| G02 600개 capture | 없음 | [jwhaptic/app/src-tauri/src/runtime_parity.rs::diagnostic_ring_and_receipts_preserve_latest_500](../jwhaptic/app/src-tauri/src/runtime_parity.rs) | 통과 |
| G03 hidden flush→visible→pause+new1→resume→hidden | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM G03](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| G04 clear 후 새 capture | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM G04](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| G05 Claude만/search stayg/MouseProblemsOnly false 저장 후 VM 재생성 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM G05](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| G06 같은 key0/800ms와3초 뒤 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM G06](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| G07 유일 receipt와 prefix12345678, 이후 같은 후보 추가 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM G07](../jwhaptic/app/tests/spec-parity.mjs) | 차이 발견 |
| G08 native viewport에500행 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM G08](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| G09 selection, 넓은/좁은 viewport, deselect | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM G09](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| G10 DataGrid | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM G10](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| G11 빠른 synthetic wheel128×120=15360개 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM G11](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| L01 Pretendard Regular/Medium/SemiBold/Bold | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM L01](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| L02 폭1600/1100/900, 각 페이지 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM L02](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| L03 같은 폭 Home/Waveforms adaptive grid | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM L03](../jwhaptic/app/tests/spec-parity.mjs) | 차이 발견 |
| L04 진단 페이지 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM L04](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| L05 규칙 펼침·agent sequence/conditions/raw·approval repeat 펼침 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM L05](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| L06 reminder/duck 설정 펼침 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM L06](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| L07 MainWindow | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM L07](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| L08 navigation→Settings OpenLog→Back→source Codex 최근 수신 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM L08](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |
| L09 native NavigationView frame, 각 폭·페이지 | 없음 | [jwhaptic/app/src-tauri/src/ui_spec.rs::chapter12_dom_contracts_without_screenshots](../jwhaptic/app/src-tauri/src/ui_spec.rs)<br>[DOM L09](../jwhaptic/app/tests/spec-parity.mjs) | 통과 |

WPF glyph 값·Notification 이벤트·DataGrid recycling·NavigationView frame의 타입 비교는 DOM 아이콘 구분, 배치 갱신, 가상 행 수, 단일 스크롤의 관찰 결과로 대응했다. G07은 C#의 추정 메타데이터 계약과 Rust의 명시적 receipt ID 계약 차이를 그대로 비교한다.

## 배포 12개

현재 Rust workspace에는 C# `BundleSetup.PreparePreset`·배포용 `Healthy`·.NET desktop runtime bootstrap에 대응하는 배포 모듈이 없다. B01–B06을 실행 가능한 Rust 비교 검사로 만들려면 새 배포 동작/API가 필요하다. 기능 변경 없이 보고하라는 범위에 따라 아래에 구현 부재를 기록했다. 설정 저장과 plugin probe의 부분 검사는 배포 케이스의 완전 대응으로 세지 않았다.

| C# 케이스·입력 | Rust 테스트 파일::함수 / 없음 | 상태 |
|---|---|---|
| B01 첫 실행 preset 없음 | 없음 | 대응 배포 구현 없음 |
| B02 기존 config 존재 | 없음 | 대응 배포 구현 없음 |
| B03 같은 빈 target에4개 동시 준비 | 없음 | 대응 배포 구현 없음 |
| B04 invalid preset JSON | 없음 | 대응 배포 구현 없음 |
| B05 plugin health+waveforms | 없음 | 대응 배포 구현 없음 |
| B06 offline / cancellation | 없음 | 대응 배포 구현 없음 |
| B07 runtime directory 없음 | 없음 | 적용 제외 · .NET desktop runtime 전용 |
| B08 .NETCore8.0.1만 | 없음 | 적용 제외 · .NET desktop runtime 전용 |
| B09 Desktop10.0.15 추가 | 없음 | 적용 제외 · .NET desktop runtime 전용 |
| B10 Desktop8.0.99-preview 추가 | 없음 | 적용 제외 · .NET desktop runtime 전용 |
| B11 stable core+desktop8.0.1 | 없음 | 적용 제외 · .NET desktop runtime 전용 |
| B12 minimum8.0.34 요청에8.0.1만 | 없음 | 적용 제외 · .NET desktop runtime 전용 |

## 발견한 차이

### U14 질문 감지 off 표시

Codex 질문 감지를 off로 저장한 뒤에도 상태 설명에 `auto는 휴리스틱 사용 중`이 표시된다. C# 기대값은 `꺼짐`이다. 매핑/저장은 off를 보존하며 비교 테스트가 표시 차이를 검출한다. [IntegrationsPage.tsx](../jwhaptic/app/src/pages/IntegrationsPage.tsx)

### G07 반복 입력의 원본 메타데이터

C#은 같은 source/hook/tool/project의 후보가 여러 개면 receipt를 비우고 복사를 막는다. Rust는 수신 시 부여한 receipt ID로 연결해 같은 필드의 이벤트가 반복되어도 원본 JSON을 제공한다. 기존 Rust 이식 문서에도 기록된 계약 차이다. [PARITY.md](../jwhaptic/docs/PARITY.md)

### L03 1100px 웨이브폼 열 수

C# LayoutChecks는 viewport 1100px 이상에서 웨이브폼 wide4열을 기대한다. 현재 Rust CSS는 1400px 미만에서 3열이므로 1100px에서 비교 검사가 실패한다. [styles.css](../jwhaptic/app/src/styles.css)

## 최종 실행

Windows에서 다음 workspace 검사를 한 번 실행했다. 비교 실패 뒤에도 모든 target의 결과를 수집하기 위해 `--no-fail-fast`를 사용했다.

```powershell
cd jwhaptic
cargo test --workspace --no-fail-fast
```

| 집계 | 결과 |
|---|---|
| Rust 실행 함수 | 110개 · 109 통과 / UI 비교 러너 1 실패 / ignored 0 |
| 기존 Rust 함수 대비 추가 | 80개 |
| 핵심 C# 케이스 | 117개 통과 |
| UI·진단·레이아웃 C# 행 | 43개 중 40 통과 / U14·G07·L03 차이 발견 |
| 배포 | B01–B06 대응 구현 없음 / B07–B12 플랫폼 적용 제외 |
| 15,360개 synthetic wheel·120 배치 | 최종 1그룹 ×500, 렌더·스크롤 배치 P95 82.3ms |
| 명령 종료 코드 | 101 |

비교 실패 assertion은 활성 상태로 남아 있다. 테스트 결과는 단위·mock HTTP·DOM 환경의 검증이며 실제 장치 체감과 native macOS 실행은 검증 범위에 포함하지 않았다.
