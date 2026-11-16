use jwhaptic_core::scheduling::ActivityTracker;
use std::{
    alloc::{GlobalAlloc, Layout, System},
    cell::Cell,
};

thread_local! {
    static MEASURING: Cell<bool> = const { Cell::new(false) };
    static ALLOCATIONS: Cell<usize> = const { Cell::new(0) };
}
struct CountingAllocator;
unsafe impl GlobalAlloc for CountingAllocator {
    unsafe fn alloc(&self, layout: Layout) -> *mut u8 {
        if MEASURING.try_with(Cell::get).unwrap_or(false) {
            let _ = ALLOCATIONS.try_with(|n| n.set(n.get() + 1));
        }
        unsafe { System.alloc(layout) }
    }
    unsafe fn dealloc(&self, pointer: *mut u8, layout: Layout) {
        unsafe { System.dealloc(pointer, layout) }
    }
}
#[global_allocator]
static ALLOCATOR: CountingAllocator = CountingAllocator;

#[test]
fn r01_idle_boundary_jitter_click_and_zero_allocations() {
    let mut tracker = ActivityTracker::new(0);
    tracker.observe(0, 0, 0, true, false, 15);
    assert!(!tracker.snapshot.idle(19999, 20));
    assert!(tracker.snapshot.idle(20000, 20));
    for _ in 0..100 {
        tracker.observe(20000, 1, 1, true, true, 15);
        tracker.observe(20000, 0, 0, true, true, 15);
    }
    assert_eq!(tracker.snapshot.activation, 0);
    assert!(!tracker.snapshot.idle(20000, 20));
    tracker.observe(20000, 8, 0, true, true, 15);
    assert_eq!(tracker.snapshot.activation, 0);
    tracker.observe(20000, 15, 0, true, true, 15);
    assert_eq!(tracker.snapshot.activation, 1);
    tracker.observe(20000, 15, 0, false, true, 15);
    assert_eq!(tracker.snapshot.activation, 2);
    ALLOCATIONS.set(0);
    MEASURING.set(true);
    for x in 0..10000 {
        tracker.observe(20000, x, 0, true, false, 15);
    }
    MEASURING.set(false);
    assert_eq!(ALLOCATIONS.get(), 0);
}
