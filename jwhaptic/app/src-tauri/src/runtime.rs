//! IO orchestration. Native callbacks only write InputBuffer; this loop owns
//! gesture/notification state and never awaits waveform sequences inline.
#[cfg(not(test))]
use jwhaptic_agent::hook_server;
use jwhaptic_agent::hook_server::Payload;
use jwhaptic_core::{
    agents::*,
    config::{Action, Config, Step},
    rules::{Gestures, Triggered, Wheel},
    scheduling::*,
};
#[cfg(not(test))]
use jwhaptic_platform as platform;
use jwhaptic_platform::{Foreground, InputBuffer};
#[cfg(test)]
mod platform {
    pub use jwhaptic_platform::*;
    // Keep the production epoch contract while allowing Tokio's test clock to advance.
    pub fn now_ms() -> u64 {
        static EPOCH: std::sync::OnceLock<std::time::Instant> = std::sync::OnceLock::new();
        tokio::time::Instant::now()
            .into_std()
            .saturating_duration_since(
                *EPOCH.get_or_init(|| {
                    std::time::Instant::now() - std::time::Duration::from_secs(86400)
                }),
            )
            .as_millis() as u64
    }
}
#[cfg(test)]
mod tauri {
    pub mod async_runtime {
        // Pipeline tasks share the caller's injected Tokio clock in unit tests.
        pub use tokio::{spawn, task::spawn_blocking};
    }
}
#[cfg(test)]
mod hook_server {
    use super::*;
    pub async fn serve(
        _: u16,
        clock: fn() -> u64,
        tx: mpsc::Sender<Payload>,
        shutdown: watch::Receiver<bool>,
        status: watch::Sender<String>,
    ) {
        // Unit tests use isolated loopback ports, including through RuntimeService::start.
        let reservation = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
        let port = reservation.local_addr().unwrap().port();
        drop(reservation);
        jwhaptic_agent::hook_server::serve(port, clock, tx, shutdown, status).await;
    }
}
use jwhaptic_plugin::{PluginService, PluginStatus};
use serde::{Deserialize, Serialize};
use std::{
    collections::{BTreeMap, HashMap, VecDeque},
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, AtomicU64, Ordering},
    },
    time::Duration,
};
use tokio::{
    sync::{mpsc, watch},
    task::JoinHandle,
};
use tokio_util::sync::CancellationToken;

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct EventResult {
    pub id: u64,
    pub time: String,
    pub at_ms: u64,
    pub result: String,
    pub source: String,
    pub event: String,
    pub waveform: String,
    pub latency_ms: Option<f64>,
    pub profile: String,
    pub project: String,
    pub session_id: String,
    pub hook_event_name: String,
    pub tool_name: String,
    pub applied_mapping: String,
    pub classification: String,
    pub reason: String,
    pub repeat: String,
    pub receipt_id: Option<u64>,
}
#[derive(Clone, Debug, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SourceStatus {
    pub last_received: Option<String>,
    pub event: String,
    pub project: String,
}
#[derive(Clone, Debug, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RuntimeSnapshot {
    pub revision: u64,
    pub input_state: String,
    pub active_profile: String,
    pub foreground: Foreground,
    pub inherit_default: bool,
    pub ducked: bool,
    pub pending_count: usize,
    pub average_ms: f64,
    pub maximum_ms: f64,
    pub samples: usize,
    pub dropped: u64,
    pub latencies: Vec<f64>,
    pub recent: Vec<EventResult>,
    pub sources: BTreeMap<String, SourceStatus>,
    pub server_state: String,
    pub codex_tool_observed: bool,
}
struct Telemetry {
    snapshot: RuntimeSnapshot,
    next_id: u64,
    latencies: VecDeque<f64>,
    events: VecDeque<EventResult>,
    receipts: BTreeMap<u64, String>,
    raw_size: usize,
    next_receipt: u64,
}
impl Telemetry {
    fn new() -> Self {
        Self {
            snapshot: RuntimeSnapshot {
                revision: 1,
                ..RuntimeSnapshot::default()
            },
            next_id: 0,
            latencies: VecDeque::new(),
            events: VecDeque::new(),
            receipts: BTreeMap::new(),
            raw_size: 0,
            next_receipt: 0,
        }
    }
    fn receipt(&mut self, json: String) -> u64 {
        self.next_receipt += 1;
        self.raw_size += json.encode_utf16().count();
        self.receipts.insert(self.next_receipt, json);
        while self.receipts.len() > 500 || self.raw_size > 4 * 1024 * 1024 {
            if let Some((_, s)) = self.receipts.pop_first() {
                self.raw_size -= s.encode_utf16().count();
            } else {
                break;
            }
        }
        self.next_receipt
    }
    fn record(
        &mut self,
        meta: &Meta,
        waveform: &str,
        latency: Option<f64>,
        result: &str,
        reason: &str,
    ) {
        self.next_id += 1;
        let e = meta.agent.as_ref();
        let event = EventResult {
            id: self.next_id,
            time: chrono::Local::now().format("%H:%M:%S%.3f").to_string(),
            at_ms: platform::now_ms(),
            result: result.into(),
            source: e
                .map(|e| e.source.clone())
                .unwrap_or_else(|| "mouse".into()),
            event: meta.trigger.clone(),
            waveform: waveform.into(),
            latency_ms: latency,
            profile: meta.profile.clone(),
            project: e.map(|e| e.project.clone()).unwrap_or_default(),
            session_id: e.map(|e| e.session_id.clone()).unwrap_or_default(),
            hook_event_name: e.map(|e| e.hook_event_name.clone()).unwrap_or_default(),
            tool_name: e.map(|e| e.tool_name.clone()).unwrap_or_default(),
            applied_mapping: meta.mapping.clone(),
            classification: e.map(|e| format!("{:?}", e.kind)).unwrap_or_default(),
            reason: if reason.is_empty() {
                e.map(|e| e.reason.clone()).unwrap_or_default()
            } else {
                reason.into()
            },
            repeat: meta.repeat.clone(),
            receipt_id: meta.receipt,
        };
        if result == "dropped" {
            self.snapshot.dropped += 1;
        }
        if let Some(latency) = latency {
            self.latencies.push_back(latency);
            if self.latencies.len() > 100 {
                self.latencies.pop_front();
            }
            self.snapshot.samples = self.latencies.len();
            self.snapshot.average_ms =
                self.latencies.iter().sum::<f64>() / self.latencies.len() as f64;
            self.snapshot.maximum_ms = self.latencies.iter().copied().fold(0.0, f64::max);
            self.snapshot.latencies = self
                .latencies
                .iter()
                .rev()
                .take(20)
                .copied()
                .collect::<Vec<_>>()
                .into_iter()
                .rev()
                .collect();
        }
        if let Some(e) = e {
            self.snapshot.sources.insert(
                e.source.clone(),
                SourceStatus {
                    last_received: Some(event.time.clone()),
                    event: e.key(),
                    project: e.project.clone(),
                },
            );
        }
        self.events.push_back(event);
        if self.events.len() > 500 {
            self.events.pop_front();
        }
    }
}
#[derive(Clone, Debug)]
struct Meta {
    trigger: String,
    profile: String,
    at_ms: u64,
    agent: Option<AgentEvent>,
    mapping: String,
    repeat: String,
    receipt: Option<u64>,
}
impl Meta {
    fn mouse(trigger: &str, profile: &str, at_ms: u64) -> Self {
        Self {
            trigger: trigger.into(),
            profile: profile.into(),
            at_ms,
            agent: None,
            mapping: String::new(),
            repeat: String::new(),
            receipt: None,
        }
    }
    fn agent(event: AgentEvent, receipt: Option<u64>, mapping: String) -> Self {
        Self {
            trigger: if event.kind == AgentKind::Raw {
                event.key()
            } else {
                format!("{:?}", event.kind)
            },
            profile: "Default".into(),
            at_ms: event.at_ms,
            agent: Some(event),
            mapping,
            repeat: String::new(),
            receipt,
        }
    }
}
#[derive(Clone)]
struct Work {
    action: Action,
    meta: Meta,
    suppress: bool,
    repeat_id: u64,
    reminder_ids: Option<Vec<u64>>,
    context: Option<Foreground>,
}
struct InputContext {
    observer: Arc<dyn platform::ForegroundObserver>,
    thresholds: jwhaptic_core::rules::GestureThresholds,
}
enum Command {
    Agent(AgentEvent, String, bool),
    Preview(Action),
    ClearPending,
}
struct Gate {
    enabled: AtomicBool,
    epoch: AtomicU64,
    mouse_epoch: AtomicU64,
    duck: AtomicBool,
    duck_epoch: AtomicU64,
}
pub struct RuntimeService {
    config: watch::Sender<Arc<Config>>,
    commands: mpsc::Sender<Command>,
    control: mpsc::Sender<AgentEvent>,
    telemetry: Arc<Mutex<Telemetry>>,
    pub buffer: Arc<InputBuffer>,
    pub observed: Arc<AtomicBool>,
    server: watch::Receiver<String>,
    gate: Arc<Gate>,
}
fn lock<T>(mutex: &Mutex<T>) -> std::sync::MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(|p| p.into_inner())
}
impl RuntimeService {
    pub fn start(
        config: Config,
        plugin: Arc<PluginService>,
        buffer: Arc<InputBuffer>,
        shutdown: watch::Receiver<bool>,
        directory: std::path::PathBuf,
    ) -> Arc<Self> {
        let (config_tx, config_rx) = watch::channel(Arc::new(config.clone()));
        let (commands, rx) = mpsc::channel(128);
        let (control, controls) = mpsc::channel(128);
        let (payloads, mut incoming) = mpsc::channel::<Payload>(128);
        let (server_tx, server) = watch::channel("수신 서버 시작 중".into());
        let observed = Arc::new(AtomicBool::new(
            std::fs::read_to_string(directory.join("agent-observations.json"))
                .ok()
                .and_then(|s| serde_json::from_str::<serde_json::Value>(&s).ok())
                .is_some_and(|v| v["codexQuestionToolObserved"] == true),
        ));
        let service = Arc::new(Self {
            config: config_tx,
            commands,
            control,
            telemetry: Arc::new(Mutex::new(Telemetry::new())),
            buffer,
            observed,
            server,
            gate: Arc::new(Gate {
                enabled: AtomicBool::new(config.enabled),
                epoch: AtomicU64::new(0),
                mouse_epoch: AtomicU64::new(0),
                duck: AtomicBool::new(false),
                duck_epoch: AtomicU64::new(0),
            }),
        });
        let server_shutdown = shutdown.clone();
        tauri::async_runtime::spawn(async move {
            loop {
                hook_server::serve(
                    47801,
                    platform::now_ms,
                    payloads.clone(),
                    server_shutdown.clone(),
                    server_tx.clone(),
                )
                .await;
                if *server_shutdown.borrow() {
                    break;
                }
                tokio::time::sleep(Duration::from_secs(2)).await;
            }
        });
        let pipe = service.clone();
        let mut pipeline_shutdown = shutdown.clone();
        tauri::async_runtime::spawn(async move {
            let mut dedupe = DuplicateFilter::default();
            loop {
                let payload = tokio::select! {p=incoming.recv()=>match p {Some(p)=>p,None=>break},_=pipeline_shutdown.changed()=>break};
                let config = pipe.config.borrow().clone();
                let json = match serde_json::from_str::<serde_json::Value>(&payload.json) {
                    Ok(v) => v,
                    Err(error) => {
                        tracing::warn!(%error,source=%payload.source,"Invalid agent JSON");
                        continue;
                    }
                };
                if payload.source == "codex"
                    && text(&json, "hook_event_name") == "PreToolUse"
                    && question_tool(text(&json, "tool_name"))
                    && json["jwHapticMapperTest"] != true
                    && !pipe.observed.swap(true, Ordering::AcqRel)
                {
                    let path = directory.join("agent-observations.json");
                    tauri::async_runtime::spawn_blocking(move || {
                        if let Err(e) = jwhaptic_agent::hook_installer::atomic_backup_write(
                            &path,
                            r#"{"codexQuestionToolObserved":true}"#,
                        ) {
                            tracing::error!(%e,"Observation save failed");
                        }
                    });
                }
                let transcript = if payload.source == "claude"
                    && text(&json, "hook_event_name") == "Stop"
                    && text(&json, "last_assistant_message").is_empty()
                {
                    let path = text(&json, "transcript_path").to_string();
                    tauri::async_runtime::spawn_blocking(move || read_transcript(&path))
                        .await
                        .unwrap_or_default()
                } else {
                    String::new()
                };
                let event = match classify(
                    &payload.source,
                    &payload.json,
                    payload.at_ms,
                    &config.agents,
                    pipe.observed.load(Ordering::Acquire),
                    &transcript,
                ) {
                    Ok(e) => e,
                    Err(error) => {
                        tracing::warn!(%error,"Agent payload rejected");
                        continue;
                    }
                };
                if event.kind == AgentKind::CancelSignal {
                    if let Err(error) = pipe.control.try_send(event.clone()) {
                        tracing::warn!(%error,"Agent control queue full");
                        let _ = pipe
                            .commands
                            .try_send(Command::Agent(event, String::new(), true));
                    }
                    continue;
                }
                let dropped = dedupe.drop_event(&event, &config.agent_mappings.options.dedupe);
                tracing::info!(source=%event.source,event=?event.kind,hook=%event.hook_event_name,tool=%event.tool_name,project=%event.project,"Agent received");
                if let Err(error) =
                    pipe.commands
                        .try_send(Command::Agent(event, payload.json, dropped))
                {
                    tracing::warn!(%error,"Agent dispatch queue full");
                }
            }
        });
        let engine = Engine::new(
            service.clone(),
            config_rx,
            plugin,
            rx,
            controls,
            shutdown,
            InputContext {
                observer: Arc::new(platform::NativeObserver),
                thresholds: platform::thresholds(),
            },
        );
        tauri::async_runtime::spawn(engine.run());
        service
    }
    pub fn configure(&self, config: Config) {
        self.gate.enabled.store(config.enabled, Ordering::Release);
        self.gate.epoch.fetch_add(1, Ordering::AcqRel);
        self.config.send_replace(Arc::new(config));
        lock(&self.telemetry).snapshot.revision += 1;
    }
    pub fn preview(&self, action: Action) -> Result<(), String> {
        action
            .validate(self.config.borrow().default_profile().sequence_max_ms)
            .map_err(|e| e.to_string())?;
        self.commands
            .try_send(Command::Preview(action))
            .map_err(|e| e.to_string())
    }
    pub fn clear_pending(&self) {
        let _ = self.commands.try_send(Command::ClearPending);
    }
    pub fn detail(&self, id: u64) -> Option<String> {
        lock(&self.telemetry).receipts.get(&id).cloned()
    }
    pub fn snapshot(&self) -> RuntimeSnapshot {
        let t = lock(&self.telemetry);
        let mut s = t.snapshot.clone();
        s.recent = t.events.iter().rev().cloned().collect();
        s.server_state = self.server.borrow().clone();
        s.codex_tool_observed = self.observed.load(Ordering::Acquire);
        s
    }
    pub fn input_state(&self, state: String) {
        lock(&self.telemetry).snapshot.input_state = state;
    }
}
fn read_transcript(path: &str) -> String {
    use std::io::{Read, Seek};
    let path = std::path::Path::new(path);
    if !path.is_absolute()
        || path.to_string_lossy().starts_with("\\\\")
        || path
            .extension()
            .is_none_or(|e| !e.eq_ignore_ascii_case("jsonl"))
    {
        return String::new();
    }
    let result = (|| -> std::io::Result<String> {
        let mut file = std::fs::File::open(path)?;
        let len = file.metadata()?.len();
        let start = len.saturating_sub(2 * 1024 * 1024);
        file.seek(std::io::SeekFrom::Start(start))?;
        let mut bytes = Vec::new();
        file.take(2 * 1024 * 1024).read_to_end(&mut bytes)?;
        let content = String::from_utf8_lossy(&bytes);
        let content = if start > 0 {
            content.split_once('\n').map(|(_, s)| s).unwrap_or("")
        } else {
            &content
        };
        Ok(last_assistant_jsonl(content))
    })();
    match result {
        Ok(s) => s,
        Err(error) => {
            tracing::warn!(%error,"Transcript fallback failed");
            String::new()
        }
    }
}
fn available(action: &Action, plugin: &PluginStatus) -> bool {
    action.names().all(|n| {
        plugin.waveforms.iter().any(|w| w == n)
            && !plugin.unavailable_waveforms.iter().any(|w| w == n)
    })
}
fn ignored(config: &Config, suppress: bool, observer: &dyn platform::ForegroundObserver) -> bool {
    suppress
        && observer.current(false).is_some_and(|f| {
            config
                .agent_mappings
                .options
                .suppress_when_foreground
                .process_names
                .iter()
                .any(|n| n.eq_ignore_ascii_case(&f.process_name))
                && observer.idle_ms()
                    <= config
                        .agent_mappings
                        .options
                        .suppress_when_foreground
                        .active_input_seconds
                        * 1000
        })
}
fn record(
    service: &RuntimeService,
    meta: &Meta,
    wave: &str,
    latency: Option<f64>,
    result: &str,
    reason: &str,
) {
    lock(&service.telemetry).record(meta, wave, latency, result, reason);
}
struct LowJob {
    token: CancellationToken,
    task: JoinHandle<bool>,
}
struct HighJob {
    work: Work,
    task: JoinHandle<bool>,
    done: bool,
    token: CancellationToken,
}
struct Engine {
    observer: Arc<dyn platform::ForegroundObserver>,
    service: Arc<RuntimeService>,
    config_rx: watch::Receiver<Arc<Config>>,
    config: Arc<Config>,
    plugin: Arc<PluginService>,
    commands: mpsc::Receiver<Command>,
    controls: mpsc::Receiver<AgentEvent>,
    shutdown: watch::Receiver<bool>,
    gestures: Gestures,
    wheel: Wheel,
    foreground: Foreground,
    last_foreground: u64,
    valid_since: u64,
    last: HashMap<String, u64>,
    low: HashMap<String, LowJob>,
    retired: Vec<LowJob>,
    alerts: AlertQueue<Work>,
    high: Option<HighJob>,
    repeats: Repeater<Work>,
    last_repeat_probe: u64,
    pending: PendingReminders<Work>,
}
impl Engine {
    fn new(
        service: Arc<RuntimeService>,
        config_rx: watch::Receiver<Arc<Config>>,
        plugin: Arc<PluginService>,
        commands: mpsc::Receiver<Command>,
        controls: mpsc::Receiver<AgentEvent>,
        shutdown: watch::Receiver<bool>,
        io: InputContext,
    ) -> Self {
        let config = config_rx.borrow().clone();
        Self {
            observer: io.observer,
            service,
            config_rx,
            config,
            plugin,
            commands,
            controls,
            shutdown,
            gestures: Gestures::new(io.thresholds),
            wheel: Wheel::default(),
            foreground: Foreground::default(),
            last_foreground: 0,
            valid_since: 0,
            last: HashMap::new(),
            low: HashMap::new(),
            retired: vec![],
            alerts: AlertQueue::default(),
            high: None,
            repeats: Repeater::default(),
            last_repeat_probe: 0,
            pending: PendingReminders::default(),
        }
    }
    fn cancel_low(&mut self) {
        for (_, job) in self.low.drain() {
            job.token.cancel();
            self.retired.push(job);
        }
        self.service.gate.mouse_epoch.fetch_add(1, Ordering::AcqRel);
        self.gestures.reset();
        self.wheel.reset();
    }
    fn reset(&mut self, reason: &'static str) {
        self.cancel_low();
        if let Some(h) = &self.high {
            h.token.cancel();
        }
        self.high = None;
        self.alerts.clear();
        self.repeats.clear();
        self.pending.clear(reason);
        self.last.clear();
        self.valid_since = platform::now_ms();
    }
    fn sync_duck(&mut self, now: u64) {
        let duck = self.alerts.ducked(now);
        if self.service.gate.duck.swap(duck, Ordering::AcqRel) != duck && duck {
            self.service.gate.duck_epoch.fetch_add(1, Ordering::AcqRel);
            self.cancel_low();
        }
    }
    fn queue(&mut self, work: Work) {
        let now = platform::now_ms();
        let o = &self.config.agent_mappings.options.ducking;
        let duration = work.action.duration_ms(o.waveform_assumed_ms);
        if let Some(old) = self.alerts.enqueue(now, work, o, duration) {
            if let Some(ids) = &old.reminder_ids {
                self.pending.retry(ids);
            }
            record(
                &self.service,
                &old.meta,
                "sequence",
                None,
                "dropped",
                "High queue capacity",
            );
        }
        self.sync_duck(now);
    }
    fn dispatch_agent(&mut self, event: AgentEvent, receipt: Option<u64>, plugin: &PluginStatus) {
        let resolved = self.config.agent_mappings.resolve(&event);
        let meta = Meta::agent(event.clone(), receipt, resolved.origin);
        let wave = resolved
            .action
            .as_ref()
            .and_then(|a| a.waveform.as_deref())
            .unwrap_or("sequence");
        if !self.config.enabled
            || resolved.action.is_none()
            || resolved
                .action
                .as_ref()
                .is_some_and(|a| !available(a, plugin))
            || ignored(&self.config, resolved.suppress, self.observer.as_ref())
        {
            record(
                &self.service,
                &meta,
                wave,
                None,
                "disabled",
                "매핑/전체 on-off/파형/전경 조건",
            );
            return;
        }
        if !plugin.connected {
            record(&self.service, &meta, wave, None, "error", "disconnected");
            return;
        }
        let now = platform::now_ms();
        let key = format!("agent/{}/{}", event.source, resolved.key);
        if self
            .last
            .get(&key)
            .is_some_and(|t| now.saturating_sub(*t) < resolved.interval_ms)
        {
            record(
                &self.service,
                &meta,
                wave,
                None,
                "throttled",
                "minIntervalMs",
            );
            return;
        }
        self.last.insert(key, now);
        let work = Work {
            action: resolved.action.expect("enabled action"),
            meta,
            suppress: resolved.suppress,
            repeat_id: 0,
            reminder_ids: None,
            context: None,
        };
        self.queue(work.clone());
        if let Some(o) = self.config.agent_mappings.options.repeat.get(&resolved.key) {
            self.repeats.register(now, &event, work, o);
        }
    }
    fn low(&mut self, key: String, action: Action, meta: Meta) {
        if self.service.gate.duck.load(Ordering::Acquire) {
            record(
                &self.service,
                &meta,
                action.waveform.as_deref().unwrap_or("sequence"),
                None,
                "ducked",
                "알림 재생 중",
            );
            return;
        }
        if let Some(old) = self.low.remove(&key) {
            old.token.cancel();
            self.retired.push(old);
        }
        let token = CancellationToken::new();
        let task = tokio::spawn(execute(
            self.service.clone(),
            self.plugin.clone(),
            self.config.clone(),
            Work {
                action,
                meta,
                suppress: false,
                repeat_id: 0,
                reminder_ids: None,
                context: Some(self.foreground.clone()),
            },
            token.clone(),
            false,
            self.observer.clone(),
        ));
        self.low.insert(key, LowJob { token, task });
    }
    fn dispatch_mouse(&mut self, event: Triggered, plugin: &PluginStatus) {
        let profile = self.config.profile(&self.foreground.process_name);
        let meta = Meta::mouse(event.trigger, &profile.name, event.input.at_ms);
        if matches!(event.trigger, "WheelUp" | "WheelDown")
            && !self
                .wheel
                .tick(event.input.at_ms, &self.config.default_profile().wheel)
        {
            record(&self.service, &meta, "—", None, "throttled", "fast wheel");
            return;
        }
        let rule = self
            .config
            .resolve(profile, event.trigger, event.input.modifiers);
        let wave = rule
            .and_then(|r| r.action.waveform.as_deref())
            .unwrap_or("sequence");
        if !self.config.enabled
            || !plugin.connected
            || self.config.fullscreen_auto_disable && self.foreground.fullscreen
            || rule.is_none_or(|r| !r.enabled || !available(&r.action, plugin))
        {
            record(
                &self.service,
                &meta,
                wave,
                None,
                "disabled",
                "마우스/프로필/파형/전체화면 조건",
            );
            return;
        }
        let rule = rule.expect("resolved rule");
        let key = format!("{}/{}", profile.name, rule.trigger.key());
        let now = platform::now_ms();
        if self
            .last
            .get(&key)
            .is_some_and(|t| now.saturating_sub(*t) < rule.min_interval_ms)
        {
            record(
                &self.service,
                &meta,
                wave,
                None,
                "throttled",
                "minIntervalMs",
            );
            return;
        }
        self.last.insert(key.clone(), now);
        self.low(key, rule.action.clone(), meta);
    }
    fn reminder_changes(&mut self) {
        for change in self.pending.changes() {
            let w = change.pending.value;
            record(
                &self.service,
                &w.meta,
                w.action.waveform.as_deref().unwrap_or("sequence"),
                None,
                change.result,
                change.reason,
            );
            if change.result != "pending" {
                self.repeats.observe(
                    &change.pending.event.source,
                    &change.pending.event.session_id,
                );
            }
        }
    }
    async fn run(mut self) {
        let mut timer = tokio::time::interval(Duration::from_millis(5));
        timer.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
        loop {
            tokio::select! {_=timer.tick()=>{},_=self.shutdown.changed()=>break};
            if *self.shutdown.borrow() {
                break;
            }
            let now = platform::now_ms();
            self.low.retain(|_, j| !j.task.is_finished());
            self.retired.retain(|j| !j.task.is_finished());
            if self.config_rx.has_changed().unwrap_or(false) {
                self.config = self.config_rx.borrow_and_update().clone();
                self.reset(if self.config.enabled {
                    "settings"
                } else {
                    "off"
                });
            }
            if self
                .service
                .buffer
                .foreground_dirty
                .swap(false, Ordering::AcqRel)
                || now.saturating_sub(self.last_foreground) >= 150
            {
                self.last_foreground = now;
                if let Some(foreground) = self.observer.current(true)
                    && foreground != self.foreground
                {
                    self.foreground = foreground;
                    self.cancel_low();
                    self.valid_since = now;
                }
            }
            while let Ok(event) = self.controls.try_recv() {
                self.repeats.observe(&event.source, &event.session_id);
                self.pending.observe(&event);
            }
            let plugin = self.plugin.snapshot().await;
            let mut previews = Vec::new();
            for _ in 0..128 {
                let Ok(command) = self.commands.try_recv() else {
                    break;
                };
                match command {
                    Command::Agent(event, json, dropped) => {
                        self.repeats.observe(&event.source, &event.session_id);
                        self.pending.observe(&event);
                        if event.kind == AgentKind::CancelSignal {
                            continue;
                        }
                        let receipt = Some(lock(&self.service.telemetry).receipt(json));
                        if dropped {
                            record(
                                &self.service,
                                &Meta::agent(event, receipt, String::new()),
                                "—",
                                None,
                                "dropped",
                                "dedupe",
                            );
                        } else if event.kind == AgentKind::Unknown {
                            record(
                                &self.service,
                                &Meta::agent(event, receipt, String::new()),
                                "—",
                                None,
                                "disabled",
                                "Unknown",
                            );
                        } else {
                            self.dispatch_agent(event, receipt, &plugin);
                        }
                    }
                    Command::Preview(action) => {
                        if previews.len() < 32 {
                            previews.push(action);
                        } else {
                            record(
                                &self.service,
                                &Meta::mouse("Preview", "Preview", now),
                                "—",
                                None,
                                "error",
                                "Preview queue full",
                            );
                        }
                    }
                    Command::ClearPending => self.pending.clear("manual"),
                }
            }
            let options = self.config.agent_mappings.options.clone();
            let mouse = self.service.buffer.activity();
            if !self.config.enabled {
                self.pending.clear("off");
            }
            self.pending.tick(now, mouse, &options.reminder);
            let due = self.pending.take_due(now);
            if let Some(first) = due.first() {
                let mut work = first.value.clone();
                work.action = reminder_pattern(
                    &work.action,
                    due.len(),
                    options.reminder.count_ticks
                        && plugin.waveforms.iter().any(|n| n == "subtle_collision")
                        && !plugin
                            .unavailable_waveforms
                            .iter()
                            .any(|n| n == "subtle_collision"),
                );
                work.reminder_ids = Some(due.iter().map(|p| p.id).collect());
                work.repeat_id = 0;
                work.meta.repeat = "reminder".into();
                self.queue(work);
            }
            self.reminder_changes();
            let defer = options.reminder.enabled
                && (mouse.idle(now, options.reminder.idle_sec) || !self.pending.is_empty());
            if !self.repeats.is_empty() && now.saturating_sub(self.last_repeat_probe) >= 100 {
                self.last_repeat_probe = now;
                let foreground = self.observer.current(false).unwrap_or_default();
                for repeat in self.repeats.tick(
                    now,
                    self.config.enabled,
                    &foreground.process_name,
                    self.observer.idle_ms(),
                    &options.suppress_when_foreground.process_names,
                    defer,
                ) {
                    let mut work = repeat.value;
                    work.repeat_id = repeat.id;
                    work.meta.repeat = format!("repeat {}/{}", repeat.number, repeat.maximum);
                    work.meta.at_ms = now;
                    if plugin.connected
                        && available(&work.action, &plugin)
                        && !ignored(&self.config, work.suppress, self.observer.as_ref())
                    {
                        self.queue(work);
                    }
                }
            }
            let pending_ids: Vec<_> = self.pending.current(None).iter().map(|p| p.id).collect();
            let removed = self.alerts.remove_waiting(now, |w| {
                !self.repeats.valid(w.repeat_id)
                    || w.reminder_ids
                        .as_ref()
                        .is_some_and(|ids| !ids.iter().any(|id| pending_ids.contains(id)))
            });
            for work in removed {
                if let Some(ids) = &work.reminder_ids {
                    self.pending.retry(ids);
                }
            }
            if let Some(high) = &mut self.high {
                if !high.done && high.task.is_finished() {
                    let success = (&mut high.task).await.unwrap_or(false);
                    high.done = true;
                    if let Some(ids) = &high.work.reminder_ids {
                        if success {
                            self.pending.complete(ids);
                        } else {
                            self.pending.retry(ids);
                        }
                    }
                }
                if self.alerts.complete(now, high.done) {
                    self.high = None;
                }
            }
            if self.high.is_none()
                && let Some(mut work) = self.alerts.start(now)
            {
                if let Some(ids) = &work.reminder_ids {
                    let live = self.pending.current(Some(ids));
                    if let Some(first) = live.first() {
                        work.action = first.value.action.clone();
                        if options.reminder.count_ticks
                            && plugin.waveforms.iter().any(|n| n == "subtle_collision")
                            && !plugin
                                .unavailable_waveforms
                                .iter()
                                .any(|n| n == "subtle_collision")
                        {
                            let mut steps = work.action.steps();
                            for _ in 0..live.len().saturating_sub(1).min(3) {
                                steps.push(Step {
                                    waveform: None,
                                    delay_ms: Some(120),
                                });
                                steps.push(Step {
                                    waveform: Some("subtle_collision".into()),
                                    delay_ms: None,
                                });
                            }
                            work.action = Action {
                                waveform: None,
                                sequence: Some(steps),
                            };
                        }
                        work.meta = first.value.meta.clone();
                        work.meta.repeat = "reminder".into();
                        work.meta.at_ms = now;
                    }
                } else if work.repeat_id == 0
                    && mouse.idle(now, options.reminder.idle_sec)
                    && let Some(event) = &work.meta.agent
                {
                    self.pending
                        .register(now, event, work.clone(), &options.reminder);
                }
                let token = CancellationToken::new();
                self.alerts.adjust_duration(
                    now,
                    work.action.duration_ms(options.ducking.waveform_assumed_ms),
                );
                let task = tokio::spawn(execute(
                    self.service.clone(),
                    self.plugin.clone(),
                    self.config.clone(),
                    work.clone(),
                    token.clone(),
                    true,
                    self.observer.clone(),
                ));
                self.high = Some(HighJob {
                    work,
                    task,
                    done: false,
                    token,
                });
            }
            self.sync_duck(now);
            self.reminder_changes();
            let (inputs, overflow, dropped) = self.service.buffer.drain();
            if dropped > 0 {
                self.gestures.reset();
                self.wheel.reset();
            }
            for input in overflow {
                record(
                    &self.service,
                    &Meta::mouse(
                        input.kind.trigger().unwrap_or("Move"),
                        &self.config.profile(&self.foreground.process_name).name,
                        input.at_ms,
                    ),
                    "—",
                    None,
                    if self.alerts.ducked(now) {
                        "ducked"
                    } else {
                        "dropped"
                    },
                    "input queue overflow",
                );
            }
            for input in inputs {
                let meta = Meta::mouse(
                    input.kind.trigger().unwrap_or("Move"),
                    &self.config.profile(&self.foreground.process_name).name,
                    input.at_ms,
                );
                if self.alerts.ducked(now) {
                    record(&self.service, &meta, "—", None, "ducked", "알림 재생 중");
                    continue;
                }
                if now.saturating_sub(input.at_ms) > 150 || input.at_ms < self.valid_since {
                    record(
                        &self.service,
                        &meta,
                        "—",
                        None,
                        "dropped",
                        "stale/context changed",
                    );
                    continue;
                }
                for event in self.gestures.process(input) {
                    self.dispatch_mouse(event, &plugin);
                }
            }
            if !self.alerts.ducked(now) {
                if let Some(long) = self
                    .gestures
                    .tick(now, self.config.default_profile().long_press_ms)
                {
                    self.dispatch_mouse(long, &plugin);
                }
                if self
                    .wheel
                    .stopped(now, &self.config.default_profile().wheel)
                    && let Some(wave) = self.config.default_profile().wheel.end_waveform.clone()
                {
                    let action = Action::wave(&wave);
                    if self.config.enabled
                        && plugin.connected
                        && available(&action, &plugin)
                        && !(self.config.fullscreen_auto_disable && self.foreground.fullscreen)
                    {
                        self.low(
                            "wheel-end".into(),
                            action,
                            Meta::mouse(
                                "WheelStop",
                                &self.config.profile(&self.foreground.process_name).name,
                                now,
                            ),
                        );
                    }
                }
            }
            for action in previews {
                let meta = Meta::mouse("Preview", "Preview", now);
                if self.alerts.ducked(now) {
                    record(
                        &self.service,
                        &meta,
                        "sequence",
                        None,
                        "ducked",
                        "알림 재생 중",
                    );
                } else if self.config.enabled
                    && plugin.connected
                    && available(&action, &plugin)
                    && !(self.config.fullscreen_auto_disable && self.foreground.fullscreen)
                {
                    self.low("preview".into(), action, meta);
                } else {
                    record(
                        &self.service,
                        &meta,
                        "sequence",
                        None,
                        "disabled",
                        "Preview disabled",
                    );
                }
            }
            let outstanding_high = self.high.as_ref().map(|h| h.work.repeat_id);
            self.repeats.prune(|id| {
                outstanding_high == Some(id) || self.alerts.any_waiting(|w| w.repeat_id == id)
            });
            self.service
                .buffer
                .monitor
                .store(!self.pending.is_empty(), Ordering::Release);
            self.service
                .buffer
                .distance
                .store(options.reminder.activate_move_px, Ordering::Release);
            {
                let mut t = lock(&self.service.telemetry);
                t.snapshot.active_profile = self
                    .config
                    .profile(&self.foreground.process_name)
                    .name
                    .clone();
                t.snapshot.inherit_default = self
                    .config
                    .profile(&self.foreground.process_name)
                    .inherit_default;
                t.snapshot.foreground = self.foreground.clone();
                t.snapshot.ducked = self.alerts.ducked(now);
                t.snapshot.pending_count = self.pending.len();
            }
        }
        self.reset("off");
        self.reminder_changes();
        for job in self.retired {
            let _ = job.task.await;
        }
    }
}
async fn execute(
    service: Arc<RuntimeService>,
    plugin: Arc<PluginService>,
    config: Arc<Config>,
    work: Work,
    token: CancellationToken,
    high: bool,
    observer: Arc<dyn platform::ForegroundObserver>,
) -> bool {
    let epoch = service.gate.epoch.load(Ordering::Acquire);
    let mouse_epoch = service.gate.mouse_epoch.load(Ordering::Acquire);
    let duck_epoch = service.gate.duck_epoch.load(Ordering::Acquire);
    let cap = config.default_profile().sequence_max_ms
        + if work.reminder_ids.is_some() { 360 } else { 0 };
    let deadline = tokio::time::Instant::now() + Duration::from_millis(cap);
    if !high && platform::now_ms().saturating_sub(work.meta.at_ms) > 150 {
        record(&service, &work.meta, "sequence", None, "dropped", "stale");
        return false;
    }
    for step in work.action.steps() {
        if token.is_cancelled() {
            record(
                &service,
                &work.meta,
                "sequence",
                None,
                "dropped",
                "cancelled",
            );
            return false;
        }
        if !service.gate.enabled.load(Ordering::Acquire)
            || service.gate.epoch.load(Ordering::Acquire) != epoch
        {
            return false;
        }
        if !plugin.snapshot().await.connected {
            return false;
        }
        if !high
            && (service.gate.duck.load(Ordering::Acquire)
                || service.gate.duck_epoch.load(Ordering::Acquire) != duck_epoch)
        {
            record(
                &service,
                &work.meta,
                step.waveform.as_deref().unwrap_or("sequence"),
                None,
                "ducked",
                "duck generation",
            );
            return false;
        }
        if !high && service.gate.mouse_epoch.load(Ordering::Acquire) != mouse_epoch {
            return false;
        }
        if !high
            && observer.current(true).is_some_and(|current| {
                work.context
                    .as_ref()
                    .is_some_and(|context| current != *context)
                    || config.fullscreen_auto_disable && current.fullscreen
            })
        {
            return false;
        }
        if high && ignored(&config, work.suppress, observer.as_ref()) {
            return false;
        }
        let operation = async {
            if let Some(delay) = step.delay_ms {
                tokio::time::sleep(Duration::from_millis(delay)).await;
                Ok(())
            } else {
                plugin
                    .play(step.waveform.as_deref().unwrap_or(""))
                    .await
                    .map_err(|e| e.to_string())
            }
        };
        let outcome = tokio::select! {r=operation=>Some(r),_=token.cancelled()=>None,_=tokio::time::sleep_until(deadline),if work.action.sequence.is_some()=>None};
        match outcome {
            Some(Ok(())) => {
                if let Some(name) = step.waveform {
                    record(
                        &service,
                        &work.meta,
                        &name,
                        Some(platform::now_ms().saturating_sub(work.meta.at_ms) as f64),
                        "sent",
                        "",
                    );
                }
            }
            Some(Err(error)) => {
                record(
                    &service,
                    &work.meta,
                    step.waveform.as_deref().unwrap_or("sequence"),
                    None,
                    "error",
                    &error,
                );
                return false;
            }
            None => {
                let ducked = !high
                    && (service.gate.duck.load(Ordering::Acquire)
                        || service.gate.duck_epoch.load(Ordering::Acquire) != duck_epoch);
                record(
                    &service,
                    &work.meta,
                    "sequence",
                    None,
                    if ducked { "ducked" } else { "dropped" },
                    "sequence cancelled/deadline",
                );
                return false;
            }
        }
    }
    true
}

#[cfg(test)]
mod tests {
    use super::*;
    use jwhaptic_core::rules::{GestureThresholds, InputKind, MouseInput};
    use tokio::{
        io::{AsyncReadExt, AsyncWriteExt},
        net::TcpListener,
    };
    struct Observer;
    impl platform::ForegroundObserver for Observer {
        fn current(&self, _: bool) -> Option<Foreground> {
            Some(Foreground {
                window: 42,
                process_name: "external.exe".into(),
                fullscreen: false,
            })
        }
        fn idle_ms(&self) -> u64 {
            u64::MAX
        }
    }
    struct Harness {
        service: Arc<RuntimeService>,
        plugin: Arc<PluginService>,
        shutdown: watch::Sender<bool>,
        task: JoinHandle<()>,
        server: JoinHandle<()>,
        posts: Arc<Mutex<Vec<String>>>,
    }
    impl Harness {
        async fn new(config: Config) -> Self {
            Self::with_observer(config, Arc::new(Observer)).await
        }
        async fn with_observer(
            config: Config,
            observer: Arc<dyn platform::ForegroundObserver>,
        ) -> Self {
            let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
            let base = format!("http://{}/", listener.local_addr().unwrap());
            let posts = Arc::new(Mutex::new(Vec::new()));
            let output = posts.clone();
            let server = tokio::spawn(async move {
                loop {
                    let Ok((mut socket, _)) = listener.accept().await else {
                        break;
                    };
                    let output = output.clone();
                    tokio::spawn(async move {
                        let mut bytes = Vec::new();
                        let mut chunk = [0u8; 2048];
                        while !bytes.windows(4).any(|w| w == b"\r\n\r\n") {
                            let count = socket.read(&mut chunk).await.unwrap();
                            if count == 0 {
                                return;
                            }
                            bytes.extend_from_slice(&chunk[..count]);
                        }
                        let request = String::from_utf8_lossy(&bytes);
                        let line = request.lines().next().unwrap_or("");
                        let (status, body) = if line.starts_with("POST /haptic/") {
                            lock(&output).push(
                                line.split_whitespace()
                                    .nth(1)
                                    .unwrap()
                                    .trim_start_matches("/haptic/")
                                    .into(),
                            );
                            (204, "")
                        } else if line.contains("/health") {
                            (200, r#"{"ok":true}"#)
                        } else {
                            (
                                200,
                                r#"["subtle_collision","damp_collision","ringing","knock","damp_state_change","completed"]"#,
                            )
                        };
                        let response = format!(
                            "HTTP/1.1 {status} Test\r\nContent-Length: {}\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n{body}",
                            body.len()
                        );
                        let _ = socket.write_all(response.as_bytes()).await;
                    });
                }
            });
            let plugin = PluginService::new(&base).unwrap();
            plugin.probe().await;
            let (config_tx, config_rx) = watch::channel(Arc::new(config.clone()));
            let (commands, rx) = mpsc::channel(128);
            let (control, controls) = mpsc::channel(128);
            let (_, server_status) = watch::channel("test receiver".into());
            let (shutdown, stopped) = watch::channel(false);
            let service = Arc::new(RuntimeService {
                config: config_tx,
                commands,
                control,
                telemetry: Arc::new(Mutex::new(Telemetry::new())),
                buffer: InputBuffer::new(),
                observed: Arc::new(AtomicBool::new(false)),
                server: server_status,
                gate: Arc::new(Gate {
                    enabled: AtomicBool::new(config.enabled),
                    epoch: AtomicU64::new(0),
                    mouse_epoch: AtomicU64::new(0),
                    duck: AtomicBool::new(false),
                    duck_epoch: AtomicU64::new(0),
                }),
            });
            let engine = Engine::new(
                service.clone(),
                config_rx,
                plugin.clone(),
                rx,
                controls,
                stopped,
                InputContext {
                    observer,
                    thresholds: GestureThresholds::default(),
                },
            );
            let task = tokio::spawn(engine.run());
            let harness = Self {
                service,
                plugin,
                shutdown,
                task,
                server,
                posts,
            };
            ready(|| !harness.service.snapshot().active_profile.is_empty()).await;
            harness
        }
        async fn wait(&self, mut condition: impl FnMut() -> bool) {
            tokio::time::timeout(Duration::from_secs(3), async {
                while !condition() {
                    tokio::time::sleep(Duration::from_millis(5)).await;
                }
            })
            .await
            .expect("dispatcher made no progress");
        }
        fn mouse(&self, kind: InputKind) {
            self.service.buffer.push(MouseInput {
                kind,
                at_ms: platform::now_ms(),
                x: 0,
                y: 0,
                modifiers: 0,
            });
        }
        async fn approval(&self) {
            let event = classify(
                "codex",
                r#"{"hook_event_name":"PermissionRequest","session_id":"test","cwd":"C:/stayg"}"#,
                platform::now_ms(),
                &AgentSettings::default(),
                false,
                "",
            )
            .unwrap();
            self.service
                .commands
                .send(Command::Agent(event, "{}".into(), false))
                .await
                .unwrap();
        }
        async fn stop(self) {
            self.shutdown.send_replace(true);
            self.task.await.unwrap();
            self.server.abort();
        }
    }
    fn config() -> Config {
        let mut config = Config {
            fullscreen_auto_disable: false,
            ..Config::default()
        };
        config.agent_mappings.options.reminder.enabled = false;
        config.agent_mappings.options.ducking = Ducking {
            pre_gap_ms: 20,
            tail_ms: 20,
            waveform_assumed_ms: 5,
            ..Ducking::default()
        };
        config
    }
    #[tokio::test]
    async fn mouse_throttle_stale_and_disabled_do_not_block_dispatch() {
        let h = Harness::new(config()).await;
        h.mouse(InputKind::LeftDown);
        h.mouse(InputKind::LeftDown);
        h.wait(|| {
            h.service
                .snapshot()
                .recent
                .iter()
                .any(|e| e.result == "throttled")
        })
        .await;
        h.wait(|| lock(&h.posts).len() == 1).await;
        let mut config = (*h.service.config.borrow().clone()).clone();
        config.enabled = false;
        h.service.configure(config);
        tokio::time::sleep(Duration::from_millis(20)).await;
        h.mouse(InputKind::RightDown);
        tokio::time::sleep(Duration::from_millis(30)).await;
        assert_eq!(lock(&h.posts).len(), 1);
        h.stop().await;
    }
    #[tokio::test]
    async fn high_flushes_queued_low_then_mouse_resumes_after_tail() {
        let h = Harness::new(config()).await;
        h.mouse(InputKind::LeftDown);
        h.approval().await;
        h.wait(|| {
            h.service
                .snapshot()
                .recent
                .iter()
                .any(|e| e.result == "ducked")
        })
        .await;
        h.wait(|| lock(&h.posts).contains(&"ringing".into())).await;
        assert!(!lock(&h.posts).contains(&"subtle_collision".into()));
        h.wait(|| !h.service.snapshot().ducked).await;
        h.mouse(InputKind::LeftDown);
        h.wait(|| lock(&h.posts).contains(&"subtle_collision".into()))
            .await;
        h.stop().await;
    }
    #[tokio::test]
    async fn interrupted_low_sequence_never_resumes_after_short_duck() {
        let mut c = config();
        c.agent_mappings.options.ducking.pre_gap_ms = 0;
        c.agent_mappings.options.ducking.tail_ms = 0;
        c.agent_mappings.options.ducking.waveform_assumed_ms = 1;
        c.profiles[0].rules[0].action = Action {
            waveform: None,
            sequence: Some(vec![
                Step {
                    waveform: Some("subtle_collision".into()),
                    delay_ms: None,
                },
                Step {
                    waveform: None,
                    delay_ms: Some(120),
                },
                Step {
                    waveform: Some("damp_collision".into()),
                    delay_ms: None,
                },
            ]),
        };
        let h = Harness::new(c).await;
        h.mouse(InputKind::LeftDown);
        h.wait(|| !lock(&h.posts).is_empty()).await;
        h.approval().await;
        h.wait(|| lock(&h.posts).contains(&"ringing".into())).await;
        tokio::time::sleep(Duration::from_millis(160)).await;
        assert_eq!(*lock(&h.posts), ["subtle_collision", "ringing"]);
        assert!(
            h.service
                .snapshot()
                .recent
                .iter()
                .any(|e| e.result == "ducked")
        );
        h.stop().await;
    }
    #[tokio::test]
    async fn idle_alert_is_immediate_repeat_defers_and_mouse_reminds_once() {
        let mut c = config();
        c.agent_mappings.options.ducking = Ducking {
            pre_gap_ms: 0,
            tail_ms: 0,
            waveform_assumed_ms: 1,
            ..Ducking::default()
        };
        c.agent_mappings.options.reminder = ReminderOptions {
            enabled: true,
            idle_sec: 1,
            reaction_window_ms: 0,
            activate_delay_ms: 20,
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
        tokio::time::sleep(Duration::from_millis(1050)).await;
        h.approval().await;
        h.wait(|| lock(&h.posts).len() == 1 && h.service.snapshot().pending_count == 1)
            .await;
        tokio::time::sleep(Duration::from_millis(1050)).await;
        assert_eq!(lock(&h.posts).len(), 1);
        h.service.buffer.observe(platform::now_ms(), 14, 0, true);
        tokio::time::sleep(Duration::from_millis(30)).await;
        assert_eq!(lock(&h.posts).len(), 1);
        h.service.buffer.observe(platform::now_ms(), 15, 0, true);
        h.wait(|| {
            h.service
                .snapshot()
                .recent
                .iter()
                .any(|e| e.result == "reminded")
        })
        .await;
        assert_eq!(lock(&h.posts).len(), 2);
        assert_eq!(h.service.snapshot().pending_count, 0);
        tokio::time::sleep(Duration::from_millis(1050)).await;
        assert_eq!(lock(&h.posts).len(), 2);
        h.stop().await;
    }
    include!("runtime_parity.rs");
}
