// Included only in config_store::tests. All files are isolated temporary fixtures.
fn migrate_fixture(version: u32, mut value: serde_json::Value, verify: impl Fn(&Config)) {
    value["version"] = serde_json::json!(version);
    let original = serde_json::to_string(&value).unwrap();
    let directory = tempfile::tempdir().unwrap();
    let store = ConfigStore {
        directory: directory.path().into(),
    };
    let path = directory.path().join("config.json");
    fs::write(&path, &original).unwrap();
    let migrated = store.load().unwrap();
    assert_eq!(migrated.version, 6);
    verify(&migrated);
    let backups = || {
        fs::read_dir(directory.path())
            .unwrap()
            .map(|entry| entry.unwrap().path())
            .filter(|path| path.to_string_lossy().ends_with(".bak.json"))
            .collect::<Vec<_>>()
    };
    assert_eq!(backups().len(), 1);
    assert_eq!(fs::read_to_string(&backups()[0]).unwrap(), original);
    assert_eq!(store.load().unwrap(), migrated);
    assert_eq!(backups().len(), 1);
    fs::write(&path, &original).unwrap();
    store.load().unwrap();
    assert_eq!(backups().len(), 2);
}

#[test]
fn m09_v3_migration_preserves_mouse_source_metadata_and_backups() {
    let mut value = serde_json::to_value(Config::default()).unwrap();
    let mouse = value["profiles"][0]["rules"].clone();
    value["profiles"][0]["wheel"]["slowTicks"] = serde_json::json!(8);
    let rules = value["profiles"][0]["rules"].as_array_mut().unwrap();
    rules.extend([
        serde_json::json!({"trigger":{"type":"AgentDone","ignoreWhenForeground":true},"action":{"waveform":"completed"},"minIntervalMs":71}),
        serde_json::json!({"trigger":{"type":"AgentDone","source":"claude"},"action":{"waveform":"knock"},"minIntervalMs":99}),
        serde_json::json!({"trigger":{"type":"AgentQuestion","source":"codex"},"action":{"waveform":"ringing"},"enabled":false}),
    ]);
    value.as_object_mut().unwrap().remove("agentMappings");
    value["agents"]["foregroundProcesses"] = serde_json::json!(["Code.exe", "custom.exe"]);
    value["agents"]["activeInputSeconds"] = serde_json::json!(17);
    migrate_fixture(3, value, |config| {
        assert_eq!(
            serde_json::to_value(&config.profiles[0].rules).unwrap(),
            mouse
        );
        assert_eq!(config.profiles[0].wheel.slow_ticks, 8);
        let options = &config.agent_mappings.options;
        assert_eq!(options.rule_options["common:stop"].min_interval_ms, 71);
        assert!(options.rule_options["common:stop"].suppress_when_foreground);
        assert_eq!(options.rule_options["claude:stop"].min_interval_ms, 99);
        assert!(!options.rule_options["claude:stop"].suppress_when_foreground);
        assert_eq!(
            config.agent_mappings.claude["stop"]
                .action
                .as_ref()
                .unwrap()
                .waveform
                .as_deref(),
            Some("knock")
        );
        assert_eq!(
            config.agent_mappings.common["stop"]
                .as_ref()
                .unwrap()
                .waveform
                .as_deref(),
            Some("completed")
        );
        assert_eq!(config.agent_mappings.codex["question"].mode, "off");
        assert_eq!(options.suppress_when_foreground.active_input_seconds, 17);
        assert!(
            options
                .suppress_when_foreground
                .process_names
                .contains(&"custom.exe".into())
        );
    });
}

#[test]
fn i01_v2_migration_preserves_values_and_is_idempotent() {
    let mut value = serde_json::to_value(Config::default()).unwrap();
    value.as_object_mut().unwrap().remove("agentMappings");
    value["enabled"] = serde_json::json!(false);
    value["profiles"][0]["wheel"]["slowTicks"] = serde_json::json!(9);
    value["profiles"][0]["sequenceMaxMs"] = serde_json::json!(50);
    value["profiles"][0]["rules"][0]["minIntervalMs"] = serde_json::json!(47);
    migrate_fixture(2, value, |config| {
        assert!(!config.enabled);
        assert_eq!(config.profiles[0].wheel.slow_ticks, 9);
        assert_eq!(config.profiles[0].sequence_max_ms, 50);
        assert_eq!(config.profiles[0].rules[0].min_interval_ms, 47);
        assert!(
            config.profiles[0]
                .rules
                .iter()
                .all(|r| !r.trigger.r#type.starts_with("Agent"))
        );
        assert_eq!(config.agent_mappings.common.len(), 5);
        assert_eq!(
            config.agent_mappings.common["stop"]
                .as_ref()
                .unwrap()
                .waveform
                .as_deref(),
            Some("damp_state_change")
        );
    });
}

#[test]
fn a05_v4_migration_preserves_mapping_and_adds_duck_repeat_defaults() {
    let mut value = serde_json::to_value(Config::default()).unwrap();
    let profiles = value["profiles"].clone();
    value["agentMappings"]["claude"]["stop"] =
        serde_json::json!({"mode":"custom","action":{"waveform":"knock"}});
    let options = value["agentMappings"]["options"].as_object_mut().unwrap();
    options.remove("ducking");
    options.remove("repeat");
    migrate_fixture(4, value, |config| {
        assert_eq!(serde_json::to_value(&config.profiles).unwrap(), profiles);
        assert_eq!(
            config.agent_mappings.claude["stop"]
                .action
                .as_ref()
                .unwrap()
                .waveform
                .as_deref(),
            Some("knock")
        );
        assert!(config.agent_mappings.options.ducking.enabled);
        assert!(
            config
                .agent_mappings
                .options
                .repeat
                .values()
                .all(|r| !r.enabled)
        );
        let mut invalid = serde_json::to_value(config).unwrap();
        invalid["agentMappings"]["options"]["ducking"]["preGapMs"] = serde_json::json!(-1);
        assert!(Config::from_json(&invalid.to_string()).is_err());
    });
}

#[test]
fn r11_v5_migration_removes_reserved_raw_and_keeps_mouse_backup() {
    let mut value = serde_json::to_value(Config::default()).unwrap();
    let profiles = value["profiles"].clone();
    value["agentMappings"]["codex"]["raw.PostToolUse"] =
        serde_json::json!({"mode":"custom","action":{"waveform":"knock"}});
    value["agentMappings"]["options"]
        .as_object_mut()
        .unwrap()
        .remove("reminder");
    migrate_fixture(5, value, |config| {
        assert_eq!(serde_json::to_value(&config.profiles).unwrap(), profiles);
        assert!(!config.agent_mappings.codex.contains_key("raw.PostToolUse"));
        assert!(config.agent_mappings.options.reminder.enabled);
        let mut invalid = config.clone();
        invalid.agent_mappings.options.reminder.idle_sec = 0;
        assert!(invalid.validate().is_err());
    });
}

#[test]
fn s07_s08_v1_mouse_values_backup_and_idempotence() {
    migrate_fixture(
        1,
        serde_json::json!({"enabled":false,"mappings":[{"event":"LeftDown","waveform":"subtle_collision","enabled":true,"minIntervalMs":42}]}),
        |config| {
            assert!(!config.enabled);
            assert_eq!(config.profiles[0].rules[0].min_interval_ms, 42);
        },
    );
}
