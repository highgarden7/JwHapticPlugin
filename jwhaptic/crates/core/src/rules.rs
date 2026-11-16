use crate::config::WheelSettings;
use serde::{Deserialize, Serialize};
use std::collections::VecDeque;
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub enum InputKind {
    LeftDown,
    LeftUp,
    RightDown,
    RightUp,
    MiddleDown,
    MiddleUp,
    X1Down,
    X1Up,
    X2Down,
    X2Up,
    WheelUp,
    WheelDown,
    Move,
}
impl InputKind {
    pub fn trigger(self) -> Option<&'static str> {
        match self {
            Self::LeftDown => Some("LeftDown"),
            Self::LeftUp => Some("LeftUp"),
            Self::RightDown => Some("RightDown"),
            Self::RightUp => Some("RightUp"),
            Self::MiddleDown => Some("MiddleDown"),
            Self::X1Down => Some("X1Down"),
            Self::X2Down => Some("X2Down"),
            Self::WheelUp => Some("WheelUp"),
            Self::WheelDown => Some("WheelDown"),
            _ => None,
        }
    }
    pub fn release(self) -> Option<Self> {
        match self {
            Self::LeftDown => Some(Self::LeftUp),
            Self::RightDown => Some(Self::RightUp),
            Self::MiddleDown => Some(Self::MiddleUp),
            Self::X1Down => Some(Self::X1Up),
            Self::X2Down => Some(Self::X2Up),
            _ => None,
        }
    }
}
#[derive(Clone, Copy, Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MouseInput {
    pub kind: InputKind,
    pub at_ms: u64,
    pub x: i32,
    pub y: i32,
    pub modifiers: u8,
}
#[derive(Clone, Copy, Debug)]
pub struct Triggered {
    pub trigger: &'static str,
    pub input: MouseInput,
}
#[derive(Clone, Copy, Debug)]
pub struct GestureThresholds {
    pub double_ms: u64,
    pub double_x: i32,
    pub double_y: i32,
    pub drag_x: i32,
    pub drag_y: i32,
}
impl Default for GestureThresholds {
    fn default() -> Self {
        Self {
            double_ms: 500,
            double_x: 4,
            double_y: 4,
            drag_x: 4,
            drag_y: 4,
        }
    }
}
pub struct Gestures {
    thresholds: GestureThresholds,
    down: Option<MouseInput>,
    click: Option<MouseInput>,
    drag_down: Option<MouseInput>,
    moved: bool,
    long_fired: bool,
    released: bool,
    dragging: bool,
}
impl Gestures {
    pub fn new(thresholds: GestureThresholds) -> Self {
        Self {
            thresholds,
            down: None,
            click: None,
            drag_down: None,
            moved: false,
            long_fired: false,
            released: false,
            dragging: false,
        }
    }
    pub fn reset(&mut self) {
        *self = Self::new(self.thresholds);
    }
    pub fn process(&mut self, input: MouseInput) -> Vec<Triggered> {
        let mut emitted = Vec::with_capacity(2);
        if let Some(trigger) = input.kind.trigger() {
            emitted.push(Triggered { trigger, input });
        }
        if self.drag_down.is_none() && input.kind.release().is_some() {
            self.drag_down = Some(input);
            self.dragging = false;
        }
        match input.kind {
            InputKind::LeftDown => {
                let double = self.released
                    && self.click.is_some_and(|c| {
                        input.at_ms.saturating_sub(c.at_ms) <= self.thresholds.double_ms
                            && (input.x as i64 - c.x as i64).abs()
                                <= (self.thresholds.double_x / 2).max(1) as i64
                            && (input.y as i64 - c.y as i64).abs()
                                <= (self.thresholds.double_y / 2).max(1) as i64
                    });
                self.down = Some(input);
                self.moved = false;
                self.long_fired = false;
                self.released = false;
                self.click = if double { None } else { Some(input) };
                if double {
                    emitted.push(Triggered {
                        trigger: "DoubleClick",
                        input,
                    });
                }
            }
            InputKind::Move => {
                if self.down.is_some_and(|d| input.x != d.x || input.y != d.y) {
                    self.moved = true;
                }
                if !self.dragging
                    && self.drag_down.is_some_and(|d| {
                        (input.x as i64 - d.x as i64).abs() >= self.thresholds.drag_x.max(1) as i64
                            || (input.y as i64 - d.y as i64).abs()
                                >= self.thresholds.drag_y.max(1) as i64
                    })
                {
                    self.dragging = true;
                    self.click = None;
                    emitted.push(Triggered {
                        trigger: "DragStart",
                        input,
                    });
                }
            }
            InputKind::LeftUp => {
                self.released = self.down.is_some() && !self.dragging;
                self.down = None;
            }
            _ => {}
        }
        if self
            .drag_down
            .is_some_and(|d| d.kind.release() == Some(input.kind))
        {
            if self.dragging {
                emitted.push(Triggered {
                    trigger: "DragEnd",
                    input,
                });
            }
            self.drag_down = None;
            self.dragging = false;
        }
        emitted
    }
    pub fn tick(&mut self, now: u64, long_ms: u64) -> Option<Triggered> {
        if let Some(mut input) = self
            .down
            .filter(|d| !self.moved && !self.long_fired && now.saturating_sub(d.at_ms) >= long_ms)
        {
            self.long_fired = true;
            self.click = None;
            input.at_ms = now;
            Some(Triggered {
                trigger: "LongPress",
                input,
            })
        } else {
            None
        }
    }
}
#[derive(Default)]
pub struct Wheel {
    ticks: VecDeque<u64>,
    last: Option<u64>,
    fast: bool,
}
impl Wheel {
    pub fn reset(&mut self) {
        self.ticks.clear();
        self.last = None;
        self.fast = false;
    }
    pub fn tick(&mut self, now: u64, settings: &WheelSettings) -> bool {
        while self
            .ticks
            .front()
            .is_some_and(|t| now.saturating_sub(*t) > settings.window_ms)
        {
            self.ticks.pop_front();
        }
        if self
            .last
            .is_some_and(|t| now.saturating_sub(t) >= settings.stop_ms)
        {
            self.reset();
        }
        self.ticks.push_back(now);
        self.last = Some(now);
        self.fast |= self.ticks.len() > settings.slow_ticks;
        !self.fast
    }
    pub fn stopped(&mut self, now: u64, settings: &WheelSettings) -> bool {
        if self
            .last
            .is_none_or(|t| now.saturating_sub(t) < settings.stop_ms)
        {
            return false;
        }
        let fast = self.fast;
        self.reset();
        fast
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn e(kind: InputKind, at_ms: u64, x: i32) -> MouseInput {
        MouseInput {
            kind,
            at_ms,
            x,
            y: 0,
            modifiers: 0,
        }
    }
    #[test]
    fn immediate_double_and_long_once() {
        let mut g = Gestures::new(GestureThresholds::default());
        assert_eq!(
            g.process(e(InputKind::LeftDown, 0, 0))[0].trigger,
            "LeftDown"
        );
        g.process(e(InputKind::LeftUp, 20, 0));
        assert_eq!(
            g.process(e(InputKind::LeftDown, 100, 0))
                .iter()
                .map(|e| e.trigger)
                .collect::<Vec<_>>(),
            ["LeftDown", "DoubleClick"]
        );
        assert!(g.tick(599, 500).is_none());
        assert_eq!(g.tick(600, 500).unwrap().trigger, "LongPress");
        assert!(g.tick(700, 500).is_none());
    }
    #[test]
    fn movement_cancels_long_and_drag_ends() {
        let mut g = Gestures::new(GestureThresholds::default());
        g.process(e(InputKind::LeftDown, 0, 0));
        g.process(e(InputKind::Move, 10, 1));
        assert!(g.tick(600, 500).is_none());
        assert_eq!(g.process(e(InputKind::Move, 20, 4))[0].trigger, "DragStart");
        assert_eq!(
            g.process(e(InputKind::LeftUp, 30, 4))
                .last()
                .unwrap()
                .trigger,
            "DragEnd"
        );
    }
    #[test]
    fn wheel_latches_until_one_stop() {
        let mut w = Wheel::default();
        let s = WheelSettings::default();
        for n in 0..4 {
            assert!(w.tick(n * 10, &s));
        }
        assert!(!w.tick(45, &s));
        assert!(!w.tick(100, &s));
        assert!(!w.stopped(249, &s));
        assert!(w.stopped(250, &s));
        assert!(!w.stopped(251, &s));
    }
    #[test]
    fn profiles_override_exact_modifiers_including_disabled() {
        use crate::config::*;
        let mut c = Config::default();
        let mut p = Profile {
            name: "Code".into(),
            r#match: Some(ProfileMatch {
                process_names: vec!["Code.exe".into()],
            }),
            rules: vec![],
            ..Profile::default()
        };
        p.rules.push(Rule {
            enabled: false,
            ..Rule::default()
        });
        c.profiles.push(p);
        let p = c.profile("CODE.EXE");
        assert!(!c.resolve(p, "LeftDown", 0).unwrap().enabled);
        assert!(c.resolve(p, "LeftUp", 0).is_some());
        assert!(c.resolve(p, "LeftDown", 1).is_none());
    }
}
