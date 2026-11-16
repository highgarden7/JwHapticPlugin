//! Pure data and deterministic logic. No OS APIs, filesystem, HTTP, or runtime.
pub mod agents;
pub mod config;
pub mod rules;
pub mod scheduling;

/// Future state machines receive a monotonic clock instead of reading OS time.
pub trait Clock {
    fn now_ms(&self) -> u64;
}
