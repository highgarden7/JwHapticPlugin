use crate::{Foreground, InputBuffer, InputHook, now_ms};
use jwhaptic_core::rules::{GestureThresholds, InputKind, MouseInput};
use std::{
    ptr,
    sync::{
        Arc, OnceLock,
        atomic::{AtomicI32, AtomicU32, Ordering},
    },
    thread,
};
use windows_sys::Win32::{
    Foundation::*,
    Graphics::{Dwm::*, Gdi::*},
    System::{LibraryLoader::*, SystemInformation::*, Threading::*},
    UI::{Accessibility::*, Input::KeyboardAndMouse::*, WindowsAndMessaging::*},
};
static BUFFER: OnceLock<Arc<InputBuffer>> = OnceLock::new();
static BUTTONS: AtomicU32 = AtomicU32::new(0);
static WHEEL: AtomicI32 = AtomicI32::new(0);
unsafe extern "system" fn mouse(code: i32, message: WPARAM, data: LPARAM) -> LRESULT {
    if code >= 0 {
        // Pointer is owned by Windows and valid only during this callback.
        let event = unsafe { &*(data as *const MSLLHOOKSTRUCT) };
        if event.flags & LLMHF_INJECTED == 0
            && let Some(buffer) = BUFFER.get()
        {
            let at_ms = now_ms();
            let message = message as u32;
            buffer.observe(at_ms, event.pt.x, event.pt.y, message == WM_MOUSEMOVE);
            if message == WM_MOUSEMOVE && BUTTONS.load(Ordering::Relaxed) == 0 {
                return unsafe { CallNextHookEx(ptr::null_mut(), code, message as usize, data) };
            }
            let modifiers = unsafe {
                u8::from(GetAsyncKeyState(VK_CONTROL as i32) < 0)
                    | (u8::from(GetAsyncKeyState(VK_SHIFT as i32) < 0) << 1)
                    | (u8::from(GetAsyncKeyState(VK_MENU as i32) < 0) << 2)
            };
            let xbutton = (event.mouseData >> 16) as u16;
            let (kind, bit, down) = match message {
                WM_LBUTTONDOWN => (Some(InputKind::LeftDown), 1, true),
                WM_LBUTTONUP => (Some(InputKind::LeftUp), 1, false),
                WM_RBUTTONDOWN => (Some(InputKind::RightDown), 2, true),
                WM_RBUTTONUP => (Some(InputKind::RightUp), 2, false),
                WM_MBUTTONDOWN => (Some(InputKind::MiddleDown), 4, true),
                WM_MBUTTONUP => (Some(InputKind::MiddleUp), 4, false),
                WM_XBUTTONDOWN if xbutton == 1 => (Some(InputKind::X1Down), 8, true),
                WM_XBUTTONUP if xbutton == 1 => (Some(InputKind::X1Up), 8, false),
                WM_XBUTTONDOWN if xbutton == 2 => (Some(InputKind::X2Down), 16, true),
                WM_XBUTTONUP if xbutton == 2 => (Some(InputKind::X2Up), 16, false),
                WM_MOUSEMOVE => (Some(InputKind::Move), 0, false),
                _ => (None, 0, false),
            };
            if bit != 0 {
                if down {
                    BUTTONS.fetch_or(bit, Ordering::Relaxed);
                } else {
                    BUTTONS.fetch_and(!bit, Ordering::Relaxed);
                }
            }
            let emit = |kind| {
                buffer.push(MouseInput {
                    kind,
                    at_ms,
                    x: event.pt.x,
                    y: event.pt.y,
                    modifiers,
                })
            };
            if message == WM_MOUSEWHEEL {
                let mut delta =
                    WHEEL.load(Ordering::Relaxed) + (event.mouseData >> 16) as i16 as i32;
                while delta >= 120 {
                    emit(InputKind::WheelUp);
                    delta -= 120;
                }
                while delta <= -120 {
                    emit(InputKind::WheelDown);
                    delta += 120;
                }
                WHEEL.store(delta, Ordering::Relaxed);
            } else if let Some(kind) = kind {
                emit(kind);
            }
        }
    }
    unsafe { CallNextHookEx(ptr::null_mut(), code, message, data) }
}
unsafe extern "system" fn foreground_changed(
    _: HWINEVENTHOOK,
    _: u32,
    _: HWND,
    _: i32,
    _: i32,
    _: u32,
    _: u32,
) {
    if let Some(buffer) = BUFFER.get() {
        buffer.foreground_dirty.store(true, Ordering::Release);
    }
}
struct Hook {
    id: u32,
    thread: Option<thread::JoinHandle<()>>,
}
impl InputHook for Hook {
    fn stop(&mut self) {
        if let Some(thread) = self.thread.take() {
            unsafe {
                PostThreadMessageW(self.id, WM_QUIT, 0, 0);
            }
            if thread.join().is_err() {
                tracing::error!("Mouse hook thread panicked");
            }
        }
    }
}
impl Drop for Hook {
    fn drop(&mut self) {
        self.stop();
    }
}
pub fn start_hook(buffer: Arc<InputBuffer>) -> Result<Box<dyn InputHook>, String> {
    BUFFER
        .set(buffer.clone())
        .map_err(|_| "Mouse hook already initialized".to_string())?;
    let (ready, receiver) = std::sync::mpsc::sync_channel(1);
    let thread = thread::Builder::new()
        .name("JwHaptic mouse hook".into())
        .spawn(move || unsafe {
            let id = GetCurrentThreadId();
            let mut point: POINT = std::mem::zeroed();
            if GetCursorPos(&mut point) != 0 {
                buffer.observe(now_ms(), point.x, point.y, true);
            }
            let mut message: MSG = std::mem::zeroed();
            PeekMessageW(&mut message, ptr::null_mut(), 0, 0, PM_NOREMOVE);
            let hook =
                SetWindowsHookExW(WH_MOUSE_LL, Some(mouse), GetModuleHandleW(ptr::null()), 0);
            if hook.is_null() {
                let _ = ready.send(Err(std::io::Error::last_os_error().to_string()));
                return;
            }
            let foreground_hook = SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND,
                EVENT_SYSTEM_FOREGROUND,
                ptr::null_mut(),
                Some(foreground_changed),
                0,
                0,
                WINEVENT_OUTOFCONTEXT,
            );
            if foreground_hook.is_null() {
                tracing::warn!("Foreground hook unavailable; using polling");
            }
            buffer.alive.store(true, Ordering::Release);
            let _ = ready.send(Ok(id));
            loop {
                let result = GetMessageW(&mut message, ptr::null_mut(), 0, 0);
                if result <= 0 {
                    if result < 0 {
                        tracing::error!("Mouse message loop failed");
                    }
                    break;
                }
                TranslateMessage(&message);
                DispatchMessageW(&message);
            }
            if UnhookWindowsHookEx(hook) == 0 {
                tracing::error!("UnhookWindowsHookEx failed");
            }
            if !foreground_hook.is_null() {
                UnhookWinEvent(foreground_hook);
            }
            buffer.alive.store(false, Ordering::Release);
        })
        .map_err(|e| e.to_string())?;
    match receiver.recv().map_err(|e| e.to_string())? {
        Ok(id) => Ok(Box::new(Hook {
            id,
            thread: Some(thread),
        })),
        Err(error) => {
            let _ = thread.join();
            Err(error)
        }
    }
}
pub fn thresholds() -> GestureThresholds {
    unsafe {
        GestureThresholds {
            double_ms: GetDoubleClickTime() as u64,
            double_x: GetSystemMetrics(SM_CXDOUBLECLK),
            double_y: GetSystemMetrics(SM_CYDOUBLECLK),
            drag_x: GetSystemMetrics(SM_CXDRAG),
            drag_y: GetSystemMetrics(SM_CYDRAG),
        }
    }
}
pub fn foreground(ignore_self: bool) -> Option<Foreground> {
    unsafe {
        let window = GetForegroundWindow();
        if window.is_null() {
            return Some(Foreground::default());
        }
        let mut pid = 0;
        GetWindowThreadProcessId(window, &mut pid);
        if ignore_self && pid == GetCurrentProcessId() {
            return None;
        }
        let process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
        let mut path = [0u16; 32768];
        let mut len = path.len() as u32;
        let process_name = if !process.is_null() {
            let success = QueryFullProcessImageNameW(process, 0, path.as_mut_ptr(), &mut len);
            CloseHandle(process);
            if success != 0 {
                String::from_utf16_lossy(&path[..len as usize])
                    .rsplit('\\')
                    .next()
                    .unwrap_or("")
                    .to_string()
            } else {
                String::new()
            }
        } else {
            String::new()
        };
        let mut rect: RECT = std::mem::zeroed();
        let mut info: MONITORINFO = std::mem::zeroed();
        info.cbSize = std::mem::size_of::<MONITORINFO>() as u32;
        let rect_ok = DwmGetWindowAttribute(
            window,
            DWMWA_EXTENDED_FRAME_BOUNDS as u32,
            &mut rect as *mut _ as *mut _,
            std::mem::size_of::<RECT>() as u32,
        ) >= 0
            || GetWindowRect(window, &mut rect) != 0;
        let fullscreen = window != GetShellWindow()
            && window != GetDesktopWindow()
            && IsIconic(window) == 0
            && rect_ok
            && GetMonitorInfoW(
                MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST),
                &mut info,
            ) != 0
            && rect.left <= info.rcMonitor.left
            && rect.top <= info.rcMonitor.top
            && rect.right >= info.rcMonitor.right
            && rect.bottom >= info.rcMonitor.bottom;
        Some(Foreground {
            window: window as usize as u64,
            process_name,
            fullscreen,
        })
    }
}
pub fn system_idle_ms() -> u64 {
    unsafe {
        let mut info = LASTINPUTINFO {
            cbSize: std::mem::size_of::<LASTINPUTINFO>() as u32,
            dwTime: 0,
        };
        if GetLastInputInfo(&mut info) != 0 {
            GetTickCount().wrapping_sub(info.dwTime) as u64
        } else {
            u64::MAX
        }
    }
}
