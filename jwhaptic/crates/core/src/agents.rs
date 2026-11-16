use crate::config::{Action, ConfigError, Rule, Step, ensure, range};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::collections::{BTreeMap, HashMap, HashSet};

macro_rules! model {
    ($name:ident { $($field:ident : $ty:ty = $value:expr),* $(,)? }) => {
        #[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
        #[serde(default, rename_all = "camelCase")]
        pub struct $name { $(pub $field: $ty),* }
        impl Default for $name { fn default() -> Self { Self { $($field: $value),* } } }
    };
}
model!(AgentSettings { codex_question_detection: String = "auto".into(), question_endings: Vec<String> = ["할까요?", "할까요", "인가요", "인가요?", "주세요", "주시겠어요", "하시겠습니까", "할래요"].map(String::from).to_vec() });
model!(Suppression { enabled: bool = false, process_names: Vec<String> = vec!["Code.exe".into(), "WindowsTerminal.exe".into()], active_input_seconds: u64 = 10 });
model!(DedupeOptions {
    enabled: bool = true,
    attention_ms: u64 = 1500,
    codex_question_ms: u64 = 3000
});
model!(Ducking {
    enabled: bool = true,
    pre_gap_ms: u64 = 150,
    tail_ms: u64 = 600,
    waveform_assumed_ms: u64 = 250
});
model!(RepeatOptions {
    enabled: bool = false,
    interval_sec: u64 = 20,
    max_repeats: u32 = 3
});
model!(LegacyOptions {
    min_interval_ms: u64 = 300,
    suppress_when_foreground: bool = false
});
model!(ReminderOptions { enabled: bool = true, idle_sec: u64 = 20, activate_move_px: u64 = 15, activate_delay_ms: u64 = 400, reaction_window_ms: u64 = 2000, count_ticks: bool = true, max_pending_min: u64 = 30, stop_expire_min: u64 = 10, events: BTreeMap<String, bool> = NORMALIZED.map(|(k,_)| (k.into(), matches!(k, "approval" | "question" | "idle"))).into_iter().collect() });
model!(AgentOptions { suppress_when_foreground: Suppression = Suppression::default(), dedupe: DedupeOptions = DedupeOptions::default(), ducking: Ducking = Ducking::default(), reminder: ReminderOptions = ReminderOptions::default(), repeat: BTreeMap<String, RepeatOptions> = ["approval", "question"].map(|k| (k.into(), RepeatOptions::default())).into_iter().collect(), rule_options: BTreeMap<String, LegacyOptions> = BTreeMap::new() });
model!(Condition {
    cwd_contains: String = String::new(),
    action: Action = Action::default()
});
model!(AgentEntry { mode: String = "inherit".into(), action: Option<Action> = None, conditions: Vec<Condition> = vec![] });
model!(AgentMappings { common: BTreeMap<String, Option<Action>> = default_common(), claude: BTreeMap<String, AgentEntry> = BTreeMap::new(), codex: BTreeMap<String, AgentEntry> = BTreeMap::new(), options: AgentOptions = AgentOptions::default() });

pub const NORMALIZED: [(&str, &str); 5] = [
    ("approval", "승인 대기"),
    ("question", "질문"),
    ("stop", "응답 종료"),
    ("idle", "입력 대기"),
    ("subagentStop", "서브에이전트 완료"),
];
pub const CLAUDE_RAW: [&str; 27] = [
    "SessionStart",
    "Setup",
    "UserPromptExpansion",
    "PermissionRequest",
    "PermissionDenied",
    "PostToolUseFailure",
    "PostToolBatch",
    "MessageDisplay",
    "SubagentStart",
    "TaskCreated",
    "TaskCompleted",
    "StopFailure",
    "TeammateIdle",
    "InstructionsLoaded",
    "ConfigChange",
    "CwdChanged",
    "DirectoryAdded",
    "FileChanged",
    "WorktreeCreate",
    "WorktreeRemove",
    "PreCompact",
    "PostCompact",
    "PreModelSwitch",
    "PostModelSwitch",
    "Elicitation",
    "ElicitationResult",
    "SessionEnd",
];
pub const CODEX_RAW: [&str; 9] = [
    "SessionStart",
    "SessionEnd",
    "PreCompact",
    "PostCompact",
    "SubagentStart",
    "SubagentStop",
    "PreModelRequest",
    "PostModelRequest",
    "Interrupt",
];
pub fn normalized(key: &str) -> bool {
    NORMALIZED.iter().any(|(k, _)| *k == key)
}
pub fn known(key: &str) -> bool {
    normalized(key)
        || key
            .strip_prefix("raw.")
            .is_some_and(|n| CLAUDE_RAW.contains(&n) || CODEX_RAW.contains(&n))
}
pub fn supported(source: &str, key: &str) -> bool {
    if !["claude", "codex"].contains(&source) {
        return false;
    }
    if normalized(key) {
        return source == "claude" || !matches!(key, "idle" | "subagentStop");
    }
    key.strip_prefix("raw.").is_some_and(|n| {
        !matches!(n, "FileChanged" | "WorktreeCreate")
            && if source == "claude" {
                CLAUDE_RAW.contains(&n)
            } else {
                CODEX_RAW.contains(&n)
            }
    })
}
pub fn default_common() -> BTreeMap<String, Option<Action>> {
    [
        ("approval".into(), Some(Action::wave("ringing"))),
        (
            "question".into(),
            Some(Action {
                waveform: None,
                sequence: Some(vec![
                    Step {
                        waveform: Some("knock".into()),
                        delay_ms: None,
                    },
                    Step {
                        waveform: None,
                        delay_ms: Some(120),
                    },
                    Step {
                        waveform: Some("knock".into()),
                        delay_ms: None,
                    },
                ]),
            }),
        ),
        ("stop".into(), Some(Action::wave("damp_state_change"))),
        ("idle".into(), Some(Action::wave("knock"))),
        ("subagentStop".into(), None),
    ]
    .into_iter()
    .collect()
}
impl AgentSettings {
    pub fn validate(&self) -> Result<(), ConfigError> {
        ensure(
            ["auto", "tool", "heuristic", "off"].contains(&self.codex_question_detection.as_str()),
            "잘못된 Codex 질문 감지 모드",
        )?;
        ensure(
            self.question_endings.len() <= 100
                && self
                    .question_endings
                    .iter()
                    .all(|s| !s.trim().is_empty() && s.encode_utf16().count() <= 100),
            "질문 어미는 비어 있지 않은 100자 이하, 최대 100개입니다",
        )
    }
}
impl AgentMappings {
    pub fn source(&self, source: &str) -> &BTreeMap<String, AgentEntry> {
        if source == "claude" {
            &self.claude
        } else {
            &self.codex
        }
    }
    pub fn validate(&self) -> Result<(), ConfigError> {
        ensure(
            self.common.keys().all(|k| normalized(k)),
            "공통에는 정규화 이벤트만 사용할 수 있습니다",
        )?;
        for action in self.common.values().flatten() {
            action.validate(10000)?;
        }
        for entry in self.claude.iter().chain(&self.codex) {
            let (key, e) = entry;
            ensure(
                known(key)
                    && ["inherit", "custom", "off"].contains(&e.mode.as_str())
                    && e.conditions.len() <= 64
                    && (e.mode != "custom" || e.action.is_some()),
                "잘못된 에이전트 매핑",
            )?;
            if let Some(a) = &e.action {
                a.validate(10000)?;
            }
            for c in &e.conditions {
                ensure(
                    !c.cwd_contains.trim().is_empty()
                        && c.cwd_contains.encode_utf16().count() <= 512,
                    "프로젝트 조건은 비어 있지 않은 512자 이하 문자열입니다",
                )?;
                c.action.validate(10000)?;
            }
        }
        let o = &self.options;
        let s = &o.suppress_when_foreground;
        let d = &o.ducking;
        let r = &o.reminder;
        range(s.active_input_seconds, 0, 3600, "입력 후 억제")?;
        ensure(
            s.process_names.iter().all(|n| !n.trim().is_empty()),
            "전경 프로세스 이름이 비었습니다",
        )?;
        range(o.dedupe.attention_ms, 0, 60000, "중복 억제")?;
        range(o.dedupe.codex_question_ms, 0, 60000, "Codex 중복 억제")?;
        range(d.pre_gap_ms, 0, 10000, "앞 공백")?;
        range(d.tail_ms, 0, 60000, "뒤 정지")?;
        range(d.waveform_assumed_ms, 1, 10000, "파형 가정 길이")?;
        for (k, r) in &o.repeat {
            ensure(
                matches!(k.as_str(), "approval" | "question"),
                "반복은 승인/질문만 지원합니다",
            )?;
            range(r.interval_sec, 1, 3600, "반복 간격")?;
            range(r.max_repeats as u64, 1, 100, "반복 횟수")?;
        }
        ensure(o.rule_options.len() <= 512, "개별 옵션이 너무 많습니다")?;
        for (k, v) in &o.rule_options {
            ensure(
                k.split_once(':')
                    .is_some_and(|(s, e)| ["common", "claude", "codex"].contains(&s) && known(e)),
                "잘못된 개별 옵션 키",
            )?;
            range(v.min_interval_ms, 0, 60000, "에이전트 최소 간격")?;
        }
        range(r.idle_sec, 1, 3600, "유휴 시간")?;
        range(r.activate_move_px, 1, 1000, "활성화 이동")?;
        range(r.activate_delay_ms, 0, 10000, "활성화 지연")?;
        range(r.reaction_window_ms, 0, 60000, "반응 감지")?;
        range(r.max_pending_min, 1, 1440, "대기 만료")?;
        range(r.stop_expire_min, 1, 1440, "기타 만료")?;
        ensure(
            r.events.keys().all(|k| normalized(k)),
            "잘못된 리마인드 이벤트",
        )
    }
    pub fn resolve(&self, event: &AgentEvent) -> Resolved {
        let key = event.key();
        let disabled = |origin: &str| Resolved {
            key: key.clone(),
            action: None,
            origin: origin.into(),
            interval_ms: 300,
            suppress: false,
        };
        if !supported(&event.source, &key) {
            return disabled("지원 안 함");
        }
        let entry = self.source(&event.source).get(&key);
        if entry.is_some_and(|e| e.mode == "off") || entry.is_none() && key.starts_with("raw.") {
            return disabled("끄기");
        }
        let custom = entry.is_some_and(|e| e.mode == "custom");
        let metadata = (if custom {
            self.options
                .rule_options
                .get(&format!("{}:{key}", event.source))
        } else {
            None
        })
        .or_else(|| self.options.rule_options.get(&format!("common:{key}")))
        .cloned()
        .unwrap_or_default();
        let condition = entry.and_then(|e| {
            e.conditions.iter().find(|c| {
                event
                    .cwd
                    .to_lowercase()
                    .contains(&c.cwd_contains.to_lowercase())
            })
        });
        let (action, origin) = if let Some(c) = condition {
            (Some(c.action.clone()), format!("조건: {}", c.cwd_contains))
        } else if custom {
            (entry.and_then(|e| e.action.clone()), "직접".into())
        } else {
            (self.common.get(&key).cloned().flatten(), "공통".into())
        };
        Resolved {
            key,
            action,
            origin,
            interval_ms: metadata.min_interval_ms,
            suppress: metadata.suppress_when_foreground
                || self.options.suppress_when_foreground.enabled,
        }
    }
}
#[derive(Clone, Debug)]
pub struct Resolved {
    pub key: String,
    pub action: Option<Action>,
    pub origin: String,
    pub interval_ms: u64,
    pub suppress: bool,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub enum AgentKind {
    AgentDone,
    AgentQuestion,
    AgentApproval,
    AgentIdle,
    AgentSubagentDone,
    Raw,
    CancelSignal,
    Unknown,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AgentEvent {
    pub kind: AgentKind,
    pub source: String,
    pub session_id: String,
    pub cwd: String,
    pub project: String,
    pub hook_event_name: String,
    pub tool_name: String,
    pub at_ms: u64,
    pub reason: String,
}
impl AgentEvent {
    pub fn key(&self) -> String {
        match self.kind {
            AgentKind::AgentDone => "stop".into(),
            AgentKind::AgentQuestion => "question".into(),
            AgentKind::AgentApproval => "approval".into(),
            AgentKind::AgentIdle => "idle".into(),
            AgentKind::AgentSubagentDone => "subagentStop".into(),
            AgentKind::Raw => format!("raw.{}", self.hook_event_name),
            AgentKind::CancelSignal => "CancelSignal".into(),
            AgentKind::Unknown => "Unknown".into(),
        }
    }
    pub fn identity(&self) -> String {
        format!("{}:{}", self.source, self.session_id)
    }
    pub fn attention(&self) -> bool {
        matches!(
            self.kind,
            AgentKind::AgentQuestion | AgentKind::AgentApproval
        )
    }
}
pub fn text<'a>(v: &'a Value, name: &str) -> &'a str {
    v.get(name).and_then(Value::as_str).unwrap_or("")
}
pub fn question_tool(name: &str) -> bool {
    let suffix = name.rsplit("__").next().unwrap_or(name);
    matches!(suffix, "request_user_input" | "request_user_input_async")
}
pub fn is_question(text: &str, endings: &[String]) -> bool {
    let mut fence: Option<(char, usize)> = None;
    let mut last = "";
    for original in text.lines() {
        let line = original.trim();
        let marker = line
            .chars()
            .next()
            .filter(|c| matches!(c, '`' | '~'))
            .map(|c| (c, line.chars().take_while(|n| *n == c).count()))
            .filter(|(_, n)| *n >= 3);
        if let Some((character, len)) = fence {
            if marker.is_some_and(|(c, n)| c == character && n >= len) {
                fence = None;
            }
            continue;
        }
        if let Some(marker) = marker {
            fence = Some(marker);
            continue;
        }
        if original.starts_with("    ") || original.starts_with('\t') || line.is_empty() {
            continue;
        }
        last = line;
    }
    !last.is_empty()
        && (last.ends_with(['?', '？'])
            || endings
                .iter()
                .any(|e| last.to_lowercase().ends_with(&e.to_lowercase())))
}
pub fn classify(
    source: &str,
    json: &str,
    at_ms: u64,
    settings: &AgentSettings,
    observed: bool,
    transcript: &str,
) -> Result<AgentEvent, serde_json::Error> {
    let v: Value = serde_json::from_str(json)?;
    // Requiring an object keeps malformed arrays out of the event path.
    let _: &serde_json::Map<String, Value> = v.as_object().ok_or_else(|| {
        <serde_json::Error as serde::de::Error>::custom("hook payload must be an object")
    })?;
    let hook = text(&v, "hook_event_name");
    let tool = text(&v, "tool_name");
    let message = text(&v, "last_assistant_message");
    let mut reason = String::new();
    let mut question = || {
        let m = if source == "claude" && message.is_empty() {
            transcript
        } else {
            message
        };
        let yes = is_question(m, &settings.question_endings);
        if yes {
            reason = "질문 휴리스틱: 마지막 비코드 줄의 물음표/설정 어미".into();
        }
        yes
    };
    let kind = if matches!(hook, "PostToolUse" | "UserPromptSubmit")
        && ["claude", "codex"].contains(&source)
    {
        AgentKind::CancelSignal
    } else if source == "claude" {
        match hook {
            "Notification" => match text(&v, "notification_type") {
                "permission_prompt" => AgentKind::AgentApproval,
                "idle_prompt" => AgentKind::AgentIdle,
                _ => AgentKind::Unknown,
            },
            "PreToolUse" if tool == "AskUserQuestion" => AgentKind::AgentQuestion,
            "Stop" => {
                if question() {
                    AgentKind::AgentQuestion
                } else {
                    AgentKind::AgentDone
                }
            }
            "SubagentStop" => AgentKind::AgentSubagentDone,
            n if CLAUDE_RAW.contains(&n) => AgentKind::Raw,
            _ => AgentKind::Unknown,
        }
    } else if source == "codex" {
        match hook {
            "PermissionRequest" => AgentKind::AgentApproval,
            "PreToolUse"
                if question_tool(tool)
                    && matches!(settings.codex_question_detection.as_str(), "auto" | "tool") =>
            {
                AgentKind::AgentQuestion
            }
            "Stop" => {
                if (settings.codex_question_detection == "heuristic"
                    || settings.codex_question_detection == "auto" && !observed)
                    && question()
                {
                    AgentKind::AgentQuestion
                } else {
                    AgentKind::AgentDone
                }
            }
            n if CODEX_RAW.contains(&n) => AgentKind::Raw,
            _ => AgentKind::Unknown,
        }
    } else {
        AgentKind::Unknown
    };
    if kind == AgentKind::AgentQuestion && hook == "PreToolUse" {
        reason = format!("질문 도구: {tool}");
    }
    let cwd = text(&v, "cwd").to_string();
    let project = cwd
        .replace('\\', "/")
        .trim_end_matches('/')
        .rsplit('/')
        .next()
        .unwrap_or("")
        .to_string();
    Ok(AgentEvent {
        kind,
        source: source.into(),
        session_id: text(&v, "session_id").into(),
        cwd,
        project,
        hook_event_name: hook.into(),
        tool_name: tool.into(),
        at_ms,
        reason,
    })
}
pub fn last_assistant_jsonl(jsonl: &str) -> String {
    let mut last = String::new();
    for line in jsonl.lines() {
        let Ok(v) = serde_json::from_str::<Value>(line) else {
            continue;
        };
        if text(&v, "type") != "assistant" {
            continue;
        }
        let content = &v["message"]["content"];
        let value = if let Some(s) = content.as_str() {
            s.to_string()
        } else {
            content
                .as_array()
                .map(|a| {
                    a.iter()
                        .filter(|v| text(v, "type") == "text")
                        .map(|v| text(v, "text"))
                        .collect::<Vec<_>>()
                        .join("\n")
                })
                .unwrap_or_default()
        };
        if !value.trim().is_empty() {
            last = value;
        }
    }
    last
}
#[derive(Default)]
pub struct DuplicateFilter {
    state: HashMap<String, (Option<u64>, Option<u64>)>,
}
impl DuplicateFilter {
    pub fn drop_event(&mut self, e: &AgentEvent, o: &DedupeOptions) -> bool {
        if !o.enabled {
            self.state.clear();
            return false;
        }
        if e.session_id.is_empty() {
            return false;
        }
        self.state.retain(|_, (a, _)| {
            a.is_some_and(|t| {
                e.at_ms.saturating_sub(t) <= o.attention_ms.max(o.codex_question_ms) + 1000
            })
        });
        if self.state.len() >= 4096 && !self.state.contains_key(&e.identity()) {
            self.state.clear();
        }
        let state = self.state.entry(e.identity()).or_default();
        if e.attention() {
            state.0 = Some(e.at_ms);
            if e.kind == AgentKind::AgentQuestion {
                state.1 = Some(e.at_ms);
            }
            return false;
        }
        let within = |at: Option<u64>, window: u64| {
            window > 0 && at.is_some_and(|at| e.at_ms >= at && e.at_ms - at <= window)
        };
        e.kind == AgentKind::AgentDone
            && (within(state.0, o.attention_ms)
                || e.source == "codex" && within(state.1, o.codex_question_ms))
    }
}

pub fn migrate_legacy_rules(root: &mut Value) -> Result<(), ConfigError> {
    let mut mappings = AgentMappings::default();
    if let Some(names) = root.pointer("/agents/foregroundProcesses") {
        mappings.options.suppress_when_foreground.process_names =
            serde_json::from_value(names.clone()).map_err(|e| ConfigError(e.to_string()))?;
    }
    if let Some(seconds) = root
        .pointer("/agents/activeInputSeconds")
        .and_then(Value::as_u64)
    {
        mappings
            .options
            .suppress_when_foreground
            .active_input_seconds = seconds;
    }
    if let Some(profiles) = root.get_mut("profiles").and_then(Value::as_array_mut) {
        for p in profiles {
            let is_default = p.get("match").is_none_or(Value::is_null);
            let mut seen = HashSet::new();
            if let Some(rules) = p.get_mut("rules").and_then(Value::as_array_mut) {
                for r in rules
                    .iter()
                    .filter(|r| text(&r["trigger"], "type").starts_with("Agent"))
                {
                    let rule: Rule = serde_json::from_value(r.clone())
                        .map_err(|e| ConfigError(e.to_string()))?;
                    ensure(
                        is_default && rule.trigger.modifiers.is_empty(),
                        "이전 에이전트 규칙은 Default에 수식키 없이 있어야 합니다",
                    )?;
                    let key = match rule.trigger.r#type.as_str() {
                        "AgentDone" => "stop",
                        "AgentQuestion" => "question",
                        "AgentApproval" => "approval",
                        "AgentIdle" => "idle",
                        "AgentSubagentDone" => "subagentStop",
                        _ => return Err(ConfigError("잘못된 이전 에이전트 트리거".into())),
                    };
                    let source = match rule.trigger.source.as_str() {
                        "any" => "common",
                        "claude" => "claude",
                        "codex" => "codex",
                        _ => return Err(ConfigError("잘못된 source".into())),
                    };
                    ensure(seen.insert(format!("{source}:{key}")), "중복 에이전트 규칙")?;
                    rule.action.validate(10000)?;
                    range(rule.min_interval_ms, 0, 60000, "이전 간격")?;
                    if source == "common" {
                        mappings
                            .common
                            .insert(key.into(), rule.enabled.then_some(rule.action));
                    } else {
                        let entry = AgentEntry {
                            mode: if rule.enabled {
                                "custom".into()
                            } else {
                                "off".into()
                            },
                            action: Some(rule.action),
                            conditions: vec![],
                        };
                        if source == "claude" {
                            mappings.claude.insert(key.into(), entry);
                        } else {
                            mappings.codex.insert(key.into(), entry);
                        }
                    }
                    mappings.options.rule_options.insert(
                        format!("{source}:{key}"),
                        LegacyOptions {
                            min_interval_ms: rule.min_interval_ms,
                            suppress_when_foreground: rule.trigger.ignore_when_foreground,
                        },
                    );
                }
                rules.retain(|r| !text(&r["trigger"], "type").starts_with("Agent"));
            }
        }
    }
    if root.get("agentMappings").is_none() {
        root.as_object_mut()
            .ok_or_else(|| ConfigError("JSON 객체 필요".into()))?
            .insert(
                "agentMappings".into(),
                serde_json::to_value(mappings).map_err(|e| ConfigError(e.to_string()))?,
            );
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    fn event(source: &str, hook: &str, tool: &str, message: &str) -> AgentEvent {
        classify(source, &serde_json::json!({"hook_event_name":hook,"tool_name":tool,"last_assistant_message":message,"cwd":"C:/한글 project","session_id":"s"}).to_string(),0,&AgentSettings::default(),false,"").unwrap()
    }
    #[test]
    fn documented_events_and_cancel_signals() {
        for source in ["claude", "codex"] {
            for hook in ["PostToolUse", "UserPromptSubmit"] {
                assert_eq!(event(source, hook, "", "?").kind, AgentKind::CancelSignal);
            }
        }
        assert_eq!(
            event("claude", "PreToolUse", "AskUserQuestion", "").kind,
            AgentKind::AgentQuestion
        );
        assert_eq!(
            event(
                "codex",
                "PreToolUse",
                "functions__request_user_input_async",
                ""
            )
            .kind,
            AgentKind::AgentQuestion
        );
        assert_eq!(
            event("codex", "PermissionRequest", "Bash", "").kind,
            AgentKind::AgentApproval
        );
        assert_eq!(
            event("claude", "Stop", "", "Continue?").kind,
            AgentKind::AgentQuestion
        );
        assert_eq!(
            event("claude", "Stop", "", "Done.").kind,
            AgentKind::AgentDone
        );
        assert_eq!(
            event("codex", "SubagentStop", "", "").key(),
            "raw.SubagentStop"
        );
        assert_eq!(
            event("claude", "SubagentStop", "", "").kind,
            AgentKind::AgentSubagentDone
        );
        assert!(!question_tool("not_request_user_input"));
        assert!(!question_tool("request_user_input_extra"));
        assert!(question_tool("request_user_input"));
    }
    #[test]
    fn last_non_code_line_heuristic() {
        for (text, expected) in [
            ("Question?\n\n", true),
            ("진행할까요", true),
            ("맞는 것인가요", true),
            ("확인해 주세요", true),
            ("Continue？", true),
            ("Question?\nFinished.", false),
            ("Done\n```csharp\nQuestion?\n```", false),
            ("Question?\n```\nignored\n```", true),
            ("Done\n~~~\nQuestion?\n~~~", false),
            ("Done\n    Question?", false),
            ("```\nQuestion?", false),
            ("", false),
        ] {
            assert_eq!(
                is_question(text, &AgentSettings::default().question_endings),
                expected,
                "{text}"
            );
        }
    }
    #[test]
    fn detection_modes_and_transcript_fallback() {
        let json = r#"{"hook_event_name":"Stop","last_assistant_message":"Continue?"}"#;
        for (mode, seen, kind) in [
            ("auto", false, AgentKind::AgentQuestion),
            ("auto", true, AgentKind::AgentDone),
            ("tool", false, AgentKind::AgentDone),
            ("heuristic", true, AgentKind::AgentQuestion),
            ("off", false, AgentKind::AgentDone),
        ] {
            let s = AgentSettings {
                codex_question_detection: mode.into(),
                ..AgentSettings::default()
            };
            assert_eq!(classify("codex", json, 0, &s, seen, "").unwrap().kind, kind);
        }
        assert_eq!(
            classify(
                "claude",
                r#"{"hook_event_name":"Stop"}"#,
                0,
                &AgentSettings::default(),
                false,
                "Continue?"
            )
            .unwrap()
            .kind,
            AgentKind::AgentQuestion
        );
        assert_eq!(
            last_assistant_jsonl(
                "{bad\n{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Continue?\"}]}}"
            ),
            "Continue?"
        );
        assert!(classify("claude", "[]", 0, &AgentSettings::default(), false, "").is_err());
    }
    #[test]
    fn per_source_mapping_conditions_and_off() {
        let mut m = AgentMappings::default();
        let mut e = event("claude", "Stop", "", "Done");
        e.cwd = "C:/STAYG-pms".into();
        m.common.insert("stop".into(), None);
        m.claude.insert(
            "stop".into(),
            AgentEntry {
                conditions: vec![
                    Condition {
                        cwd_contains: "stayg".into(),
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
        assert_eq!(
            m.resolve(&e).action.unwrap().waveform.as_deref(),
            Some("knock")
        );
        m.claude.get_mut("stop").unwrap().mode = "off".into();
        assert!(m.resolve(&e).action.is_none());
        assert!(!supported("codex", "idle"));
        assert!(!supported("claude", "raw.WorktreeCreate"));
    }
    #[test]
    fn v3_rules_migrate_source_actions_off_and_legacy_options() {
        let config = crate::config::Config::from_json(r#"{
          "version":3,"profiles":[{"name":"Default","match":null,"rules":[
            {"trigger":{"type":"LeftDown"},"action":{"waveform":"subtle_collision"}},
            {"trigger":{"type":"AgentDone","source":"any"},"action":{"waveform":"completed"},"minIntervalMs":55},
            {"trigger":{"type":"AgentApproval","source":"codex","ignoreWhenForeground":true},"action":{"waveform":"ringing"}},
            {"trigger":{"type":"AgentQuestion","source":"claude"},"action":{"waveform":"knock"},"enabled":false}
          ]}]}"#).unwrap();
        assert_eq!(config.version, 6);
        assert_eq!(config.profiles[0].rules.len(), 1);
        let m = config.agent_mappings;
        assert_eq!(
            m.common["stop"].as_ref().unwrap().waveform.as_deref(),
            Some("completed")
        );
        assert_eq!(m.codex["approval"].mode, "custom");
        assert_eq!(m.claude["question"].mode, "off");
        assert_eq!(m.options.rule_options["common:stop"].min_interval_ms, 55);
        assert!(m.options.rule_options["codex:approval"].suppress_when_foreground);
    }
    #[test]
    fn dedupe_windows_sources_sessions_and_disable() {
        let mut d = DuplicateFilter::default();
        let mut q = event("codex", "PreToolUse", "request_user_input", "");
        let mut o = DedupeOptions::default();
        assert!(!d.drop_event(&q, &o));
        q.kind = AgentKind::AgentApproval;
        q.at_ms = 1000;
        d.drop_event(&q, &o);
        q.kind = AgentKind::AgentDone;
        q.at_ms = 2800;
        assert!(d.drop_event(&q, &o));
        q.at_ms = 3100;
        assert!(!d.drop_event(&q, &o));
        q.session_id = "other".into();
        assert!(!d.drop_event(&q, &o));
        o.enabled = false;
        assert!(!d.drop_event(&q, &o));
    }
}
