//! Native adapters. Callbacks never perform HTTP, logging or blocking sends.
use jwhaptic_core::{
    rules::MouseInput,
    scheduling::{ActivityTracker, MouseActivity},
};
use serde::Serialize;
use std::{
    collections::VecDeque,
    sync::{
        Arc, Mutex, OnceLock,
        atomic::{AtomicBool, AtomicU64, Ordering},
    },
    time::Instant,
};

pub fn now_ms() -> u64 {
    static START: OnceLock<Instant> = OnceLock::new();
    START.get_or_init(Instant::now).elapsed().as_millis() as u64
}
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Foreground {
    pub window: u64,
    pub process_name: String,
    pub fullscreen: bool,
}
pub trait InputHook: Send {
    fn stop(&mut self);
}
pub trait ForegroundObserver: Send + Sync {
    fn current(&self, ignore_self: bool) -> Option<Foreground>;
    fn idle_ms(&self) -> u64;
}
pub struct NativeObserver;
impl ForegroundObserver for NativeObserver {
    fn current(&self, ignore_self: bool) -> Option<Foreground> {
        foreground(ignore_self)
    }
    fn idle_ms(&self) -> u64 {
        system_idle_ms()
    }
}
struct Queues {
    input: VecDeque<MouseInput>,
    overflow: VecDeque<MouseInput>,
}
pub struct InputBuffer {
    queues: Mutex<Queues>,
    tracker: Mutex<ActivityTracker>,
    pub monitor: AtomicBool,
    pub distance: AtomicU64,
    last: AtomicU64,
    activation: AtomicU64,
    activated_at: AtomicU64,
    sequence: AtomicU64,
    pub dropped: AtomicU64,
    pub foreground_dirty: AtomicBool,
    pub alive: AtomicBool,
}
impl InputBuffer {
    pub fn new() -> Arc<Self> {
        Arc::new(Self {
            queues: Mutex::new(Queues {
                input: VecDeque::with_capacity(32),
                overflow: VecDeque::with_capacity(32),
            }),
            tracker: Mutex::new(ActivityTracker::new(now_ms())),
            monitor: AtomicBool::new(false),
            distance: AtomicU64::new(15),
            last: AtomicU64::new(now_ms()),
            activation: AtomicU64::new(0),
            activated_at: AtomicU64::new(0),
            sequence: AtomicU64::new(0),
            dropped: AtomicU64::new(0),
            foreground_dirty: AtomicBool::new(true),
            alive: AtomicBool::new(false),
        })
    }
    pub fn observe(&self, at: u64, x: i32, y: i32, movement: bool) {
        self.last.store(at, Ordering::Release);
        if let Ok(mut tracker) = self.tracker.try_lock() {
            tracker.observe(
                at,
                x,
                y,
                movement,
                self.monitor.load(Ordering::Relaxed),
                self.distance.load(Ordering::Relaxed),
            );
            self.sequence.fetch_add(1, Ordering::AcqRel);
            self.activation
                .store(tracker.snapshot.activation, Ordering::Relaxed);
            self.activated_at
                .store(tracker.snapshot.activated_at_ms, Ordering::Relaxed);
            self.sequence.fetch_add(1, Ordering::Release);
        }
    }
    pub fn activity(&self) -> MouseActivity {
        loop {
            let before = self.sequence.load(Ordering::Acquire);
            if before & 1 != 0 {
                std::hint::spin_loop();
                continue;
            }
            let snapshot = MouseActivity {
                last_input_ms: self.last.load(Ordering::Acquire),
                activation: self.activation.load(Ordering::Relaxed),
                activated_at_ms: self.activated_at.load(Ordering::Relaxed),
            };
            if before == self.sequence.load(Ordering::Acquire) {
                return snapshot;
            }
        }
    }
    pub fn push(&self, input: MouseInput) {
        if let Ok(mut q) = self.queues.try_lock() {
            if q.input.len() >= 32 {
                if let Some(old) = q.input.pop_front() {
                    if q.overflow.len() >= 32 {
                        q.overflow.pop_front();
                    }
                    q.overflow.push_back(old);
                }
                self.dropped.fetch_add(1, Ordering::Relaxed);
            }
            q.input.push_back(input);
        } else {
            self.dropped.fetch_add(1, Ordering::Relaxed);
        }
    }
    pub fn drain(&self) -> (Vec<MouseInput>, Vec<MouseInput>, u64) {
        let mut q = self.queues.lock().unwrap_or_else(|p| p.into_inner());
        (
            q.input.drain(..).collect(),
            q.overflow.drain(..).collect(),
            self.dropped.swap(0, Ordering::AcqRel),
        )
    }
}

#[cfg(target_os = "macos")]
pub mod macos;
#[cfg(windows)]
pub mod windows;

#[cfg(target_os = "macos")]
pub use macos::{foreground, start_hook, system_idle_ms, thresholds};
#[cfg(windows)]
pub use windows::{foreground, start_hook, system_idle_ms, thresholds};
#[cfg(not(any(windows, target_os = "macos")))]
pub fn start_hook(_: Arc<InputBuffer>) -> Result<Box<dyn InputHook>, String> {
    Err("This app supports Windows and macOS".into())
}
#[cfg(not(any(windows, target_os = "macos")))]
pub fn foreground(_: bool) -> Option<Foreground> {
    None
}
#[cfg(not(any(windows, target_os = "macos")))]
pub fn system_idle_ms() -> u64 {
    u64::MAX
}
#[cfg(not(any(windows, target_os = "macos")))]
pub fn thresholds() -> jwhaptic_core::rules::GestureThresholds {
    jwhaptic_core::rules::GestureThresholds::default()
}
