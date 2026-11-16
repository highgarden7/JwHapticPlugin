use crate::agents::{AgentMappings, AgentSettings};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::{
    collections::{BTreeMap, HashSet},
    fmt,
};

pub const CONFIG_VERSION: u32 = 6;
pub const DEFAULT_PLUGIN_URL: &str = "http://127.0.0.1:47800/";
pub const MOUSE_TRIGGERS: [&str; 13] = [
    "LeftDown",
    "LeftUp",
    "RightDown",
    "RightUp",
    "MiddleDown",
    "WheelUp",
    "WheelDown",
    "X1Down",
    "X2Down",
    "DoubleClick",
    "LongPress",
    "DragStart",
    "DragEnd",
];
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Config {
    pub version: u32,
    pub enabled: bool,
    pub plugin_base_url: String,
    pub fullscreen_auto_disable: bool,
    pub profiles: Vec<Profile>,
    pub agents: AgentSettings,
    pub agent_mappings: AgentMappings,
    #[serde(flatten)]
    pub extensions: BTreeMap<String, Value>,
}
impl Default for Config {
    fn default() -> Self {
        Self {
            version: CONFIG_VERSION,
            enabled: true,
            plugin_base_url: DEFAULT_PLUGIN_URL.into(),
            fullscreen_auto_disable: true,
            profiles: vec![Profile::with_default_rules()],
            agents: AgentSettings::default(),
            agent_mappings: AgentMappings::default(),
            extensions: BTreeMap::new(),
        }
    }
}
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Profile {
    pub name: String,
    pub r#match: Option<ProfileMatch>,
    pub inherit_default: bool,
    pub rules: Vec<Rule>,
    pub wheel: WheelSettings,
    pub long_press_ms: u64,
    pub sequence_max_ms: u64,
}
impl Default for Profile {
    fn default() -> Self {
        Self {
            name: "Default".into(),
            r#match: None,
            inherit_default: true,
            rules: Vec::new(),
            wheel: WheelSettings::default(),
            long_press_ms: 500,
            sequence_max_ms: 1500,
        }
    }
}
impl Profile {
    pub fn with_default_rules() -> Self {
        Self {
            rules: MOUSE_TRIGGERS
                .iter()
                .map(|t| Rule {
                    trigger: Trigger {
                        r#type: (*t).into(),
                        ..Trigger::default()
                    },
                    enabled: matches!(
                        *t,
                        "LeftDown" | "LeftUp" | "RightDown" | "WheelUp" | "WheelDown"
                    ),
                    action: Action::wave(if *t == "RightDown" {
                        "damp_collision"
                    } else {
                        "subtle_collision"
                    }),
                    ..Rule::default()
                })
                .collect(),
            ..Self::default()
        }
    }
}
#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct ProfileMatch {
    pub process_names: Vec<String>,
}
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct WheelSettings {
    pub window_ms: u64,
    pub slow_ticks: usize,
    pub stop_ms: u64,
    pub end_waveform: Option<String>,
}
impl Default for WheelSettings {
    fn default() -> Self {
        Self {
            window_ms: 200,
            slow_ticks: 4,
            stop_ms: 150,
            end_waveform: None,
        }
    }
}
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Trigger {
    pub r#type: String,
    pub modifiers: Vec<String>,
    pub source: String,
    pub ignore_when_foreground: bool,
}
impl Default for Trigger {
    fn default() -> Self {
        Self {
            r#type: "LeftDown".into(),
            modifiers: vec![],
            source: "any".into(),
            ignore_when_foreground: false,
        }
    }
}
impl Trigger {
    pub fn keys(&self) -> u8 {
        self.modifiers.iter().fold(0, |keys, m| {
            keys | match m.as_str() {
                "Ctrl" => 1,
                "Shift" => 2,
                "Alt" => 4,
                _ => 0,
            }
        })
    }
    pub fn key(&self) -> String {
        format!("{}:{}", self.r#type, self.keys())
    }
}
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Rule {
    pub trigger: Trigger,
    pub action: Action,
    pub enabled: bool,
    pub min_interval_ms: u64,
}
impl Default for Rule {
    fn default() -> Self {
        Self {
            trigger: Trigger::default(),
            action: Action::wave("subtle_collision"),
            enabled: true,
            min_interval_ms: 30,
        }
    }
}
#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Action {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub waveform: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub sequence: Option<Vec<Step>>,
}
#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Step {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub waveform: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub delay_ms: Option<u64>,
}
impl Action {
    pub fn wave(name: &str) -> Self {
        Self {
            waveform: Some(name.into()),
            sequence: None,
        }
    }
    pub fn steps(&self) -> Vec<Step> {
        self.sequence.clone().unwrap_or_else(|| {
            vec![Step {
                waveform: self.waveform.clone(),
                delay_ms: None,
            }]
        })
    }
    pub fn names(&self) -> impl Iterator<Item = &str> {
        self.waveform.as_deref().into_iter().chain(
            self.sequence
                .iter()
                .flatten()
                .filter_map(|s| s.waveform.as_deref()),
        )
    }
    pub fn duration_ms(&self, assumed: u64) -> u64 {
        self.steps()
            .iter()
            .map(|s| s.delay_ms.unwrap_or(assumed))
            .sum()
    }
    pub fn validate(&self, max: u64) -> Result<(), ConfigError> {
        ensure(
            self.waveform.is_some() != self.sequence.is_some(),
            "액션은 파형 또는 시퀀스 중 하나여야 합니다",
        )?;
        if let Some(steps) = &self.sequence {
            ensure(
                !steps.is_empty() && steps.len() <= 128,
                "시퀀스는 1~128단계여야 합니다",
            )?;
            let mut delay = 0u64;
            for s in steps {
                ensure(
                    s.waveform.is_some() != s.delay_ms.is_some(),
                    "단계는 파형 또는 지연 중 하나여야 합니다",
                )?;
                delay = delay.saturating_add(s.delay_ms.unwrap_or(0));
            }
            ensure(delay <= max, "시퀀스 지연 합이 상한을 넘습니다")?;
        }
        ensure(
            self.names().all(|n| !n.trim().is_empty()),
            "파형 이름을 입력하세요",
        )
    }
}
#[derive(Debug)]
pub struct ConfigError(pub String);
impl fmt::Display for ConfigError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(&self.0)
    }
}
impl std::error::Error for ConfigError {}
pub(crate) fn ensure(ok: bool, error: &str) -> Result<(), ConfigError> {
    if ok {
        Ok(())
    } else {
        Err(ConfigError(error.into()))
    }
}
pub(crate) fn range(n: u64, min: u64, max: u64, name: &str) -> Result<(), ConfigError> {
    ensure((min..=max).contains(&n), &format!("{name}: {min}~{max}"))
}
impl Config {
    pub fn default_profile(&self) -> &Profile {
        self.profiles
            .iter()
            .find(|p| p.r#match.is_none())
            .expect("validated Default")
    }
    pub fn profile(&self, process: &str) -> &Profile {
        self.profiles
            .iter()
            .find(|p| {
                p.r#match.as_ref().is_some_and(|m| {
                    m.process_names
                        .iter()
                        .any(|n| n.eq_ignore_ascii_case(process))
                })
            })
            .unwrap_or_else(|| self.default_profile())
    }
    pub fn resolve<'a>(
        &'a self,
        profile: &'a Profile,
        trigger: &str,
        keys: u8,
    ) -> Option<&'a Rule> {
        let find = |p: &'a Profile| {
            p.rules
                .iter()
                .find(|r| r.trigger.r#type == trigger && r.trigger.keys() == keys)
        };
        find(profile).or_else(|| {
            if profile.r#match.is_some() && profile.inherit_default {
                find(self.default_profile())
            } else {
                None
            }
        })
    }
    pub fn validate(&self) -> Result<(), ConfigError> {
        ensure(
            self.version == CONFIG_VERSION,
            "지원하지 않는 설정 버전입니다",
        )?;
        ensure(
            !self.plugin_base_url.trim().is_empty(),
            "pluginBaseUrl must not be empty",
        )?;
        ensure(
            !self.profiles.is_empty()
                && self.profiles.len() <= 64
                && self.profiles.iter().filter(|p| p.r#match.is_none()).count() == 1,
            "Default 프로필이 정확히 하나 필요합니다",
        )?;
        ensure(
            self.default_profile().name == "Default",
            "기본 프로필 이름은 Default여야 합니다",
        )?;
        let mut names = HashSet::new();
        let mut processes = HashSet::new();
        for p in &self.profiles {
            ensure(
                !p.name.trim().is_empty() && names.insert(p.name.to_lowercase()),
                "프로필 이름이 비었거나 중복입니다",
            )?;
            if let Some(m) = &p.r#match {
                ensure(!m.process_names.is_empty(), "프로세스 이름이 필요합니다")?;
                for n in &m.process_names {
                    ensure(
                        !n.trim().is_empty()
                            && !n.contains(['/', '\\'])
                            && processes.insert(n.to_lowercase()),
                        "프로세스는 중복되지 않는 파일 이름이어야 합니다",
                    )?;
                }
            }
            range(p.long_press_ms, 50, 10000, "길게 누르기")?;
            range(p.sequence_max_ms, 1, 10000, "시퀀스 상한")?;
            range(p.wheel.window_ms, 20, 5000, "휠 판정 창")?;
            range(p.wheel.stop_ms, 20, 5000, "휠 멈춤")?;
            range(p.wheel.slow_ticks as u64, 1, 1000, "휠 틱")?;
            ensure(
                p.wheel
                    .end_waveform
                    .as_ref()
                    .is_none_or(|n| !n.trim().is_empty()),
                "휠 끝 파형 이름이 비었습니다",
            )?;
            ensure(p.rules.len() <= 256, "규칙은 프로필마다 최대 256개입니다")?;
            let mut keys = HashSet::new();
            for r in &p.rules {
                ensure(
                    MOUSE_TRIGGERS.contains(&r.trigger.r#type.as_str())
                        && keys.insert(r.trigger.key()),
                    "마우스 트리거가 잘못됐거나 중복입니다",
                )?;
                let mut mods = HashSet::new();
                ensure(
                    r.trigger
                        .modifiers
                        .iter()
                        .all(|m| ["Ctrl", "Shift", "Alt"].contains(&m.as_str()) && mods.insert(m)),
                    "수식키가 잘못됐거나 중복입니다",
                )?;
                ensure(
                    ["any", "claude", "codex"].contains(&r.trigger.source.as_str()),
                    "잘못된 source",
                )?;
                range(r.min_interval_ms, 0, 60000, "최소 간격")?;
                r.action.validate(self.default_profile().sequence_max_ms)?;
            }
        }
        self.agents.validate()?;
        self.agent_mappings.validate()
    }
    /// Pure migration; filesystem adapters back up the original before saving.
    pub fn from_json(json: &str) -> Result<Self, ConfigError> {
        let mut value: Value =
            serde_json::from_str(json).map_err(|e| ConfigError(e.to_string()))?;
        let version = value.get("version").and_then(Value::as_u64).unwrap_or(1);
        ensure((1..=6).contains(&version), "지원하지 않는 설정 버전입니다")?;
        if version == 1 && value.get("mappings").is_some() {
            let mut config = Self {
                enabled: value
                    .get("enabled")
                    .and_then(Value::as_bool)
                    .unwrap_or(true),
                ..Self::default()
            };
            config.profiles[0].rules.clear();
            for m in value["mappings"]
                .as_array()
                .ok_or_else(|| ConfigError("mappings 배열이 필요합니다".into()))?
            {
                config.profiles[0].rules.push(Rule {
                    trigger: Trigger {
                        r#type: m["event"].as_str().unwrap_or("").into(),
                        ..Trigger::default()
                    },
                    action: Action::wave(m["waveform"].as_str().unwrap_or("")),
                    enabled: m["enabled"]
                        .as_bool()
                        .ok_or_else(|| ConfigError("enabled가 필요합니다".into()))?,
                    min_interval_ms: m["minIntervalMs"]
                        .as_u64()
                        .ok_or_else(|| ConfigError("minIntervalMs가 필요합니다".into()))?,
                });
            }
            value = serde_json::to_value(config).map_err(|e| ConfigError(e.to_string()))?;
        }
        if version <= 3 && value.get("profiles").is_some() {
            crate::agents::migrate_legacy_rules(&mut value)?;
        }
        if let Some(mappings) = value.get_mut("agentMappings") {
            for source in ["claude", "codex"] {
                if let Some(entries) = mappings.get_mut(source).and_then(Value::as_object_mut) {
                    entries.remove("raw.PostToolUse");
                    entries.remove("raw.UserPromptSubmit");
                }
            }
            if let Some(entries) = mappings
                .pointer_mut("/options/ruleOptions")
                .and_then(Value::as_object_mut)
            {
                entries.retain(|k, _| {
                    !k.ends_with(":raw.PostToolUse") && !k.ends_with(":raw.UserPromptSubmit")
                });
            }
        }
        value
            .as_object_mut()
            .ok_or_else(|| ConfigError("설정은 JSON 객체여야 합니다".into()))?
            .insert("version".into(), CONFIG_VERSION.into());
        let config: Self = serde_json::from_value(value).map_err(|e| ConfigError(e.to_string()))?;
        config.validate()?;
        Ok(config)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn defaults_extensions_and_old_rust_round_trip() {
        let mut c = Config::from_json(r#"{"version":1,"enabled":false,"future":42}"#).unwrap();
        assert_eq!(c.version, 6);
        assert!(!c.enabled);
        assert_eq!(c.profiles[0].rules.len(), 13);
        c.extensions
            .insert("futureProfiles".into(), serde_json::json!([]));
        assert_eq!(
            Config::from_json(&serde_json::to_string(&c).unwrap()).unwrap(),
            c
        );
    }
    #[test]
    fn reject_invalid_ranges_duplicates_and_actions() {
        let mut c = Config {
            version: 999,
            ..Config::default()
        };
        assert!(c.validate().is_err());
        c.version = 6;
        let duplicate = c.profiles[0].rules[0].clone();
        c.profiles[0].rules.push(duplicate);
        assert!(c.validate().is_err());
        c.profiles[0].rules.pop();
        c.plugin_base_url.clear();
        assert!(c.validate().is_err());
        assert!(Action::default().validate(1500).is_err());
        assert!(
            Action {
                waveform: None,
                sequence: Some(vec![Step {
                    waveform: None,
                    delay_ms: Some(1501)
                }])
            }
            .validate(1500)
            .is_err()
        );
    }
}
