//! Pure data and deterministic logic. No OS APIs, filesystem, HTTP, or runtime.
pub mod config;

/// Future state machines receive a monotonic clock instead of reading OS time.
pub trait Clock {
    fn now_ms(&self) -> u64;
}

/// Reserved for subsequent steps; no mouse matching is implemented in Step 1.
pub mod rules {}
/// Reserved for subsequent steps; no classification is implemented in Step 1.
pub mod classifier {}
/// Reserved for subsequent steps; no ducking/reminder scheduling in Step 1.
pub mod dispatcher {}
