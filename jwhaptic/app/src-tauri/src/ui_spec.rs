//! Rust entry point for the SPEC UI contracts, checked through DOM state.
#[test]
fn draft_settings_and_agent_options_round_trip_without_changing_baseline() {
    use jwhaptic_core::{
        agents::{AgentEntry, Condition},
        config::{Action, Config},
    };
    let baseline = Config::default();
    let mut draft = baseline.clone();
    draft.profiles[0].long_press_ms = 700;
    draft.agent_mappings.options.ducking.pre_gap_ms = 200;
    draft.agent_mappings.options.reminder.idle_sec = 35;
    draft
        .agent_mappings
        .options
        .repeat
        .get_mut("approval")
        .unwrap()
        .interval_sec = 25;
    draft.agents.codex_question_detection = "tool".into();
    draft.agent_mappings.claude.insert(
        "question".into(),
        AgentEntry {
            mode: "custom".into(),
            action: Some(Action::wave("knock")),
            conditions: vec![Condition {
                cwd_contains: "stayg".into(),
                action: Action::wave("ringing"),
            }],
        },
    );
    draft.agent_mappings.codex.insert(
        "raw.PermissionDenied".into(),
        AgentEntry {
            mode: "custom".into(),
            action: Some(Action::wave("knock")),
            ..AgentEntry::default()
        },
    );
    let encoded = serde_json::to_string(&draft).unwrap();
    assert_eq!(Config::from_json(&encoded).unwrap(), draft);
    assert_eq!(baseline.profiles[0].long_press_ms, 500);
    assert_eq!(baseline.agent_mappings.options.ducking.pre_gap_ms, 150);
    assert_eq!(baseline.agent_mappings.options.reminder.idle_sec, 20);
    assert_eq!(
        baseline
            .agent_mappings
            .options
            .suppress_when_foreground
            .active_input_seconds,
        10
    );
    assert!(
        baseline
            .agent_mappings
            .options
            .repeat
            .values()
            .all(|r| !r.enabled)
    );
    assert!(baseline.agent_mappings.options.reminder.events["approval"]);
    assert!(!baseline.agent_mappings.options.reminder.events["stop"]);
}

#[test]
fn chapter12_dom_contracts_without_screenshots() {
    let app = std::path::Path::new(env!("CARGO_MANIFEST_DIR"))
        .parent()
        .unwrap();
    let fixture = tempfile::NamedTempFile::new().unwrap();
    std::fs::write(
        fixture.path(),
        serde_json::to_vec(&jwhaptic_core::config::Config::default()).unwrap(),
    )
    .unwrap();
    let report = app.join("../target/test-parity-ui.json");
    let output = std::process::Command::new("node")
        .arg(app.join("tests/spec-parity.mjs"))
        .arg(fixture.path())
        .arg(&report)
        .current_dir(app)
        .output()
        .expect("UI parity needs Node and npm ci in jwhaptic/app");
    assert!(
        output.status.success(),
        "UI contracts failed\n{}\n{}",
        String::from_utf8_lossy(&output.stdout),
        String::from_utf8_lossy(&output.stderr)
    );
    let results: serde_json::Value =
        serde_json::from_slice(&std::fs::read(report).unwrap()).unwrap();
    assert_eq!(results.as_array().unwrap().len(), 43);
}
