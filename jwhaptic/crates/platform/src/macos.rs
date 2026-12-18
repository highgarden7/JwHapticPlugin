//! Listen-only event tap. No keyboard hook and no event suppression.
use crate::{Foreground, InputBuffer, InputHook, now_ms};
use core_foundation::{
    base::{CFType, TCFType},
    dictionary::{CFDictionary, CFDictionaryRef},
    number::CFNumber,
    runloop::{CFRunLoop, kCFRunLoopCommonModes, kCFRunLoopDefaultMode},
    string::{CFString, CFStringRef},
};
use core_graphics::{
    display::CGDisplay,
    event::{
        CGEvent, CGEventFlags, CGEventTap, CGEventTapLocation, CGEventTapOptions,
        CGEventTapPlacement, CGEventType, CallbackResult, EventField,
    },
    event_source::{CGEventSource, CGEventSourceStateID},
    window::*,
};
use jwhaptic_core::rules::{GestureThresholds, InputKind, MouseInput};
use objc2::{class, msg_send, rc::autoreleasepool, runtime::AnyObject};
use std::{
    ffi::CStr,
    sync::{
        Arc,
        atomic::{AtomicU32, Ordering},
    },
    thread,
    time::Duration,
};
#[link(name = "ApplicationServices", kind = "framework")]
unsafe extern "C" {
    fn CGEventSourceSecondsSinceLastEventType(state: i32, event_type: u32) -> f64;
}
#[link(name = "AppKit", kind = "framework")]
unsafe extern "C" {}
struct Hook {
    loop_: CFRunLoop,
    thread: Option<thread::JoinHandle<()>>,
}
impl InputHook for Hook {
    fn stop(&mut self) {
        self.loop_.stop();
        if let Some(t) = self.thread.take()
            && t.join().is_err()
        {
            tracing::error!("macOS event tap thread panicked");
        }
    }
}
impl Drop for Hook {
    fn drop(&mut self) {
        self.stop();
    }
}
pub fn start_hook(buffer: Arc<InputBuffer>) -> Result<Box<dyn InputHook>, String> {
    let (ready, receiver) = std::sync::mpsc::sync_channel(1);
    let thread=thread::Builder::new().name("JwHaptic event tap".into()).spawn(move || {
        if let Ok(source)=CGEventSource::new(CGEventSourceStateID::CombinedSessionState)
            && let Ok(event)=CGEvent::new(source) {
            let point=event.location();buffer.observe(now_ms(),point.x as i32,point.y as i32,true);
        }
        let state=buffer.clone(); let buttons=AtomicU32::new(0);
        let events=vec![CGEventType::LeftMouseDown,CGEventType::LeftMouseUp,CGEventType::RightMouseDown,CGEventType::RightMouseUp,CGEventType::MouseMoved,CGEventType::LeftMouseDragged,CGEventType::RightMouseDragged,CGEventType::OtherMouseDown,CGEventType::OtherMouseUp,CGEventType::OtherMouseDragged,CGEventType::ScrollWheel];
        let tap=CGEventTap::new(CGEventTapLocation::HID,CGEventTapPlacement::HeadInsertEventTap,CGEventTapOptions::ListenOnly,events,move |_,kind,event| {
            // Private-state events are explicitly synthesized CGEvents.
            if event.get_integer_value_field(EventField::EVENT_SOURCE_STATE_ID)==-1 { return CallbackResult::Keep; }
            let at_ms=now_ms(); let point=event.location(); let x=point.x as i32; let y=point.y as i32;
            let movement=matches!(kind,CGEventType::MouseMoved|CGEventType::LeftMouseDragged|CGEventType::RightMouseDragged|CGEventType::OtherMouseDragged);
            state.observe(at_ms,x,y,movement);
            if movement && buttons.load(Ordering::Relaxed)==0 { return CallbackResult::Keep; }
            let flags=event.get_flags(); let modifiers=u8::from(flags.contains(CGEventFlags::CGEventFlagControl)) | (u8::from(flags.contains(CGEventFlags::CGEventFlagShift))<<1) | (u8::from(flags.contains(CGEventFlags::CGEventFlagAlternate))<<2);
            let button=event.get_integer_value_field(EventField::MOUSE_EVENT_BUTTON_NUMBER);
            let (input,bit,down)=match kind {
                CGEventType::LeftMouseDown=>(Some(InputKind::LeftDown),1,true),CGEventType::LeftMouseUp=>(Some(InputKind::LeftUp),1,false),
                CGEventType::RightMouseDown=>(Some(InputKind::RightDown),2,true),CGEventType::RightMouseUp=>(Some(InputKind::RightUp),2,false),
                CGEventType::OtherMouseDown=>(match button {2=>Some(InputKind::MiddleDown),3=>Some(InputKind::X1Down),4=>Some(InputKind::X2Down),_=>None},1u32.checked_shl(button as u32).unwrap_or(0),true),
                CGEventType::OtherMouseUp=>(match button {2=>Some(InputKind::MiddleUp),3=>Some(InputKind::X1Up),4=>Some(InputKind::X2Up),_=>None},1u32.checked_shl(button as u32).unwrap_or(0),false),
                _ if movement=>(Some(InputKind::Move),0,false),_=>(None,0,false),
            };
            if bit!=0 { if down { buttons.fetch_or(bit,Ordering::Relaxed); } else { buttons.fetch_and(!bit,Ordering::Relaxed); } }
            let emit=|kind| state.push(MouseInput {kind,at_ms,x,y,modifiers});
            if matches!(kind,CGEventType::ScrollWheel) { let delta=event.get_integer_value_field(EventField::SCROLL_WHEEL_EVENT_DELTA_AXIS_1); for _ in 0..delta.unsigned_abs().min(128) { emit(if delta>0 {InputKind::WheelUp} else {InputKind::WheelDown}); } }
            else if let Some(input)=input { emit(input); }
            CallbackResult::Keep
        });
        let Ok(tap)=tap else { let _=ready.send(Err("macOS 입력 모니터링 권한이 필요합니다. 시스템 설정에서 highgardenHaptic을 허용한 뒤 다시 실행하세요.".to_string())); return; };
        let Ok(source)=tap.mach_port().create_runloop_source(0) else { let _=ready.send(Err("이벤트 루프를 생성하지 못했습니다".into())); return; };
        let run_loop=CFRunLoop::get_current(); unsafe { run_loop.add_source(&source,kCFRunLoopCommonModes); } tap.enable(); buffer.alive.store(true,Ordering::Release); let _=ready.send(Ok(run_loop.clone()));
        // A short run-in-mode permits re-enabling a tap disabled by the OS.
        loop { if matches!(CFRunLoop::run_in_mode(unsafe {kCFRunLoopDefaultMode},Duration::from_millis(100),false),core_foundation::runloop::CFRunLoopRunResult::Stopped) { break; } tap.enable(); }
        buffer.alive.store(false,Ordering::Release);
    }).map_err(|e|e.to_string())?;
    match receiver.recv().map_err(|e| e.to_string())? {
        Ok(loop_) => Ok(Box::new(Hook {
            loop_,
            thread: Some(thread),
        })),
        Err(e) => {
            let _ = thread.join();
            Err(e)
        }
    }
}
unsafe fn string(object: *mut AnyObject) -> String {
    if object.is_null() {
        return String::new();
    }
    let text: *const std::ffi::c_char = unsafe { msg_send![object, UTF8String] };
    if text.is_null() {
        String::new()
    } else {
        unsafe { CStr::from_ptr(text) }
            .to_string_lossy()
            .into_owned()
    }
}
fn number(dict: &CFDictionary<CFString, CFType>, key: CFStringRef) -> Option<i64> {
    let key = unsafe { CFString::wrap_under_get_rule(key) };
    dict.find(&key)?.downcast::<CFNumber>()?.to_i64()
}
pub fn foreground(ignore_self: bool) -> Option<Foreground> {
    autoreleasepool(|_| unsafe {
        let workspace: *mut AnyObject = msg_send![class!(NSWorkspace), sharedWorkspace];
        let app: *mut AnyObject = msg_send![workspace, frontmostApplication];
        if app.is_null() {
            return Some(Foreground::default());
        }
        let pid: i32 = msg_send![app, processIdentifier];
        if ignore_self && pid as u32 == std::process::id() {
            return None;
        }
        let bundle: *mut AnyObject = msg_send![app, bundleIdentifier];
        let bundle = string(bundle);
        // Stable aliases let imported Windows process profiles work on macOS.
        let process_name = match bundle.as_str() {
            "com.microsoft.VSCode" => "Code.exe".into(),
            "com.google.Chrome" => "chrome.exe".into(),
            "com.microsoft.edgemac" => "msedge.exe".into(),
            "org.mozilla.firefox" => "firefox.exe".into(),
            "com.apple.Terminal" | "com.googlecode.iterm2" => "WindowsTerminal.exe".into(),
            _ => {
                let url: *mut AnyObject = msg_send![app, executableURL];
                let name: *mut AnyObject = msg_send![url, lastPathComponent];
                string(name)
            }
        };
        let mut result = Foreground {
            window: pid as u64,
            process_name,
            fullscreen: false,
        };
        if let Some(windows) = copy_window_info(
            kCGWindowListOptionOnScreenOnly | kCGWindowListExcludeDesktopElements,
            0,
        ) {
            for raw in windows.iter() {
                let dict: CFDictionary<CFString, CFType> =
                    CFDictionary::wrap_under_get_rule(*raw as CFDictionaryRef);
                if number(&dict, kCGWindowOwnerPID) != Some(pid as i64)
                    || number(&dict, kCGWindowLayer) != Some(0)
                {
                    continue;
                }
                result.window = number(&dict, kCGWindowNumber).unwrap_or(pid as i64) as u64;
                if let Some(bounds) = dict.find(CFString::wrap_under_get_rule(kCGWindowBounds)) {
                    let bounds: CFDictionary<CFString, CFType> =
                        CFDictionary::wrap_under_get_rule(bounds.as_CFTypeRef() as CFDictionaryRef);
                    let get = |key: &str| {
                        bounds
                            .find(CFString::new(key))
                            .and_then(|v| v.downcast::<CFNumber>())
                            .and_then(|n| n.to_f64())
                            .unwrap_or(0.0)
                    };
                    let (x, y, w, h) = (get("X"), get("Y"), get("Width"), get("Height"));
                    result.fullscreen = CGDisplay::active_displays()
                        .unwrap_or_default()
                        .into_iter()
                        .any(|id| {
                            let b = CGDisplay::new(id).bounds();
                            x <= b.origin.x
                                && y <= b.origin.y
                                && x + w >= b.origin.x + b.size.width
                                && y + h >= b.origin.y + b.size.height
                        });
                }
                break;
            }
        }
        Some(result)
    })
}
pub fn system_idle_ms() -> u64 {
    let seconds = unsafe { CGEventSourceSecondsSinceLastEventType(0, u32::MAX) };
    if seconds.is_finite() && seconds >= 0.0 {
        (seconds * 1000.0) as u64
    } else {
        u64::MAX
    }
}
pub fn thresholds() -> GestureThresholds {
    let ms = unsafe {
        let seconds: f64 = msg_send![class!(NSEvent), doubleClickInterval];
        (seconds * 1000.0) as u64
    };
    GestureThresholds {
        double_ms: ms,
        double_x: 8,
        double_y: 8,
        drag_x: 4,
        drag_y: 4,
    }
}
