// Included in runtime::tests. Every file and endpoint belongs to a test fixture.
struct MutableObserver {
    foreground: Mutex<Foreground>,
    idle: AtomicU64,
}
impl MutableObserver {
    fn new(process: &str, fullscreen: bool, idle: u64) -> Arc<Self> {
        Arc::new(Self {
            foreground: Mutex::new(Foreground {
                window: 42,
                process_name: process.into(),
                fullscreen,
            }),
            idle: AtomicU64::new(idle),
        })
    }
    fn set(&self, process: &str, fullscreen: bool) {
        *lock(&self.foreground) = Foreground {
            window: 43,
            process_name: process.into(),
            fullscreen,
        };
    }
}
impl platform::ForegroundObserver for MutableObserver {
    fn current(&self, _: bool) -> Option<Foreground> {
        Some(lock(&self.foreground).clone())
    }
    fn idle_ms(&self) -> u64 {
        self.idle.load(Ordering::Acquire)
    }
}

// Keep paused Tokio time stationary during real socket IO.
struct ClockPump(JoinHandle<()>);
impl ClockPump {
    fn new() -> Self {
        Self(tokio::spawn(async {
            loop {
                tokio::task::yield_now().await;
            }
        }))
    }
}
impl Drop for ClockPump {
    fn drop(&mut self) {
        self.0.abort();
    }
}
async fn settle() {
    for _ in 0..300 {
        tokio::task::yield_now().await;
    }
}
async fn advance(ms: u64) {
    tokio::time::advance(Duration::from_millis(ms)).await;
    settle().await;
}
async fn ready(mut condition: impl FnMut() -> bool) {
    let deadline = std::time::Instant::now() + Duration::from_secs(5);
    while !condition() {
        assert!(
            std::time::Instant::now() < deadline,
            "test fixture made no progress"
        );
        tokio::task::yield_now().await;
    }
}
fn sequence(first: &str, delay: u64, last: &str) -> Action {
    serde_json::from_value(
        serde_json::json!({"sequence":[{"waveform":first},{"delayMs":delay},{"waveform":last}]}),
    )
    .unwrap()
}
fn fast_config() -> Config {
    let mut c = config();
    c.agent_mappings.options.ducking = Ducking {
        pre_gap_ms: 0,
        tail_ms: 0,
        waveform_assumed_ms: 1,
        ..Ducking::default()
    };
    for key in ["approval", "question", "stop"] {
        c.agent_mappings.options.rule_options.insert(
            format!("common:{key}"),
            LegacyOptions {
                min_interval_ms: 0,
                suppress_when_foreground: false,
            },
        );
    }
    c
}
async fn agent(h: &Harness, source: &str, hook: &str, tool: &str) {
    let json = serde_json::json!({"hook_event_name":hook,"tool_name":tool,"session_id":"s","cwd":"C:/project","last_assistant_message":"Done."}).to_string();
    let event = classify(
        source,
        &json,
        platform::now_ms(),
        &AgentSettings::default(),
        false,
        "",
    )
    .unwrap();
    h.service
        .commands
        .send(Command::Agent(event, json, false))
        .await
        .unwrap();
    advance(5).await;
}

#[tokio::test(start_paused = true)]
async fn d02_agents_finish_across_fullscreen_and_profile_switch() {
    let _pump = ClockPump::new();
    let observer = MutableObserver::new("Code.exe", true, 15000);
    let mut c = fast_config();
    c.fullscreen_auto_disable = true;
    c.profiles.push(jwhaptic_core::config::Profile {
        name: "Code".into(),
        r#match: Some(jwhaptic_core::config::ProfileMatch {
            process_names: vec!["Code.exe".into()],
        }),
        ..Default::default()
    });
    let h = Harness::with_observer(c, observer.clone()).await;
    agent(&h, "codex", "PreToolUse", "request_user_input").await;
    ready(|| lock(&h.posts).len() == 1).await;
    observer.set("browser.exe", false);
    advance(120).await;
    ready(|| lock(&h.posts).len() == 2).await;
    assert_eq!(*lock(&h.posts), ["knock", "knock"]);
    for row in h
        .service
        .snapshot()
        .recent
        .iter()
        .filter(|r| r.result == "sent")
    {
        assert_eq!(row.profile, "Default");
        assert_eq!(row.project, "project");
        assert_eq!(row.hook_event_name, "PreToolUse");
        assert_eq!(row.tool_name, "request_user_input");
    }
    h.stop().await;
}

#[tokio::test(start_paused = true)]
async fn d03_source_mapping_and_active_foreground_filter() {
    let _pump = ClockPump::new();
    let observer = MutableObserver::new("Code.exe", false, 1000);
    let mut c = fast_config();
    c.agent_mappings.options.suppress_when_foreground.enabled = true;
    c.agent_mappings.codex.insert(
        "stop".into(),
        AgentEntry {
            mode: "off".into(),
            ..AgentEntry::default()
        },
    );
    let h = Harness::with_observer(c, observer.clone()).await;
    agent(&h, "codex", "PermissionRequest", "").await;
    assert!(lock(&h.posts).is_empty());
    observer.idle.store(15000, Ordering::Release);
    agent(&h, "codex", "PermissionRequest", "").await;
    ready(|| lock(&h.posts).len() == 1).await;
    assert_eq!(lock(&h.posts)[0], "ringing");
    advance(5).await;
    agent(&h, "codex", "Stop", "").await;
    assert_eq!(lock(&h.posts).len(), 1);
    agent(&h, "claude", "Stop", "").await;
    advance(5).await;
    ready(|| lock(&h.posts).len() == 2).await;
    assert_eq!(lock(&h.posts)[1], "damp_state_change");
    h.stop().await;
}

#[tokio::test(start_paused = true)]
async fn a07_queued_and_new_mouse_duck_until_tail_boundary() {
    let _pump = ClockPump::new();
    let mut c = fast_config();
    c.agent_mappings.options.ducking = Ducking::default();
    let h = Harness::new(c).await;
    h.mouse(InputKind::LeftDown);
    h.approval().await;
    advance(5).await;
    h.mouse(InputKind::RightDown);
    advance(5).await;
    assert!(lock(&h.posts).is_empty());
    advance(139).await;
    assert!(lock(&h.posts).is_empty());
    advance(6).await;
    ready(|| lock(&h.posts).len() == 1).await;
    assert_eq!(lock(&h.posts)[0], "ringing");
    ready(|| {
        h.service
            .snapshot()
            .recent
            .iter()
            .filter(|r| r.result == "ducked")
            .count()
            >= 2
    })
    .await;
    advance(250).await;
    advance(599).await;
    assert!(h.service.snapshot().ducked);
    advance(6).await;
    assert!(!h.service.snapshot().ducked);
    h.mouse(InputKind::LeftDown);
    advance(5).await;
    ready(|| lock(&h.posts).len() == 2).await;
    assert_eq!(lock(&h.posts)[1], "subtle_collision");
    h.stop().await;
}

#[tokio::test(start_paused = true)]
async fn r12_active_and_idle_play_immediately_then_one_mouse_reminder() {
    let _pump = ClockPump::new();
    let mut c = fast_config();
    c.agent_mappings.options.reminder = ReminderOptions {
        idle_sec: 1,
        reaction_window_ms: 200,
        ..ReminderOptions::default()
    };
    c.agent_mappings.options.repeat.insert(
        "approval".into(),
        RepeatOptions {
            enabled: true,
            interval_sec: 1,
            max_repeats: 3,
        },
    );
    let h = Harness::new(c).await;
    h.service.buffer.observe(platform::now_ms(), 0, 0, true);
    agent(&h, "codex", "PermissionRequest", "").await;
    ready(|| lock(&h.posts).len() == 1).await;
    assert_eq!(h.service.snapshot().pending_count, 0);
    advance(2000).await;
    agent(&h, "codex", "PermissionRequest", "").await;
    ready(|| lock(&h.posts).len() == 2).await;
    assert_eq!(h.service.snapshot().pending_count, 1);
    advance(2000).await;
    assert_eq!(lock(&h.posts).len(), 2);
    h.service.buffer.observe(platform::now_ms(), 14, 0, true);
    advance(5).await;
    assert_eq!(lock(&h.posts).len(), 2);
    let activation = platform::now_ms();
    h.service.buffer.observe(activation, 15, 0, true);
    advance(399).await;
    assert_eq!(lock(&h.posts).len(), 2);
    advance(6).await;
    ready(|| lock(&h.posts).len() == 3).await;
    advance(5).await;
    assert_eq!(h.service.snapshot().pending_count, 0);
    assert!(
        h.service
            .snapshot()
            .recent
            .iter()
            .any(|r| r.result == "reminded")
    );
    advance(6000).await;
    assert_eq!(lock(&h.posts).len(), 3);
    h.stop().await;
}

#[tokio::test(start_paused = true)]
async fn r13_control_before_dispatch_is_silent_and_prevents_pending_revival() {
    let _pump = ClockPump::new();
    let mut c = fast_config();
    c.agent_mappings.options.reminder.enabled = true;
    let h = Harness::new(c).await;
    advance(30000).await;
    let json = r#"{"hook_event_name":"PermissionRequest","session_id":"s"}"#;
    let approval = classify(
        "codex",
        json,
        platform::now_ms(),
        &AgentSettings::default(),
        false,
        "",
    )
    .unwrap();
    h.service
        .commands
        .send(Command::Agent(approval, json.into(), false))
        .await
        .unwrap();
    let signal = classify(
        "codex",
        r#"{"hook_event_name":"PostToolUse","session_id":"s"}"#,
        platform::now_ms() + 1,
        &AgentSettings::default(),
        false,
        "",
    )
    .unwrap();
    h.service.control.send(signal).await.unwrap();
    advance(5).await;
    ready(|| lock(&h.posts).len() == 1).await;
    advance(5).await;
    assert_eq!(h.service.snapshot().pending_count, 0);
    assert!(
        !h.service
            .snapshot()
            .recent
            .iter()
            .any(|r| r.event == "CancelSignal")
    );
    h.stop().await;
}

#[tokio::test(start_paused = true)]
async fn s13_stale_mouse_drops_without_post() {
    let _pump = ClockPump::new();
    let h = Harness::new(fast_config()).await;
    advance(2000).await;
    h.service.buffer.push(MouseInput {
        kind: InputKind::LeftDown,
        at_ms: platform::now_ms() - 1000,
        x: 0,
        y: 0,
        modifiers: 0,
    });
    advance(5).await;
    assert!(lock(&h.posts).is_empty());
    assert_eq!(h.service.snapshot().dropped, 1);
    h.stop().await;
}
#[tokio::test(start_paused = true)]
async fn s14_throttle_counts_one_response_latency_sample() {
    let _pump = ClockPump::new();
    let mut c = fast_config();
    c.profiles[0].rules[0].min_interval_ms = 100;
    let h = Harness::new(c).await;
    h.mouse(InputKind::LeftDown);
    h.mouse(InputKind::LeftDown);
    advance(5).await;
    ready(|| h.service.snapshot().samples == 1).await;
    assert_eq!(lock(&h.posts).len(), 1);
    assert_eq!(
        h.service
            .snapshot()
            .recent
            .iter()
            .filter(|r| r.result == "throttled")
            .count(),
        1
    );
    h.stop().await;
}
#[tokio::test(start_paused = true)]
async fn s15_off_blocks_left_up() {
    let _pump = ClockPump::new();
    let mut c = fast_config();
    c.enabled = false;
    let h = Harness::new(c).await;
    h.mouse(InputKind::LeftUp);
    advance(5).await;
    assert!(lock(&h.posts).is_empty());
    h.stop().await;
}
#[tokio::test(start_paused = true)]
async fn s16_fullscreen_blocks_mouse() {
    let _pump = ClockPump::new();
    let observer = MutableObserver::new("browser.exe", true, 15000);
    let mut c = fast_config();
    c.fullscreen_auto_disable = true;
    let h = Harness::with_observer(c, observer).await;
    h.mouse(InputKind::LeftDown);
    advance(5).await;
    assert!(lock(&h.posts).is_empty());
    h.stop().await;
}
#[tokio::test(start_paused = true)]
async fn s17_profile_switch_uses_own_waveform() {
    let _pump = ClockPump::new();
    let observer = MutableObserver::new("Code.exe", false, 15000);
    let mut c = fast_config();
    c.profiles.push(jwhaptic_core::config::Profile {
        name: "Code".into(),
        r#match: Some(jwhaptic_core::config::ProfileMatch {
            process_names: vec!["Code.exe".into()],
        }),
        rules: vec![jwhaptic_core::config::Rule {
            action: Action::wave("damp_collision"),
            ..Default::default()
        }],
        ..Default::default()
    });
    let h = Harness::with_observer(c, observer).await;
    h.mouse(InputKind::LeftDown);
    advance(5).await;
    ready(|| !lock(&h.posts).is_empty()).await;
    assert_eq!(lock(&h.posts)[0], "damp_collision");
    h.stop().await;
}
#[tokio::test(start_paused = true)]
async fn s19_sequence_delay_does_not_block_another_event() {
    let _pump = ClockPump::new();
    let mut c = fast_config();
    c.profiles[0].rules[2].action = sequence("subtle_collision", 250, "damp_collision");
    let h = Harness::new(c).await;
    h.mouse(InputKind::RightDown);
    advance(5).await;
    ready(|| lock(&h.posts).len() == 1).await;
    h.mouse(InputKind::LeftUp);
    advance(5).await;
    ready(|| lock(&h.posts).len() == 2).await;
    advance(250).await;
    ready(|| lock(&h.posts).len() == 3).await;
    assert_eq!(
        *lock(&h.posts),
        ["subtle_collision", "subtle_collision", "damp_collision"]
    );
    h.stop().await;
}
#[tokio::test(start_paused = true)]
async fn s20_s21_retrigger_cancels_old_tail_and_finishes_new_sequence() {
    let _pump = ClockPump::new();
    let mut c = fast_config();
    c.profiles[0].rules[0].action = sequence("subtle_collision", 250, "damp_collision");
    let h = Harness::new(c).await;
    h.mouse(InputKind::LeftDown);
    advance(5).await;
    ready(|| lock(&h.posts).len() == 1).await;
    advance(70).await;
    h.mouse(InputKind::LeftDown);
    advance(5).await;
    ready(|| lock(&h.posts).len() == 2).await;
    advance(180).await;
    assert_eq!(lock(&h.posts).len(), 2);
    advance(75).await;
    ready(|| lock(&h.posts).len() == 3).await;
    assert_eq!(
        *lock(&h.posts),
        ["subtle_collision", "subtle_collision", "damp_collision"]
    );
    h.stop().await;
}
#[tokio::test(start_paused = true)]
async fn s22_fullscreen_cancels_in_flight_mouse_tail() {
    let _pump = ClockPump::new();
    let observer = MutableObserver::new("browser.exe", false, 15000);
    let mut c = fast_config();
    c.fullscreen_auto_disable = true;
    c.profiles[0].rules[0].action = sequence("subtle_collision", 250, "damp_collision");
    let h = Harness::with_observer(c, observer.clone()).await;
    h.mouse(InputKind::LeftDown);
    advance(5).await;
    ready(|| lock(&h.posts).len() == 1).await;
    observer.set("browser.exe", true);
    advance(300).await;
    assert_eq!(*lock(&h.posts), ["subtle_collision"]);
    h.stop().await;
}
#[tokio::test(start_paused = true)]
async fn s25_shutdown_joins_dispatcher_normally() {
    let _pump = ClockPump::new();
    let h = Harness::new(fast_config()).await;
    h.stop().await;
}

#[test]
fn diagnostic_ring_and_receipts_preserve_latest_500() {
    let mut telemetry = Telemetry::new();
    let meta = Meta::mouse("WheelUp", "Default", 0);
    for _ in 0..600 {
        telemetry.record(&meta, "subtle_collision", Some(1.0), "sent", "");
    }
    assert_eq!(telemetry.events.len(), 500);
    assert_eq!(telemetry.events.front().unwrap().id, 101);
    let first = telemetry.receipt("first".into());
    let second = telemetry.receipt("second".into());
    assert_ne!(first, second);
    assert_eq!(telemetry.receipts[&first], "first");
    assert_eq!(telemetry.receipts[&second], "second");
    for _ in 0..500 {
        telemetry.receipt("next".into());
    }
    assert_eq!(telemetry.receipts.len(), 500);
    assert!(!telemetry.receipts.contains_key(&first));
}

struct PipelineHarness {
    service: Arc<RuntimeService>,
    shutdown: watch::Sender<bool>,
    plugin: Arc<PluginService>,
    address: String,
}
impl PipelineHarness {
    async fn start(
        config: Config,
        plugin: Arc<PluginService>,
        directory: std::path::PathBuf,
    ) -> Self {
        let (shutdown, stopped) = watch::channel(false);
        let service = RuntimeService::start(
            config,
            plugin.clone(),
            InputBuffer::new(),
            stopped,
            directory,
        );
        ready(|| service.snapshot().server_state.starts_with("수신 중")).await;
        let port = service
            .snapshot()
            .server_state
            .rsplit(':')
            .next()
            .unwrap()
            .to_owned();
        Self {
            service,
            shutdown,
            plugin,
            address: format!("http://127.0.0.1:{port}"),
        }
    }
    async fn send(&self, source: &str, json: serde_json::Value) {
        let response = self
            .plugin
            .http_client()
            .post(format!("{}/agent/{source}", self.address))
            .json(&json)
            .send()
            .await
            .unwrap();
        assert_eq!(response.status().as_u16(), 202);
        advance(5).await;
    }
}
impl Drop for PipelineHarness {
    fn drop(&mut self) {
        self.shutdown.send_replace(true);
    }
}

#[tokio::test(start_paused = true)]
async fn d01_http_classification_conditions_sequences_raw_and_off() {
    let _pump = ClockPump::new();
    let h = Harness::new(fast_config()).await;
    let temp = tempfile::tempdir().unwrap();
    let mut c = fast_config();
    c.agent_mappings.claude.insert(
        "question".into(),
        AgentEntry {
            conditions: vec![Condition {
                cwd_contains: "stayg".into(),
                action: sequence("ringing", 20, "completed"),
            }],
            ..AgentEntry::default()
        },
    );
    c.agent_mappings.codex.insert(
        "stop".into(),
        AgentEntry {
            mode: "custom".into(),
            action: Some(Action::wave("knock")),
            ..AgentEntry::default()
        },
    );
    c.agent_mappings.claude.insert(
        "raw.SessionStart".into(),
        AgentEntry {
            mode: "custom".into(),
            action: Some(Action::wave("completed")),
            ..AgentEntry::default()
        },
    );
    let pipeline = PipelineHarness::start(c, h.plugin.clone(), temp.path().into()).await;
    pipeline.send("claude",serde_json::json!({"hook_event_name":"PreToolUse","tool_name":"AskUserQuestion","cwd":"C:/work/stayg","session_id":"q"})).await;
    ready(|| lock(&h.posts).len() == 1).await;
    advance(20).await;
    ready(|| lock(&h.posts).len() == 2).await;
    assert_eq!(*lock(&h.posts), ["ringing", "completed"]);
    assert!(
        pipeline
            .service
            .snapshot()
            .recent
            .iter()
            .filter(|r| r.result == "sent")
            .all(|r| r.applied_mapping == "조건: stayg")
    );
    advance(5).await;
    pipeline.send("codex",serde_json::json!({"hook_event_name":"Stop","last_assistant_message":"Done","session_id":"c"})).await;
    ready(|| lock(&h.posts).len() == 3).await;
    assert_eq!(lock(&h.posts)[2], "knock");
    assert!(
        pipeline
            .service
            .snapshot()
            .recent
            .iter()
            .any(|r| r.source == "codex" && r.applied_mapping == "직접")
    );
    advance(5).await;
    pipeline
        .send(
            "claude",
            serde_json::json!({"hook_event_name":"SessionStart","session_id":"raw"}),
        )
        .await;
    ready(|| lock(&h.posts).len() == 4).await;
    assert!(
        pipeline
            .service
            .snapshot()
            .recent
            .iter()
            .any(|r| r.event == "raw.SessionStart"
                && r.hook_event_name == "SessionStart"
                && r.applied_mapping == "직접")
    );
    let mut config = (*pipeline.service.config.borrow().clone()).clone();
    config.enabled = false;
    pipeline.service.configure(config);
    pipeline
        .send(
            "codex",
            serde_json::json!({"hook_event_name":"PermissionRequest","session_id":"off"}),
        )
        .await;
    ready(|| {
        pipeline
            .service
            .snapshot()
            .recent
            .iter()
            .any(|r| r.event == "AgentApproval")
    })
    .await;
    assert_eq!(lock(&h.posts).len(), 4);
    drop(pipeline);
    h.stop().await;
}

#[tokio::test(start_paused = true)]
async fn m15_d04_synthetic_question_does_not_observe_but_real_tool_persists() {
    let _pump = ClockPump::new();
    let h = Harness::new(fast_config()).await;
    let temp = tempfile::tempdir().unwrap();
    let pipeline =
        PipelineHarness::start(fast_config(), h.plugin.clone(), temp.path().into()).await;
    pipeline.send("codex",serde_json::json!({"hook_event_name":"Stop","last_assistant_message":"Sample response ended.","session_id":"stop"})).await;
    ready(|| !pipeline.service.snapshot().recent.is_empty()).await;
    assert!(!pipeline.service.snapshot().codex_tool_observed);
    pipeline.send("codex",serde_json::json!({"hook_event_name":"PreToolUse","tool_name":"request_user_input","jwHapticMapperTest":true,"session_id":"synthetic"})).await;
    ready(|| {
        pipeline
            .service
            .snapshot()
            .recent
            .iter()
            .any(|r| r.event == "AgentQuestion")
    })
    .await;
    assert!(!pipeline.service.snapshot().codex_tool_observed);
    assert!(!temp.path().join("agent-observations.json").exists());
    pipeline.send("codex",serde_json::json!({"hook_event_name":"PreToolUse","tool_name":"request_user_input_async","session_id":"real"})).await;
    ready(|| {
        pipeline.service.snapshot().codex_tool_observed
            && temp.path().join("agent-observations.json").exists()
    })
    .await;
    drop(pipeline);
    advance(5).await;
    let loaded = PipelineHarness::start(fast_config(), h.plugin.clone(), temp.path().into()).await;
    assert!(loaded.service.snapshot().codex_tool_observed);
    loaded.send("codex",serde_json::json!({"hook_event_name":"Stop","last_assistant_message":"Continue?","session_id":"after-reload"})).await;
    ready(|| {
        loaded
            .service
            .snapshot()
            .recent
            .iter()
            .any(|r| r.event == "AgentDone")
    })
    .await;
    drop(loaded);
    h.stop().await;
}

#[tokio::test(start_paused = true)]
async fn a08_unknown_hook_cancels_repeat_through_real_http_pipeline() {
    let _pump = ClockPump::new();
    let h = Harness::new(fast_config()).await;
    let temp = tempfile::tempdir().unwrap();
    let mut c = fast_config();
    c.agent_mappings.options.repeat.insert(
        "approval".into(),
        RepeatOptions {
            enabled: true,
            interval_sec: 1,
            max_repeats: 3,
        },
    );
    let pipeline = PipelineHarness::start(c, h.plugin.clone(), temp.path().into()).await;
    pipeline
        .send(
            "codex",
            serde_json::json!({"hook_event_name":"PermissionRequest","session_id":"s"}),
        )
        .await;
    ready(|| lock(&h.posts).len() == 1).await;
    pipeline
        .send(
            "codex",
            serde_json::json!({"hook_event_name":"UnknownHook","session_id":"s"}),
        )
        .await;
    ready(|| {
        pipeline
            .service
            .snapshot()
            .recent
            .iter()
            .any(|r| r.classification == "Unknown" && r.result == "disabled")
    })
    .await;
    advance(5000).await;
    assert_eq!(lock(&h.posts).len(), 1);
    drop(pipeline);
    h.stop().await;
}
