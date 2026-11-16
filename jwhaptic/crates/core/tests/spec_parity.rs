//! Additional contracts from SPEC chapter 12. Times are supplied explicitly.
use jwhaptic_core::{agents::*, config::*, scheduling::*};
use serde_json::json;

fn event(source: &str, hook: &str, tool: &str, message: &str, at: u64) -> AgentEvent {
    let payload = json!({"hook_event_name":hook,"tool_name":tool,
        "last_assistant_message":message,"notification_type":message,
        "cwd":"C:/한글 project","session_id":"s"});
    let event = classify(
        source,
        &payload.to_string(),
        at,
        &AgentSettings::default(),
        false,
        "",
    )
    .unwrap();
    assert_eq!(event.source, source);
    assert_eq!(event.hook_event_name, hook);
    assert_eq!(event.tool_name, tool);
    assert_eq!(event.project, "한글 project");
    assert_eq!(event.session_id, "s");
    event
}

macro_rules! classification {
    ($name:ident, $source:literal, $hook:literal, $tool:literal, $message:literal, $kind:ident) => {
        #[test]
        fn $name() {
            assert_eq!(
                event($source, $hook, $tool, $message, 0).kind,
                AgentKind::$kind
            );
        }
    };
}
classification!(
    c03_permission_notification,
    "claude",
    "Notification",
    "",
    "permission_prompt",
    AgentApproval
);
classification!(
    c04_idle_notification,
    "claude",
    "Notification",
    "",
    "idle_prompt",
    AgentIdle
);
classification!(
    c05_other_notification,
    "claude",
    "Notification",
    "",
    "auth_success",
    Unknown
);
classification!(
    c07_other_pretool,
    "claude",
    "PreToolUse",
    "Bash",
    "",
    Unknown
);
classification!(
    c10_codex_finished,
    "codex",
    "Stop",
    "",
    "Finished",
    AgentDone
);
classification!(
    c13_codex_notification,
    "codex",
    "Notification",
    "",
    "permission_prompt",
    Unknown
);

#[test]
fn c32_c33_question_tool_names() {
    assert!(question_tool("request_user_input_async"));
    assert!(question_tool("mcp__x__request_user_input"));
}

#[test]
fn c37_malformed_payloads_are_pure_errors() {
    for payload in ["{", "[]"] {
        assert!(classify("claude", payload, 0, &AgentSettings::default(), false, "").is_err());
    }
}

#[test]
fn c38_transcript_fallback_preserves_explicit_text_and_ignores_non_text() {
    for (source, message, expected) in [
        ("claude", "", AgentKind::AgentQuestion),
        ("codex", "", AgentKind::AgentDone),
        ("claude", "Done.", AgentKind::AgentDone),
    ] {
        let payload = json!({"hook_event_name":"Stop","last_assistant_message":message});
        assert_eq!(
            classify(
                source,
                &payload.to_string(),
                0,
                &AgentSettings::default(),
                false,
                "Continue?"
            )
            .unwrap()
            .kind,
            expected
        );
    }
    let transcript = concat!(
        "{bad\n",
        "{\"type\":\"assistant\",\"message\":{\"content\":\"old\"}}\n",
        "{\"type\":\"user\",\"message\":{\"content\":\"ignored?\"}}\n",
        "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Continue?\"},{\"type\":\"tool_use\",\"text\":\"ignored\"}]}}\n",
        "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"tool_use\"}]}}\n"
    );
    assert_eq!(last_assistant_jsonl(transcript), "Continue?");
}

macro_rules! dedupe_boundary {
    ($name:ident, $source:literal, $time:literal, $drop:literal) => {
        #[test]
        fn $name() {
            let mut filter = DuplicateFilter::default();
            let question = event($source, "Stop", "", "Question?", 0);
            let options = DedupeOptions::default();
            assert!(!filter.drop_event(&question, &options));
            let mut done = question.clone();
            done.kind = AgentKind::AgentDone;
            done.at_ms = $time;
            assert_eq!(filter.drop_event(&done, &options), $drop);
            done.source = if $source == "claude" {
                "codex"
            } else {
                "claude"
            }
            .into();
            assert!(!filter.drop_event(&done, &options));
            done.source = $source.into();
            done.session_id = "another".into();
            assert!(!filter.drop_event(&done, &options));
        }
    };
}
dedupe_boundary!(c39_claude_1400, "claude", 1400, true);
dedupe_boundary!(c40_claude_1600, "claude", 1600, false);
dedupe_boundary!(c41_codex_2900, "codex", 2900, true);
dedupe_boundary!(c42_codex_3100, "codex", 3100, false);

#[test]
fn c43_approval_window_does_not_erase_codex_question() {
    let options = DedupeOptions::default();
    let mut filter = DuplicateFilter::default();
    let question = event("codex", "PreToolUse", "request_user_input", "", 0);
    filter.drop_event(&question, &options);
    filter.drop_event(&event("codex", "PermissionRequest", "", "", 1000), &options);
    for (at, expected) in [(2800, true), (3100, false)] {
        assert_eq!(
            filter.drop_event(&event("codex", "Stop", "", "Done", at), &options),
            expected
        );
    }
    for (at, expected) in [(1400, true), (1600, false)] {
        let mut filter = DuplicateFilter::default();
        filter.drop_event(&event("codex", "PermissionRequest", "", "", 0), &options);
        assert_eq!(
            filter.drop_event(&event("codex", "Stop", "", "Done", at), &options),
            expected
        );
    }
}

fn entry(mode: &str, waveform: &str) -> AgentEntry {
    AgentEntry {
        mode: mode.into(),
        action: Some(Action::wave(waveform)),
        ..AgentEntry::default()
    }
}

macro_rules! mapping_mode {
    ($name:ident, $mode:literal, $wave:expr, $origin:literal) => {
        #[test]
        fn $name() {
            let mut mappings = AgentMappings::default();
            mappings.claude.insert("stop".into(), entry($mode, "knock"));
            let resolved = mappings.resolve(&event("claude", "Stop", "", "Done.", 0));
            assert_eq!(
                resolved.action.as_ref().and_then(|a| a.waveform.as_deref()),
                $wave
            );
            assert_eq!(resolved.origin, $origin);
            assert_eq!(
                mappings
                    .resolve(&event("codex", "Stop", "", "Done.", 0))
                    .action
                    .unwrap()
                    .waveform
                    .as_deref(),
                Some("damp_state_change")
            );
        }
    };
}
mapping_mode!(
    m01_inherit_source_isolation,
    "inherit",
    Some("damp_state_change"),
    "공통"
);
mapping_mode!(m02_custom_source_isolation, "custom", Some("knock"), "직접");
mapping_mode!(m03_off_source_isolation, "off", None, "끄기");

#[test]
fn m04_condition_order_null_fallback_and_off() {
    let mut mappings = AgentMappings::default();
    mappings.common.insert("stop".into(), None);
    mappings.claude.insert(
        "stop".into(),
        AgentEntry {
            conditions: vec![
                Condition {
                    cwd_contains: "STAYG".into(),
                    action: Action::wave("knock"),
                },
                Condition {
                    cwd_contains: "stayg-pms".into(),
                    action: Action::wave("ringing"),
                },
            ],
            ..AgentEntry::default()
        },
    );
    let mut input = event("claude", "Stop", "", "Done", 0);
    input.cwd = "C:/stayg-pms".into();
    let resolved = mappings.resolve(&input);
    assert_eq!(resolved.action.unwrap().waveform.as_deref(), Some("knock"));
    assert_eq!(resolved.origin, "조건: STAYG");
    input.cwd = "other".into();
    assert!(mappings.resolve(&input).action.is_none());
    input.cwd = "stayg-pms".into();
    mappings
        .claude
        .get_mut("stop")
        .unwrap()
        .conditions
        .reverse();
    assert_eq!(
        mappings.resolve(&input).action.unwrap().waveform.as_deref(),
        Some("ringing")
    );
    mappings.claude.get_mut("stop").unwrap().mode = "off".into();
    assert!(mappings.resolve(&input).action.is_none());
}

#[test]
fn m05_unsupported_and_unsafe_events_never_resolve_even_conditions() {
    for (source, kind, hook, key) in [
        ("codex", AgentKind::AgentIdle, "Notification", "idle"),
        (
            "codex",
            AgentKind::AgentSubagentDone,
            "SubagentStop",
            "subagentStop",
        ),
        ("claude", AgentKind::Raw, "FileChanged", "raw.FileChanged"),
        (
            "claude",
            AgentKind::Raw,
            "WorktreeCreate",
            "raw.WorktreeCreate",
        ),
    ] {
        let mut mappings = AgentMappings::default();
        let mut own = entry("custom", "ringing");
        own.conditions.push(Condition {
            cwd_contains: "project".into(),
            action: Action::wave("knock"),
        });
        if source == "claude" {
            mappings.claude.insert(key.into(), own);
        } else {
            mappings.codex.insert(key.into(), own);
        }
        let mut input = event(source, hook, "", "", 0);
        input.kind = kind;
        let resolved = mappings.resolve(&input);
        assert!(resolved.action.is_none());
        assert_eq!(resolved.origin, "지원 안 함");
    }
}

#[test]
fn m06_raw_subagent_stop_is_opt_in() {
    let mut mappings = AgentMappings::default();
    let input = event("codex", "SubagentStop", "", "", 0);
    assert_eq!(input.kind, AgentKind::Raw);
    assert!(mappings.resolve(&input).action.is_none());
    mappings
        .codex
        .insert("raw.SubagentStop".into(), entry("custom", "completed"));
    assert_eq!(
        mappings.resolve(&input).action.unwrap().waveform.as_deref(),
        Some("completed")
    );
}

#[test]
fn m07_custom_retains_common_timing_until_explicit_override() {
    let mut mappings = AgentMappings::default();
    mappings.options.rule_options.insert(
        "common:stop".into(),
        LegacyOptions {
            min_interval_ms: 81,
            suppress_when_foreground: true,
        },
    );
    mappings
        .claude
        .insert("stop".into(), entry("custom", "knock"));
    let input = event("claude", "Stop", "", "Done", 0);
    let resolved = mappings.resolve(&input);
    assert_eq!(resolved.interval_ms, 81);
    assert!(resolved.suppress);
    mappings.options.rule_options.insert(
        "claude:stop".into(),
        LegacyOptions {
            min_interval_ms: 99,
            suppress_when_foreground: false,
        },
    );
    let resolved = mappings.resolve(&input);
    assert_eq!(resolved.interval_ms, 99);
    assert!(!resolved.suppress);
}

#[test]
fn m08_validation_and_null_serialization() {
    let mut config = Config::default();
    assert!(
        config.profiles[0]
            .rules
            .iter()
            .all(|r| !r.trigger.r#type.starts_with("Agent"))
    );
    assert!(
        serde_json::to_string_pretty(&config)
            .unwrap()
            .contains("\"subagentStop\": null")
    );
    config.agent_mappings.claude.insert(
        "stop".into(),
        AgentEntry {
            mode: "custom".into(),
            ..AgentEntry::default()
        },
    );
    assert!(config.validate().is_err());
    let own = config.agent_mappings.claude.get_mut("stop").unwrap();
    own.action = Some(Action::wave("knock"));
    own.conditions.push(Condition {
        cwd_contains: " ".into(),
        action: Action::wave("ringing"),
    });
    assert!(config.validate().is_err());
    config
        .agent_mappings
        .claude
        .get_mut("stop")
        .unwrap()
        .conditions[0]
        .cwd_contains = "stayg".into();
    config.validate().unwrap();
    config
        .agent_mappings
        .common
        .insert("raw.SessionStart".into(), Some(Action::wave("knock")));
    assert!(config.validate().is_err());
}

fn check_catalog(source: &str, raw: &[&str]) {
    for (key, _) in NORMALIZED {
        if !supported(source, key) {
            continue;
        }
        let (hook, tool, message) = match key {
            "approval" if source == "claude" => ("Notification", "", "permission_prompt"),
            "approval" => ("PermissionRequest", "", ""),
            "question" if source == "claude" => ("PreToolUse", "AskUserQuestion", ""),
            "question" => ("PreToolUse", "request_user_input", ""),
            "idle" => ("Notification", "", "idle_prompt"),
            "subagentStop" => ("SubagentStop", "", ""),
            _ => ("Stop", "", "Done"),
        };
        assert_eq!(event(source, hook, tool, message, 0).key(), key);
    }
    for hook in raw {
        let key = format!("raw.{hook}");
        if supported(source, &key) {
            assert_eq!(event(source, hook, "", "", 0).key(), key);
        }
    }
}
#[test]
fn m12_claude_supported_catalog() {
    check_catalog("claude", &CLAUDE_RAW);
}
#[test]
fn m13_codex_supported_catalog() {
    check_catalog("codex", &CODEX_RAW);
}

#[test]
fn m16_configurable_dedupe_and_disable_clears_history() {
    let mut filter = DuplicateFilter::default();
    let mut options = DedupeOptions {
        attention_ms: 10,
        codex_question_ms: 50,
        enabled: true,
    };
    filter.drop_event(
        &event("codex", "PreToolUse", "request_user_input", "", 0),
        &options,
    );
    assert!(filter.drop_event(&event("codex", "Stop", "", "Done", 40), &options));
    assert!(!filter.drop_event(&event("codex", "Stop", "", "Done", 60), &options));
    options.enabled = false;
    assert!(!filter.drop_event(&event("codex", "Stop", "", "Done", 0), &options));
    options.enabled = true;
    assert!(!filter.drop_event(&event("codex", "Stop", "", "Done", 1), &options));
    options.attention_ms = 0;
    options.codex_question_ms = 0;
    filter.drop_event(
        &event("codex", "PreToolUse", "request_user_input", "", 0),
        &options,
    );
    assert!(!filter.drop_event(&event("codex", "Stop", "", "Done", 0), &options));
}

#[test]
fn a01_priority_order() {
    assert!(Priority::Low < Priority::High);
}
#[test]
fn a02_waveform_and_sequence_duration() {
    assert_eq!(Action::wave("knock").duration_ms(250), 250);
    let action: Action = serde_json::from_value(
        json!({"sequence":[{"waveform":"knock"},{"delayMs":120},{"waveform":"knock"}]}),
    )
    .unwrap();
    assert_eq!(action.duration_ms(250), 620);
}

fn repeat_options(max_repeats: u32) -> RepeatOptions {
    RepeatOptions {
        enabled: true,
        interval_sec: 1,
        max_repeats,
    }
}
#[test]
fn a03_repeat_identity_foreground_input_and_off() {
    let mut repeat = Repeater::default();
    let input = event("codex", "PermissionRequest", "", "", 0);
    repeat.register(0, &input, "ring", &repeat_options(3));
    let targets = vec!["Code.exe".into()];
    assert_eq!(
        repeat.tick(1000, true, "browser.exe", 100, &targets, false)[0].number,
        1
    );
    repeat.observe("claude", "s");
    repeat.observe("codex", "other");
    assert!(repeat.valid(1));
    assert!(
        repeat
            .tick(1500, true, "Code.exe", 1000, &targets, false)
            .is_empty()
    );
    assert!(repeat.valid(1));
    assert!(
        repeat
            .tick(1600, true, "Code.exe", 50, &targets, false)
            .is_empty()
    );
    assert!(!repeat.valid(1));
    repeat.register(1700, &input, "ring", &repeat_options(3));
    repeat.observe("codex", "s");
    assert!(!repeat.valid(2));
    repeat.register(1800, &input, "ring", &repeat_options(3));
    assert!(
        repeat
            .tick(3000, false, "browser", 0, &targets, false)
            .is_empty()
    );
    assert!(repeat.is_empty());
}

#[test]
fn a04_repeat_limit_outstanding_prune_and_queued_cancellation() {
    let input = event("codex", "PermissionRequest", "", "", 0);
    let mut repeat = Repeater::default();
    repeat.register(0, &input, "default off", &RepeatOptions::default());
    assert!(repeat.is_empty());
    repeat.register(0, &input, "ring", &repeat_options(2));
    assert!(repeat.tick(999, true, "browser", 0, &[], false).is_empty());
    let first = repeat.tick(1000, true, "browser", 0, &[], false);
    assert_eq!(first[0].number, 1);
    let second = repeat.tick(2000, true, "browser", 0, &[], false);
    assert_eq!(second[0].number, 2);
    assert!(repeat.tick(3000, true, "browser", 0, &[], false).is_empty());
    repeat.prune(|_| true);
    assert!(repeat.valid(second[0].id));
    let mut queue = AlertQueue::default();
    queue.enqueue(3000, second[0].id, &Ducking::default(), 250);
    repeat.observe("codex", "s");
    assert_eq!(
        queue.remove_waiting(3000, |id| !repeat.valid(*id)),
        vec![second[0].id]
    );
    assert!(queue.start(4000).is_none());
    repeat.prune(|_| false);
    assert!(repeat.is_empty());
}

#[test]
fn r02_reaction_and_later_activation_delay() {
    let mut pending = PendingReminders::default();
    let options = ReminderOptions::default();
    pending.register(
        0,
        &event("codex", "PermissionRequest", "", "", 0),
        "ring",
        &options,
    );
    assert_eq!(pending.changes()[0].result, "pending");
    pending.tick(
        1999,
        MouseActivity {
            last_input_ms: 1999,
            activation: 1,
            activated_at_ms: 1999,
        },
        &options,
    );
    assert!(pending.is_empty());
    assert_eq!(pending.changes()[0].result, "acknowledged");
    pending.register(
        3000,
        &event("codex", "PermissionRequest", "", "", 3000),
        "ring",
        &options,
    );
    pending.changes();
    pending.tick(
        5001,
        MouseActivity {
            last_input_ms: 5001,
            activation: 2,
            activated_at_ms: 5001,
        },
        &options,
    );
    assert!(pending.take_due(5400).is_empty());
    let batch = pending.take_due(5401);
    assert_eq!(batch.len(), 1);
    assert!(pending.take_due(5401).is_empty());
    pending.complete(&[batch[0].id]);
    assert_eq!(pending.changes()[0].result, "reminded");
    assert!(pending.is_empty());
}

fn cancel_signal_contract(source: &str, hook: &str) {
    let options = ReminderOptions::default();
    let mut pending = PendingReminders::default();
    for (kind, value, session) in [
        (AgentKind::AgentApproval, "approval", "s"),
        (AgentKind::AgentQuestion, "question", "s"),
        (AgentKind::AgentIdle, "idle", "s"),
        (AgentKind::AgentApproval, "other", "other"),
    ] {
        let mut input = event(source, "PermissionRequest", "", "", 0);
        input.kind = kind;
        input.session_id = session.into();
        pending.register(0, &input, value, &options);
    }
    pending.changes();
    let signal = event(source, hook, "Bash", "", 1);
    assert_eq!(signal.kind, AgentKind::CancelSignal);
    assert!(!known(&format!("raw.{hook}")));
    pending.observe(&signal);
    assert_eq!(pending.len(), 2);
    let changes = pending.changes();
    assert_eq!(changes.len(), 2);
    assert!(
        changes
            .iter()
            .all(|c| c.result == "cancelled" && c.reason == "handled")
    );
    assert_eq!(
        pending
            .current(None)
            .iter()
            .map(|p| p.value)
            .collect::<Vec<_>>(),
        vec!["other", "idle"]
    );
}
#[test]
fn r03_claude_post_tool_cancel() {
    cancel_signal_contract("claude", "PostToolUse");
}
#[test]
fn r04_claude_prompt_cancel() {
    cancel_signal_contract("claude", "UserPromptSubmit");
}
#[test]
fn r05_codex_post_tool_cancel() {
    cancel_signal_contract("codex", "PostToolUse");
}
#[test]
fn r06_codex_prompt_cancel() {
    cancel_signal_contract("codex", "UserPromptSubmit");
}

#[test]
fn r07_superseded_stop_and_late_registration() {
    let options = ReminderOptions::default();
    let mut pending = PendingReminders::default();
    let old = event("codex", "PermissionRequest", "", "", 0);
    pending.register(0, &old, "old", &options);
    let newer = event("codex", "PermissionRequest", "", "", 10);
    pending.observe(&newer);
    pending.register(10, &newer, "new", &options);
    assert_eq!(pending.current(None)[0].value, "new");
    assert_eq!(pending.len(), 1);
    assert!(pending.changes().iter().any(|c| c.reason == "superseded"));
    pending.observe(&event("codex", "Stop", "", "Done", 20));
    assert!(pending.is_empty());
    pending.observe(&event("codex", "PostToolUse", "", "", 30));
    pending.register(30, &old, "late", &options);
    assert!(pending.is_empty());
}

#[test]
fn r08_priority_expiry_off_and_count_ticks() {
    let mut options = ReminderOptions {
        max_pending_min: 1,
        stop_expire_min: 2,
        ..ReminderOptions::default()
    };
    options.events.insert("stop".into(), true);
    let mut pending = PendingReminders::default();
    for (kind, value) in [
        (AgentKind::AgentDone, "stop"),
        (AgentKind::AgentIdle, "idle"),
        (AgentKind::AgentQuestion, "question"),
        (AgentKind::AgentApproval, "approval"),
    ] {
        let mut input = event("codex", "PermissionRequest", "", "", 0);
        input.kind = kind;
        pending.register(0, &input, value, &options);
    }
    assert_eq!(
        pending
            .current(None)
            .iter()
            .map(|p| p.value)
            .collect::<Vec<_>>(),
        ["approval", "question", "idle", "stop"]
    );
    pending.changes();
    pending.tick(60000, MouseActivity::default(), &options);
    assert_eq!(pending.len(), 2);
    let changes = pending.changes();
    assert_eq!(changes.len(), 2);
    assert!(changes.iter().all(|c| c.result == "expired"));
    pending.clear("off");
    assert!(pending.is_empty());
    assert!(pending.changes().iter().all(|c| c.reason == "off"));
    let action = reminder_pattern(&Action::wave("ringing"), 20, true);
    assert_eq!(
        action.names().filter(|s| *s == "subtle_collision").count(),
        3
    );
    assert_eq!(
        action
            .steps()
            .iter()
            .map(|s| s.delay_ms.unwrap_or(0))
            .sum::<u64>(),
        360
    );
    assert!(
        reminder_pattern(&Action::wave("ringing"), 20, false)
            .sequence
            .is_none()
    );
}

#[test]
fn r09_deferred_repeat_does_not_consume_count() {
    let mut repeat = Repeater::default();
    repeat.register(
        0,
        &event("codex", "PermissionRequest", "", "", 0),
        "ring",
        &repeat_options(3),
    );
    assert!(
        repeat
            .tick(5000, true, "browser", 100, &[], true)
            .is_empty()
    );
    assert_eq!(
        repeat.tick(5000, true, "browser", 100, &[], false)[0].number,
        1
    );
    repeat.observe("codex", "s");
    assert!(
        repeat
            .tick(10000, true, "browser", 100, &[], false)
            .is_empty()
    );
}

#[test]
fn r10_queued_batches_keep_new_activation_and_ignore_old_completion() {
    let options = ReminderOptions {
        activate_delay_ms: 0,
        reaction_window_ms: 0,
        ..ReminderOptions::default()
    };
    let mut pending = PendingReminders::default();
    pending.register(
        0,
        &event("codex", "PermissionRequest", "", "", 0),
        "first",
        &options,
    );
    pending.tick(
        1,
        MouseActivity {
            last_input_ms: 1,
            activation: 1,
            activated_at_ms: 1,
        },
        &options,
    );
    let first = pending.take_due(1);
    assert_eq!(first.len(), 1);
    pending.register(
        2,
        &event("codex", "PermissionRequest", "", "", 2),
        "second",
        &options,
    );
    pending.tick(
        3,
        MouseActivity {
            last_input_ms: 3,
            activation: 2,
            activated_at_ms: 3,
        },
        &options,
    );
    assert!(pending.take_due(3).is_empty());
    pending.complete(&[first[0].id]);
    let second = pending.take_due(3);
    assert_eq!(second.len(), 1);
    assert_eq!(second[0].value, "second");
    pending.complete(&[first[0].id]);
    pending.tick(
        4,
        MouseActivity {
            last_input_ms: 4,
            activation: 3,
            activated_at_ms: 4,
        },
        &options,
    );
    assert!(pending.take_due(4).is_empty());
    pending.clear("off");
    assert!(pending.is_empty());
}

#[test]
fn s09_sequence_roundtrip_has_null_root_waveform_and_three_steps() {
    let input = json!({"sequence":[{"waveform":"knock"},{"delayMs":80},{"waveform":"ringing"}]});
    let action: Action = serde_json::from_value(input).unwrap();
    let serialized = serde_json::to_value(&action).unwrap();
    assert!(action.waveform.is_none());
    let round_trip: Action = serde_json::from_value(serialized.clone()).unwrap();
    assert!(round_trip.waveform.is_none());
    assert_eq!(serialized["sequence"].as_array().unwrap().len(), 3);
}

#[test]
fn s10_s11_profile_override_inherit_and_exact_ctrl() {
    let mut config = Config::default();
    let mut own = Profile {
        name: "Code".into(),
        r#match: Some(ProfileMatch {
            process_names: vec!["Code.exe".into()],
        }),
        ..Profile::default()
    };
    own.rules.push(Rule {
        action: Action::wave("damp_collision"),
        ..Rule::default()
    });
    config.profiles.push(own);
    let profile = config.profile("CODE.EXE");
    assert_eq!(profile.name, "Code");
    assert_eq!(
        config
            .resolve(profile, "LeftDown", 0)
            .unwrap()
            .action
            .waveform
            .as_deref(),
        Some("damp_collision")
    );
    assert_eq!(
        config.resolve(profile, "LeftUp", 0),
        config.resolve(config.default_profile(), "LeftUp", 0)
    );
    config.profiles[1].rules[0].trigger.modifiers = vec!["Ctrl".into()];
    assert!(config.resolve(&config.profiles[1], "LeftDown", 1).is_some());
    assert!(config.resolve(&config.profiles[1], "LeftDown", 3).is_none());
}
#[test]
fn s12_negative_interval_rejected() {
    let mut value = serde_json::to_value(Config::default()).unwrap();
    value["profiles"][0]["rules"][0]["minIntervalMs"] = json!(-1);
    assert!(Config::from_json(&value.to_string()).is_err());
}
#[test]
fn s24_sequence_delay_over_configured_cap_rejected() {
    let mut config = Config::default();
    config.profiles[0].sequence_max_ms = 100;
    config.profiles[0].rules[0].action =
        serde_json::from_value(json!({"sequence":[{"delayMs":250}]})).unwrap();
    assert!(config.validate().is_err());
}
