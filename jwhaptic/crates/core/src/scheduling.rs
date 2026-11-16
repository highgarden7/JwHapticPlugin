//! Deterministic scheduling. Time is passed in by the runtime or a test clock.
use crate::agents::{AgentEvent, AgentKind, Ducking, ReminderOptions, RepeatOptions};
use std::collections::{BTreeMap, VecDeque};

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, PartialOrd, Ord)]
pub enum Priority {
    #[default]
    Low,
    High,
}
struct Alert<T> {
    value: Option<T>,
    options: Ducking,
    duration: u64,
    starts: u64,
    ends: u64,
    started: bool,
}
impl<T> Alert<T> {
    fn new(now: u64, value: T, options: &Ducking, duration: u64) -> Self {
        Self {
            value: Some(value),
            options: options.clone(),
            duration,
            starts: now
                + if options.enabled {
                    options.pre_gap_ms
                } else {
                    0
                },
            ends: 0,
            started: false,
        }
    }
}
pub struct AlertQueue<T> {
    current: Option<Alert<T>>,
    waiting: VecDeque<(T, Ducking, u64)>,
    tail_until: u64,
}
impl<T> Default for AlertQueue<T> {
    fn default() -> Self {
        Self {
            current: None,
            waiting: VecDeque::new(),
            tail_until: 0,
        }
    }
}
impl<T> AlertQueue<T> {
    pub fn adjust_duration(&mut self, now: u64, duration: u64) {
        if let Some(current) = self.current.as_mut() {
            current.duration = duration;
            if current.started {
                current.ends = now.saturating_add(duration);
            }
        }
    }
    pub fn enqueue(&mut self, now: u64, value: T, options: &Ducking, duration: u64) -> Option<T> {
        if self.current.is_none() {
            self.current = Some(Alert::new(now, value, options, duration));
            return None;
        }
        let dropped = if self.waiting.len() >= 3 {
            self.waiting.pop_front().map(|(v, _, _)| v)
        } else {
            None
        };
        self.waiting.push_back((value, options.clone(), duration));
        dropped
    }
    pub fn ducked(&self, now: u64) -> bool {
        self.current.as_ref().is_some_and(|c| c.options.enabled) || now < self.tail_until
    }
    pub fn start(&mut self, now: u64) -> Option<T> {
        let current = self.current.as_mut()?;
        if current.started || now < current.starts {
            return None;
        }
        current.started = true;
        current.ends = now.saturating_add(current.duration);
        current.value.take()
    }
    pub fn complete(&mut self, now: u64, task_done: bool) -> bool {
        if !task_done
            || self
                .current
                .as_ref()
                .is_none_or(|c| !c.started || now < c.ends)
        {
            return false;
        }
        let current = self.current.take().expect("current checked");
        self.tail_until = now
            + if current.options.enabled {
                current.options.tail_ms
            } else {
                0
            };
        if let Some((value, options, duration)) = self.waiting.pop_front() {
            self.current = Some(Alert::new(now, value, &options, duration));
        }
        true
    }
    pub fn remove_waiting(&mut self, now: u64, mut remove: impl FnMut(&T) -> bool) -> Vec<T> {
        let mut removed = Vec::new();
        let mut retained = VecDeque::new();
        while let Some(item) = self.waiting.pop_front() {
            if remove(&item.0) {
                removed.push(item.0);
            } else {
                retained.push_back(item);
            }
        }
        self.waiting = retained;
        if self
            .current
            .as_ref()
            .is_some_and(|c| !c.started && c.value.as_ref().is_some_and(&mut remove))
        {
            if let Some(value) = self.current.take().and_then(|c| c.value) {
                removed.push(value);
            }
            if let Some((value, options, duration)) = self.waiting.pop_front() {
                self.current = Some(Alert::new(now, value, &options, duration));
            }
        }
        removed
    }
    pub fn clear(&mut self) {
        self.current = None;
        self.waiting.clear();
        self.tail_until = 0;
    }
    pub fn any_waiting(&self, mut predicate: impl FnMut(&T) -> bool) -> bool {
        self.current
            .as_ref()
            .and_then(|c| c.value.as_ref())
            .is_some_and(&mut predicate)
            || self.waiting.iter().any(|(v, _, _)| predicate(v))
    }
}

pub fn reminder_pattern(
    action: &crate::config::Action,
    count: usize,
    ticks: bool,
) -> crate::config::Action {
    if !ticks || count <= 1 {
        return action.clone();
    }
    let mut steps = action.steps();
    for _ in 0..count.saturating_sub(1).min(3) {
        steps.push(crate::config::Step {
            waveform: None,
            delay_ms: Some(120),
        });
        steps.push(crate::config::Step {
            waveform: Some("subtle_collision".into()),
            delay_ms: None,
        });
    }
    crate::config::Action {
        waveform: None,
        sequence: Some(steps),
    }
}

#[derive(Clone)]
struct Repeated<T> {
    event: AgentEvent,
    value: T,
    next: u64,
    count: u32,
    options: RepeatOptions,
}
#[derive(Clone)]
pub struct RepeatDue<T> {
    pub id: u64,
    pub value: T,
    pub number: u32,
    pub maximum: u32,
}
pub struct Repeater<T> {
    entries: BTreeMap<u64, Repeated<T>>,
    id: u64,
    foreground: String,
    entered: u64,
}
impl<T> Default for Repeater<T> {
    fn default() -> Self {
        Self {
            entries: BTreeMap::new(),
            id: 0,
            foreground: String::new(),
            entered: 0,
        }
    }
}
impl<T: Clone> Repeater<T> {
    pub fn is_empty(&self) -> bool {
        self.entries.is_empty()
    }
    pub fn register(&mut self, now: u64, event: &AgentEvent, value: T, options: &RepeatOptions) {
        if !options.enabled || event.session_id.is_empty() {
            return;
        }
        if self.entries.len() >= 128 {
            self.entries.pop_first();
        }
        self.id += 1;
        self.entries.insert(
            self.id,
            Repeated {
                event: event.clone(),
                value,
                next: now + options.interval_sec * 1000,
                count: 0,
                options: options.clone(),
            },
        );
    }
    pub fn observe(&mut self, source: &str, session: &str) {
        if !session.is_empty() {
            self.entries
                .retain(|_, r| r.event.source != source || r.event.session_id != session);
        }
    }
    pub fn valid(&self, id: u64) -> bool {
        id == 0 || self.entries.contains_key(&id)
    }
    pub fn clear(&mut self) {
        self.entries.clear();
    }
    pub fn prune(&mut self, mut outstanding: impl FnMut(u64) -> bool) {
        self.entries
            .retain(|id, r| r.count < r.options.max_repeats || outstanding(*id));
    }
    pub fn tick(
        &mut self,
        now: u64,
        enabled: bool,
        process: &str,
        idle_ms: u64,
        targets: &[String],
        defer: bool,
    ) -> Vec<RepeatDue<T>> {
        if !enabled {
            self.clear();
            return vec![];
        }
        let target = targets.iter().any(|n| n.eq_ignore_ascii_case(process));
        if !self.foreground.eq_ignore_ascii_case(process) {
            self.foreground = process.into();
            self.entered = now;
        }
        if target && now.saturating_sub(idle_ms) > self.entered {
            self.clear();
            return vec![];
        }
        if defer {
            return vec![];
        }
        let mut due = Vec::new();
        for (id, r) in &mut self.entries {
            if r.count >= r.options.max_repeats || now < r.next {
                continue;
            }
            r.count += 1;
            r.next = now + r.options.interval_sec * 1000;
            due.push(RepeatDue {
                id: *id,
                value: r.value.clone(),
                number: r.count,
                maximum: r.options.max_repeats,
            });
        }
        due
    }
}

#[derive(Clone, Copy, Debug, Default)]
pub struct MouseActivity {
    pub last_input_ms: u64,
    pub activation: u64,
    pub activated_at_ms: u64,
}
impl MouseActivity {
    pub fn idle(&self, now: u64, idle_sec: u64) -> bool {
        now.saturating_sub(self.last_input_ms) >= idle_sec * 1000
    }
}
/// Stack-only model of the tracker; native adapters publish snapshots atomically.
pub struct ActivityTracker {
    pub snapshot: MouseActivity,
    point: (i32, i32),
    delta: (i64, i64),
}
impl ActivityTracker {
    pub fn new(now: u64) -> Self {
        Self {
            snapshot: MouseActivity {
                last_input_ms: now,
                ..MouseActivity::default()
            },
            point: (0, 0),
            delta: (0, 0),
        }
    }
    pub fn observe(
        &mut self,
        now: u64,
        x: i32,
        y: i32,
        movement: bool,
        monitor: bool,
        distance: u64,
    ) {
        self.snapshot.last_input_ms = now;
        if monitor {
            self.delta.0 = self.delta.0.saturating_add(x as i64 - self.point.0 as i64);
            self.delta.1 = self.delta.1.saturating_add(y as i64 - self.point.1 as i64);
            let squared = self.delta.0 as f64 * self.delta.0 as f64
                + self.delta.1 as f64 * self.delta.1 as f64;
            if !movement || squared >= (distance * distance) as f64 {
                self.snapshot.activation += 1;
                self.snapshot.activated_at_ms = now;
                self.delta = (0, 0);
            }
        } else {
            self.delta = (0, 0);
        }
        self.point = (x, y);
    }
}
#[derive(Clone)]
pub struct Pending<T> {
    pub id: u64,
    pub event: AgentEvent,
    pub value: T,
    pub key: String,
    pub created: u64,
    pub reaction_until: u64,
    pub expires: u64,
}
#[derive(Clone)]
pub struct ReminderChange<T> {
    pub pending: Pending<T>,
    pub result: &'static str,
    pub reason: &'static str,
}
pub struct PendingReminders<T> {
    items: Vec<Pending<T>>,
    signals: BTreeMap<String, AgentEvent>,
    changes: Vec<ReminderChange<T>>,
    id: u64,
    last_activation: u64,
    due: Option<(u64, u64)>,
    queued: Option<Vec<u64>>,
}
impl<T> Default for PendingReminders<T> {
    fn default() -> Self {
        Self {
            items: vec![],
            signals: BTreeMap::new(),
            changes: vec![],
            id: 0,
            last_activation: 0,
            due: None,
            queued: None,
        }
    }
}
impl<T: Clone> PendingReminders<T> {
    pub fn len(&self) -> usize {
        self.items.len()
    }
    pub fn is_empty(&self) -> bool {
        self.items.is_empty()
    }
    pub fn register(&mut self, now: u64, event: &AgentEvent, value: T, options: &ReminderOptions) {
        let key = event.key();
        if !options.enabled || !options.events.get(&key).copied().unwrap_or(false) {
            return;
        }
        if event.attention()
            && !event.session_id.is_empty()
            && self.signals.get(&event.identity()).is_some_and(|s| {
                if s.kind == AgentKind::CancelSignal {
                    s.at_ms >= event.at_ms
                } else {
                    s.at_ms > event.at_ms
                }
            })
        {
            return;
        }
        if self.items.len() >= 128 {
            let id = self.items[0].id;
            self.remove(id, "expired", "capacity");
        }
        self.id += 1;
        let item = Pending {
            id: self.id,
            event: event.clone(),
            value,
            key,
            created: now,
            reaction_until: now + options.reaction_window_ms,
            expires: now
                + if event.attention() {
                    options.max_pending_min
                } else {
                    options.stop_expire_min
                } * 60000,
        };
        self.changes.push(ReminderChange {
            pending: item.clone(),
            result: "pending",
            reason: "idle",
        });
        self.items.push(item);
    }
    pub fn observe(&mut self, event: &AgentEvent) {
        if event.session_id.is_empty() {
            return;
        }
        let handled = event.kind == AgentKind::CancelSignal;
        if !handled
            && event.hook_event_name != "Stop"
            && !matches!(
                event.kind,
                AgentKind::AgentDone | AgentKind::AgentApproval | AgentKind::AgentQuestion
            )
        {
            return;
        }
        if self.signals.len() >= 4096 && !self.signals.contains_key(&event.identity()) {
            self.signals.pop_first();
        }
        if self
            .signals
            .get(&event.identity())
            .is_none_or(|s| s.at_ms <= event.at_ms)
        {
            self.signals.insert(event.identity(), event.clone());
        }
        let ids: Vec<_> = self
            .items
            .iter()
            .filter(|p| {
                p.event.source == event.source
                    && p.event.session_id == event.session_id
                    && p.event.attention()
            })
            .map(|p| p.id)
            .collect();
        for id in ids {
            self.remove(
                id,
                "cancelled",
                if handled { "handled" } else { "superseded" },
            );
        }
    }
    fn remove(&mut self, id: u64, result: &'static str, reason: &'static str) {
        if let Some(index) = self.items.iter().position(|p| p.id == id) {
            self.changes.push(ReminderChange {
                pending: self.items.remove(index),
                result,
                reason,
            });
        }
        if self.items.is_empty() {
            self.queued = None;
            self.due = None;
        }
    }
    pub fn clear(&mut self, reason: &'static str) {
        let ids: Vec<_> = self.items.iter().map(|p| p.id).collect();
        for id in ids {
            self.remove(id, "cancelled", reason);
        }
        self.queued = None;
        self.due = None;
    }
    pub fn current(&self, ids: Option<&[u64]>) -> Vec<Pending<T>> {
        let mut items: Vec<_> = self
            .items
            .iter()
            .filter(|p| ids.is_none_or(|ids| ids.contains(&p.id)))
            .cloned()
            .collect();
        items.sort_by_key(|p| {
            (
                match p.key.as_str() {
                    "approval" => 0,
                    "question" => 1,
                    "idle" => 2,
                    "stop" => 3,
                    _ => 4,
                },
                std::cmp::Reverse(p.created),
            )
        });
        items
    }
    pub fn tick(&mut self, now: u64, mouse: MouseActivity, options: &ReminderOptions) {
        let expired: Vec<_> = self
            .items
            .iter()
            .filter(|p| now >= p.expires)
            .map(|p| p.id)
            .collect();
        for id in expired {
            self.remove(id, "expired", "timeout");
        }
        if mouse.activation == self.last_activation {
            return;
        }
        self.last_activation = mouse.activation;
        let acknowledged: Vec<_> = self
            .items
            .iter()
            .filter(|p| {
                p.reaction_until > p.created
                    && mouse.activated_at_ms >= p.created
                    && mouse.activated_at_ms <= p.reaction_until
            })
            .map(|p| p.id)
            .collect();
        for id in acknowledged {
            self.remove(id, "acknowledged", "reaction");
        }
        if self
            .items
            .iter()
            .any(|p| mouse.activated_at_ms >= p.created)
            && self.due.is_none()
        {
            self.due = Some((
                mouse.activated_at_ms + options.activate_delay_ms,
                mouse.activated_at_ms,
            ));
        }
    }
    pub fn take_due(&mut self, now: u64) -> Vec<Pending<T>> {
        if self.queued.is_some() || self.due.is_none_or(|(due, _)| now < due) {
            return vec![];
        }
        let (_, activation) = self.due.take().expect("due checked");
        let batch: Vec<_> = self
            .current(None)
            .into_iter()
            .filter(|p| p.created <= activation)
            .collect();
        if !batch.is_empty() {
            self.queued = Some(batch.iter().map(|p| p.id).collect());
        }
        batch
    }
    pub fn complete(&mut self, ids: &[u64]) {
        for id in ids {
            self.remove(*id, "reminded", "mouse activation");
        }
        self.retry(ids);
    }
    pub fn retry(&mut self, ids: &[u64]) {
        if self.queued.as_deref() == Some(ids) {
            self.queued = None;
        }
    }
    pub fn changes(&mut self) -> Vec<ReminderChange<T>> {
        std::mem::take(&mut self.changes)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn reminder_ticks_are_capped_and_count_towards_alert_duration() {
        let base = crate::config::Action::wave("ringing");
        assert_eq!(reminder_pattern(&base, 12, false), base);
        assert_eq!(reminder_pattern(&base, 1, true), base);
        let pattern = reminder_pattern(&base, 12, true);
        assert_eq!(pattern.steps().len(), 7);
        assert_eq!(pattern.duration_ms(250), 1360);
    }
    use crate::agents::{AgentSettings, classify};
    fn e(hook: &str) -> AgentEvent {
        classify(
            "codex",
            &serde_json::json!({"hook_event_name":hook,"session_id":"s"}).to_string(),
            0,
            &AgentSettings::default(),
            false,
            "",
        )
        .unwrap()
    }
    #[test]
    fn high_gap_three_waiting_drop_oldest_duration_and_tail() {
        let mut q = AlertQueue::default();
        let o = Ducking::default();
        q.enqueue(0, "first", &o, 250);
        assert!(q.ducked(0));
        assert_eq!(q.start(149), None);
        assert_eq!(q.start(150), Some("first"));
        for v in ["old", "second", "third"] {
            assert!(q.enqueue(150, v, &o, 250).is_none());
        }
        assert_eq!(q.enqueue(150, "fourth", &o, 250), Some("old"));
        assert!(!q.complete(399, true));
        assert!(!q.complete(400, false));
        assert!(q.complete(400, true));
        assert_eq!(q.start(550), Some("second"));
        q.complete(800, true);
        assert_eq!(q.start(950), Some("third"));
        q.complete(1200, true);
        assert_eq!(q.start(1350), Some("fourth"));
        q.complete(1600, true);
        assert!(q.ducked(2199));
        assert!(!q.ducked(2200));
    }
    #[test]
    fn new_high_during_tail_extends_and_disabled_has_no_gap() {
        let mut q = AlertQueue::default();
        let mut o = Ducking::default();
        q.enqueue(0, 1, &o, 250);
        q.start(150);
        q.complete(400, true);
        q.enqueue(900, 2, &o, 250);
        assert_eq!(q.start(1049), None);
        assert_eq!(q.start(1050), Some(2));
        q.complete(1300, true);
        assert!(q.ducked(1899));
        assert!(!q.ducked(1900));
        o.enabled = false;
        q.enqueue(1900, 3, &o, 250);
        assert_eq!(q.start(1900), Some(3));
        assert!(!q.ducked(1900));
    }
    #[test]
    fn repeats_defer_limit_and_stop_on_matching_hook_or_fresh_foreground_input() {
        let mut r = Repeater::default();
        let o = RepeatOptions {
            enabled: true,
            interval_sec: 1,
            max_repeats: 2,
        };
        r.register(0, &e("PermissionRequest"), "x", &o);
        let targets = vec!["Code.exe".into()];
        assert!(r.tick(5000, true, "browser", 0, &targets, true).is_empty());
        assert_eq!(
            r.tick(5000, true, "browser", 0, &targets, false)[0].number,
            1
        );
        r.observe("claude", "s");
        assert_eq!(
            r.tick(6000, true, "Code.exe", 10000, &targets, false)[0].number,
            2
        );
        assert!(
            r.tick(6010, true, "Code.exe", 0, &targets, false)
                .is_empty()
        );
        assert!(!r.valid(1));
        r.register(7000, &e("PermissionRequest"), "y", &o);
        r.observe("codex", "s");
        assert!(!r.valid(2));
    }
    #[test]
    fn idle_boundary_jitter_displacement_click_and_reaction() {
        let mut t = ActivityTracker::new(0);
        assert!(!t.snapshot.idle(19999, 20));
        assert!(t.snapshot.idle(20000, 20));
        for n in 0..100 {
            t.observe(20001 + n, (n % 2) as i32, 0, true, true, 15);
        }
        assert_eq!(t.snapshot.activation, 0);
        t.observe(20200, 8, 0, true, true, 15);
        t.observe(20201, 15, 0, true, true, 15);
        assert_eq!(t.snapshot.activation, 1);
        let mut p = PendingReminders::default();
        let o = ReminderOptions::default();
        p.register(30000, &e("PermissionRequest"), "x", &o);
        p.tick(
            31999,
            MouseActivity {
                activation: 2,
                activated_at_ms: 31999,
                ..MouseActivity::default()
            },
            &o,
        );
        assert!(p.is_empty());
        assert_eq!(p.changes().last().unwrap().result, "acknowledged");
    }
    #[test]
    fn reminder_delay_priority_handled_superseded_expiry_and_off() {
        let mut p = PendingReminders::default();
        let o = ReminderOptions {
            reaction_window_ms: 0,
            ..ReminderOptions::default()
        };
        let approval = e("PermissionRequest");
        p.register(0, &approval, "approval", &o);
        p.tick(
            3000,
            MouseActivity {
                activation: 1,
                activated_at_ms: 3000,
                ..MouseActivity::default()
            },
            &o,
        );
        assert!(p.take_due(3399).is_empty());
        let batch = p.take_due(3400);
        assert_eq!(batch[0].value, "approval");
        assert!(p.take_due(3500).is_empty());
        p.complete(&[batch[0].id]);
        assert!(p.is_empty());
        p.register(4000, &approval, "a", &o);
        let mut cancel = e("PostToolUse");
        cancel.at_ms = 4001;
        p.observe(&cancel);
        p.register(4002, &approval, "old", &o);
        assert!(p.is_empty());
        let mut newer = approval.clone();
        newer.at_ms = 5000;
        p.register(5000, &newer, "new", &o);
        let mut stop = e("Stop");
        stop.at_ms = 5001;
        p.observe(&stop);
        assert!(p.is_empty());
        newer.at_ms = 6000;
        p.register(6000, &newer, "expiry", &o);
        p.tick(6000 + 30 * 60000, MouseActivity::default(), &o);
        assert!(p.is_empty());
        assert_eq!(p.changes().last().unwrap().result, "expired");
        newer.at_ms = 2000000;
        p.register(2000000, &newer, "off", &o);
        p.clear("off");
        assert_eq!(p.changes().last().unwrap().reason, "off");
    }
}
