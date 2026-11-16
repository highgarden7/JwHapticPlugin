use jwhaptic_agent::hook_installer::Installer;
use jwhaptic_core::{
    agents::{AgentEntry, AgentMappings},
    config::Action,
};
use serde_json::{Value, json};
use std::fs;

fn custom() -> AgentEntry {
    AgentEntry {
        mode: "custom".into(),
        action: Some(Action::wave("knock")),
        ..AgentEntry::default()
    }
}

fn safe_raw(source: &str) {
    let root = tempfile::tempdir().unwrap();
    let installer = Installer::new(root.path().into(), root.path().join("forward path"));
    let mut mappings = AgentMappings::default();
    let entries = if source == "claude" {
        &mut mappings.claude
    } else {
        &mut mappings.codex
    };
    entries.insert("raw.SessionStart".into(), custom());
    entries.insert(
        "raw.PreCompact".into(),
        AgentEntry {
            mode: "off".into(),
            ..custom()
        },
    );
    entries.insert("raw.WorktreeCreate".into(), custom());
    let plan = installer.plan(source, true, &mappings).unwrap();
    let after: Value = serde_json::from_str(&plan.after).unwrap();
    assert!(after["hooks"]["SessionStart"].is_array());
    assert!(after["hooks"]["PreCompact"].is_null());
    assert!(after["hooks"]["WorktreeCreate"].is_null());
    assert!(after["hooks"]["Stop"].is_array());
    installer.apply(&plan).unwrap();
    let entries = if source == "claude" {
        &mut mappings.claude
    } else {
        &mut mappings.codex
    };
    entries.get_mut("raw.SessionStart").unwrap().mode = "off".into();
    let after: Value =
        serde_json::from_str(&installer.plan(source, true, &mappings).unwrap().after).unwrap();
    assert!(
        after["hooks"]["SessionStart"]
            .as_array()
            .unwrap()
            .is_empty()
    );
    assert!(after["hooks"]["Stop"].is_array());
}
#[test]
fn m10_claude_installs_only_safe_enabled_raw() {
    safe_raw("claude");
}
#[test]
fn m11_codex_installs_only_safe_enabled_raw() {
    safe_raw("codex");
}
#[test]
fn m14_message_display_is_observer_only() {
    let root = tempfile::tempdir().unwrap();
    let installer = Installer::new(root.path().into(), root.path().join("forward"));
    let mut mappings = AgentMappings::default();
    mappings
        .claude
        .insert("raw.MessageDisplay".into(), custom());
    let plan = installer.plan("claude", true, &mappings).unwrap();
    let after: Value = serde_json::from_str(&plan.after).unwrap();
    assert!(after["hooks"]["MessageDisplay"].is_array());
    assert!(!plan.forward_after.contains("displayContent"));
    assert!(!plan.forward_after.contains("hookSpecificOutput"));
}

fn install_remove(source: &str, count: usize) {
    let root = tempfile::tempdir().unwrap();
    let installer = Installer::new(root.path().into(), root.path().join("forward path"));
    let path = installer.path(source).unwrap();
    fs::create_dir_all(path.parent().unwrap()).unwrap();
    let foreign = json!({"type":"command","command":"echo unrelated JwHapticMapper","keep":42});
    let original =
        json!({"custom":{"keep":42},"hooks":{"Stop":[{"hooks":[foreign.clone()]}]}}).to_string();
    fs::write(&path, &original).unwrap();
    let mappings = AgentMappings::default();
    let plan = installer.plan(source, true, &mappings).unwrap();
    assert_eq!(fs::read_to_string(&path).unwrap(), original);
    assert!(!plan.forward_path.exists());
    let parsed: Value = serde_json::from_str(&plan.after).unwrap();
    let owned_count = parsed["hooks"]
        .as_object()
        .unwrap()
        .values()
        .flat_map(|g| g.as_array().unwrap())
        .flat_map(|g| g["hooks"].as_array().unwrap())
        .filter(|h| {
            h["command"]
                .as_str()
                .is_some_and(|s| s.contains("JwHapticMapper:agent-hooks:v1"))
        })
        .count();
    assert_eq!(owned_count, count);
    if source == "codex" {
        assert!(
            parsed["hooks"]["PermissionRequest"][0]
                .get("matcher")
                .is_none()
        );
        assert!(parsed["hooks"]["Stop"][1].get("matcher").is_none());
        assert_eq!(
            parsed["hooks"]["PreToolUse"][0]["matcher"],
            "(^|__)(request_user_input|request_user_input_async)$"
        );
        if cfg!(windows) {
            assert_eq!(
                parsed["hooks"]["Stop"][1]["hooks"][0]["commandWindows"],
                parsed["hooks"]["Stop"][1]["hooks"][0]["command"]
            );
        }
    }
    installer.apply(&plan).unwrap();
    assert!(plan.forward_path.exists());
    assert!(
        fs::read_dir(path.parent().unwrap()).unwrap().any(|e| e
            .unwrap()
            .file_name()
            .to_string_lossy()
            .contains(".bak-"))
    );
    let next = installer.plan(source, true, &mappings).unwrap();
    assert_eq!(next.after, plan.after);
    installer.apply(&next).unwrap();
    let remove = installer.plan(source, false, &mappings).unwrap();
    installer.apply(&remove).unwrap();
    let removed: Value = serde_json::from_str(&fs::read_to_string(&path).unwrap()).unwrap();
    assert_eq!(removed["custom"], json!({"keep":42}));
    assert_eq!(removed["hooks"]["Stop"][0]["hooks"][0], foreign);
    assert!(!installer.installed(source));
}
#[test]
fn i02_claude_install_remove_preserves_foreign_and_backup() {
    install_remove("claude", 6);
}
#[test]
fn i03_codex_install_remove_preserves_foreign_and_matchers() {
    install_remove("codex", 5);
}

#[test]
fn i04_conflict_and_invalid_json_never_write_script_or_settings() {
    let root = tempfile::tempdir().unwrap();
    let installer = Installer::new(root.path().into(), root.path().join("scripts"));
    let path = installer.path("claude").unwrap();
    fs::create_dir_all(path.parent().unwrap()).unwrap();
    fs::write(&path, "{}").unwrap();
    let plan = installer
        .plan("claude", true, &AgentMappings::default())
        .unwrap();
    fs::write(&path, "{\"external\":true}").unwrap();
    assert!(installer.apply(&plan).is_err());
    assert!(!plan.forward_path.exists());
    assert_eq!(fs::read_to_string(&path).unwrap(), "{\"external\":true}");
    fs::write(&path, "{").unwrap();
    assert!(
        installer
            .plan("claude", true, &AgentMappings::default())
            .is_err()
    );
    assert_eq!(fs::read_to_string(&path).unwrap(), "{");
    assert!(!plan.forward_path.exists());
}
