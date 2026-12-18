mod config_store;
mod runtime;

#[cfg(test)]
mod ui_spec;

use std::sync::{Arc, Mutex as StdMutex};

use jwhaptic_agent::hook_installer::{Installer, Plan};
use jwhaptic_core::config::{Action, Config};
use jwhaptic_platform::{self as platform, InputHook};
use jwhaptic_plugin::{PluginService, PluginStatus};
use runtime::{RuntimeService, RuntimeSnapshot};
use serde::Serialize;
use tauri::{
    Emitter, Manager, State,
    menu::{CheckMenuItem, Menu, MenuItem},
    tray::TrayIconBuilder,
};
use tokio::sync::{Mutex, watch};

use config_store::{ConfigStore, StoreResult};

const STATE_EVENT: &str = "app-state-changed";

#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
struct Snapshot {
    enabled: bool,
    version: String,
    plugin: PluginStatus,
    runtime: RuntimeSnapshot,
}

struct AppState {
    config: Mutex<Config>,
    store: ConfigStore,
    plugin: Arc<PluginService>,
    toggle: CheckMenuItem<tauri::Wry>,
    tray_open: MenuItem<tauri::Wry>,
    tray_quit: MenuItem<tauri::Wry>,
    english: std::sync::atomic::AtomicBool,
    shutdown: watch::Sender<bool>,
    runtime: Arc<RuntimeService>,
    input_hook: StdMutex<Option<Box<dyn InputHook>>>,
    hook_plan: StdMutex<Option<Plan>>,
    watcher: StdMutex<Option<notify::RecommendedWatcher>>,
}

impl AppState {
    async fn snapshot(&self) -> Snapshot {
        let enabled = self.config.lock().await.enabled;
        Snapshot {
            enabled,
            version: env!("CARGO_PKG_VERSION").into(),
            plugin: self.plugin.snapshot().await,
            runtime: self.runtime.snapshot(),
        }
    }
}

fn emit_snapshot(app: &tauri::AppHandle, snapshot: &Snapshot) {
    if let Err(error) = app.emit(STATE_EVENT, snapshot) {
        tracing::error!(%error, "UI state event failed");
    }
}

#[tauri::command]
fn set_tray_language(state: State<'_, AppState>, language: String) -> Result<(), String> {
    let english = language == "en";
    let (open, toggle, quit) = if english {
        ("Open", "Haptics on/off", "Quit")
    } else {
        ("열기", "햅틱 켜기·끄기", "종료")
    };
    state.tray_open.set_text(open).map_err(|e| e.to_string())?;
    state.toggle.set_text(toggle).map_err(|e| e.to_string())?;
    state.tray_quit.set_text(quit).map_err(|e| e.to_string())?;
    state
        .english
        .store(english, std::sync::atomic::Ordering::Relaxed);
    Ok(())
}

#[tauri::command]
async fn copy_text(text: String) -> Result<(), String> {
    tauri::async_runtime::spawn_blocking(move || {
        arboard::Clipboard::new().and_then(|mut clipboard| clipboard.set_text(text))
    })
    .await
    .map_err(|e| e.to_string())?
    .map_err(|e| e.to_string())
}

async fn change_enabled(app: &tauri::AppHandle, enabled: Option<bool>) -> Result<Snapshot, String> {
    let state = app.state::<AppState>();
    let mut config = state.config.lock().await;
    let mut next = config.clone();
    next.enabled = enabled.unwrap_or(!config.enabled);
    let store = state.store.clone();
    let persisted = next.clone();
    tauri::async_runtime::spawn_blocking(move || store.save(&persisted))
        .await
        .map_err(|e| e.to_string())?
        .map_err(|e| e.to_string())?;
    *config = next;
    state.runtime.configure(config.clone());
    if let Err(error) = state.toggle.set_checked(config.enabled) {
        tracing::error!(%error, "Tray toggle update failed");
    }
    drop(config);
    let snapshot = state.snapshot().await;
    emit_snapshot(app, &snapshot);
    Ok(snapshot)
}

#[tauri::command]
async fn get_snapshot(state: State<'_, AppState>) -> Result<Snapshot, String> {
    Ok(state.snapshot().await)
}

#[tauri::command]
async fn set_enabled(app: tauri::AppHandle, enabled: bool) -> Result<Snapshot, String> {
    change_enabled(&app, Some(enabled))
        .await
        .inspect_err(|error| tracing::error!(%error, "Settings save failed"))
}

#[tauri::command]
async fn play_waveform(state: State<'_, AppState>, name: String) -> Result<(), String> {
    // Queue previews through the same cancellable Low-priority dispatcher.
    let config = state.config.lock().await;
    if !config.enabled {
        return Err("햅틱이 꺼져 있습니다.".into());
    }
    if !state.plugin.snapshot().await.connected {
        return Err("플러그인이 연결되지 않았습니다.".into());
    }
    state.runtime.preview(Action::wave(&name))
}

#[tauri::command]
async fn get_config(state: State<'_, AppState>) -> Result<Config, String> {
    Ok(state.config.lock().await.clone())
}
async fn apply_config(
    app: &tauri::AppHandle,
    config: Config,
    save: bool,
) -> Result<Config, String> {
    config.validate().map_err(|e| e.to_string())?;
    let state = app.state::<AppState>();
    let mut current = state.config.lock().await;
    if save {
        let store = state.store.clone();
        let persisted = config.clone();
        tauri::async_runtime::spawn_blocking(move || store.save(&persisted))
            .await
            .map_err(|e| e.to_string())?
            .map_err(|e| e.to_string())?;
    }
    if *current != config {
        if current.plugin_base_url != config.plugin_base_url {
            tracing::warn!("Plugin URL changed; restart required");
        }
        *current = config.clone();
        state.runtime.configure(config.clone());
        if let Err(error) = state.toggle.set_checked(config.enabled) {
            tracing::error!(%error,"Tray config update failed");
        }
    }
    drop(current);
    emit_snapshot(app, &state.snapshot().await);
    Ok(config)
}
#[tauri::command]
async fn save_config(app: tauri::AppHandle, config: Config) -> Result<Config, String> {
    apply_config(&app, config, true)
        .await
        .inspect_err(|e| tracing::error!(%e,"Save config failed"))
}
#[tauri::command]
async fn import_legacy_config(app: tauri::AppHandle) -> Result<Config, String> {
    let store = app.state::<AppState>().store.clone();
    let config = tauri::async_runtime::spawn_blocking(move || store.import_legacy())
        .await
        .map_err(|e| e.to_string())?
        .map_err(|e| e.to_string())?;
    apply_config(&app, config, false).await
}
#[tauri::command]
async fn preview_action(state: State<'_, AppState>, action: Action) -> Result<(), String> {
    state.runtime.preview(action)
}
#[tauri::command]
async fn reconnect_plugin(state: State<'_, AppState>) -> Result<(), String> {
    state.plugin.probe().await;
    Ok(())
}
#[tauri::command]
fn clear_pending(state: State<'_, AppState>) {
    state.runtime.clear_pending();
}
#[tauri::command]
fn get_event_detail(state: State<'_, AppState>, receipt_id: u64) -> Option<String> {
    state.runtime.detail(receipt_id)
}
fn installer(state: &AppState) -> Result<Installer, String> {
    let base = directories::BaseDirs::new().ok_or("사용자 폴더가 없습니다")?;
    Ok(Installer::new(
        base.home_dir().into(),
        state.store.directory.join("Hooks"),
    ))
}
#[tauri::command]
async fn preview_hook_change(
    state: State<'_, AppState>,
    source: String,
    install: bool,
) -> Result<Plan, String> {
    let installer = installer(&state)?;
    let mappings = state.config.lock().await.agent_mappings.clone();
    let plan =
        tauri::async_runtime::spawn_blocking(move || installer.plan(&source, install, &mappings))
            .await
            .map_err(|e| e.to_string())?
            .map_err(|e| e.to_string())?;
    *state.hook_plan.lock().unwrap_or_else(|p| p.into_inner()) = Some(plan.clone());
    Ok(plan)
}
#[tauri::command]
async fn apply_hook_change(state: State<'_, AppState>) -> Result<(), String> {
    let installer = installer(&state)?;
    let plan = state
        .hook_plan
        .lock()
        .unwrap_or_else(|p| p.into_inner())
        .take()
        .ok_or("미리보기가 없습니다")?;
    tauri::async_runtime::spawn_blocking(move || installer.apply(&plan))
        .await
        .map_err(|e| e.to_string())?
        .map_err(|e| e.to_string())
}
#[tauri::command]
fn integration_info(state: State<'_, AppState>) -> Result<serde_json::Value, String> {
    let installer = installer(&state)?;
    Ok(
        serde_json::json!({"claude":{"installed":installer.installed("claude"),"path":installer.path("claude").map_err(|e|e.to_string())?},"codex":{"installed":installer.installed("codex"),"path":installer.path("codex").map_err(|e|e.to_string())?}}),
    )
}
#[tauri::command]
async fn send_agent_test(
    state: State<'_, AppState>,
    source: String,
    event_key: String,
    cwd: String,
    delay_ms: Option<u64>,
) -> Result<(), String> {
    use jwhaptic_core::agents::*;
    if !supported(&source, &event_key) {
        return Err("이 source에서 지원하지 않는 이벤트입니다".into());
    }
    let (hook, tool, notification, message) = match event_key.as_str() {
        "approval" => (
            if source == "claude" {
                "Notification"
            } else {
                "PermissionRequest"
            },
            "",
            "permission_prompt",
            "",
        ),
        "question" => (
            "PreToolUse",
            if source == "claude" {
                "AskUserQuestion"
            } else {
                "functions__request_user_input_async"
            },
            "",
            "",
        ),
        "stop" => ("Stop", "", "", "Test response ended."),
        "idle" => ("Notification", "", "idle_prompt", ""),
        "subagentStop" => ("SubagentStop", "", "", ""),
        raw => (raw.trim_start_matches("raw."), "", "", ""),
    };
    let json = serde_json::json!({"hook_event_name":hook,"tool_name":tool,"notification_type":notification,"last_assistant_message":message,"session_id":format!("jwhaptic-test-{source}"),"cwd":cwd,"jwHapticMapperTest":true});
    if let Some(delay) = delay_ms {
        tokio::time::sleep(std::time::Duration::from_millis(delay.min(10000))).await;
    }
    let response = state
        .plugin
        .http_client()
        .post(format!("http://127.0.0.1:47801/agent/{source}"))
        .header("content-type", "application/json")
        .body(json.to_string())
        .send()
        .await
        .map_err(|e| e.to_string())?;
    if response.status().as_u16() != 202 {
        return Err(format!("수신 서버 HTTP {}", response.status()));
    }
    Ok(())
}
#[tauri::command]
async fn reminder_test(state: State<'_, AppState>, source: String) -> Result<(), String> {
    let options = state
        .config
        .lock()
        .await
        .agent_mappings
        .options
        .reminder
        .clone();
    if !options.enabled || !options.events.get("approval").copied().unwrap_or(false) {
        return Err("리마인드와 승인 대상을 켜고 저장하세요".into());
    }
    let deadline = platform::now_ms() + (options.idle_sec + 60) * 1000;
    while !state
        .runtime
        .buffer
        .activity()
        .idle(platform::now_ms(), options.idle_sec)
    {
        if platform::now_ms() >= deadline {
            return Err("유휴 대기 시간이 지났습니다".into());
        }
        tokio::time::sleep(std::time::Duration::from_millis(250)).await;
    }
    send_agent_test(
        state,
        source,
        "approval".into(),
        "C:/JwHaptic-reminder-test".into(),
        None,
    )
    .await
}
#[tauri::command]
fn open_log_folder(state: State<'_, AppState>) -> Result<(), String> {
    let directory = state.store.directory.join("logs");
    std::fs::create_dir_all(&directory).map_err(|e| e.to_string())?;
    std::process::Command::new(if cfg!(target_os = "macos") {
        "open"
    } else if cfg!(windows) {
        "explorer.exe"
    } else {
        "xdg-open"
    })
    .arg(directory)
    .spawn()
    .map_err(|e| e.to_string())?;
    Ok(())
}
fn setup_watcher(
    app: &tauri::AppHandle,
) -> Result<notify::RecommendedWatcher, Box<dyn std::error::Error>> {
    use notify::Watcher;
    let (tx, mut rx) = tokio::sync::mpsc::channel(1);
    let mut watcher = notify::recommended_watcher(move |event: notify::Result<notify::Event>| {
        if let Ok(event) = event
            && matches!(
                event.kind,
                notify::EventKind::Create(_) | notify::EventKind::Modify(_)
            )
            && event
                .paths
                .iter()
                .any(|p| p.file_name().is_some_and(|n| n == "config.json"))
        {
            let _ = tx.try_send(());
        }
    })?;
    watcher.watch(
        &app.state::<AppState>().store.directory,
        notify::RecursiveMode::NonRecursive,
    )?;
    let app = app.clone();
    tauri::async_runtime::spawn(async move {
        while rx.recv().await.is_some() {
            loop {
                tokio::time::sleep(std::time::Duration::from_millis(300)).await;
                if rx.try_recv().is_err() {
                    break;
                }
            }
            let store = app.state::<AppState>().store.clone();
            match tauri::async_runtime::spawn_blocking(move || store.load()).await {
                Ok(Ok(config)) => {
                    if let Err(error) = apply_config(&app, config, false).await {
                        tracing::error!(%error,"External config apply failed");
                    }
                }
                Ok(Err(error)) => {
                    tracing::error!(%error,"External config invalid; keeping current")
                }
                Err(error) => tracing::error!(%error,"Config reload task failed"),
            }
        }
    });
    Ok(watcher)
}

fn open_window(app: &tauri::AppHandle) {
    if let Some(window) = app.get_webview_window("main") {
        for result in [window.show(), window.unminimize(), window.set_focus()] {
            if let Err(error) = result {
                tracing::warn!(%error, "Opening window failed");
            }
        }
    }
}

fn init_logging(store: &ConfigStore) -> StoreResult<tracing_appender::non_blocking::WorkerGuard> {
    let log_dir = store.directory.join("logs");
    std::fs::create_dir_all(&log_dir)?;
    let file = tracing_appender::rolling::Builder::new()
        .rotation(tracing_appender::rolling::Rotation::DAILY)
        .filename_prefix("jwhaptic")
        .filename_suffix("log")
        .max_log_files(14)
        .build(log_dir)?;
    let (writer, guard) = tracing_appender::non_blocking(file);
    tracing_subscriber::fmt()
        .with_ansi(false)
        .with_writer(writer)
        .with_env_filter(
            tracing_subscriber::EnvFilter::try_from_default_env().unwrap_or_else(|_| "info".into()),
        )
        .try_init()
        .map_err(|error| error.to_string())?;
    std::panic::set_hook(Box::new(|info| tracing::error!(%info, "Application panic")));
    Ok(guard)
}

pub fn run() {
    if let Err(error) = run_app() {
        eprintln!("highgardenHaptic startup failed: {error}");
        std::process::exit(1);
    }
}

fn run_app() -> StoreResult<()> {
    let store = ConfigStore::discover()?;
    let _log_guard = init_logging(&store)?;
    let config = match store.load() {
        Ok(config) => config,
        Err(error) => {
            tracing::error!(%error,"Invalid config; using defaults in memory, original retained");
            Config::default()
        }
    };
    let plugin = PluginService::new(&config.plugin_base_url)
        .inspect_err(|error| tracing::error!(%error, "Plugin client initialization failed"))?;
    let (shutdown, receiver) = watch::channel(false);
    let app = tauri::Builder::default()
        .plugin(tauri_plugin_single_instance::init(|app, _, _| {
            open_window(app)
        }))
        .invoke_handler(tauri::generate_handler![
            get_snapshot,
            copy_text,
            set_tray_language,
            set_enabled,
            play_waveform,get_config,save_config,import_legacy_config,preview_action,reconnect_plugin,clear_pending,get_event_detail,preview_hook_change,apply_hook_change,integration_info,send_agent_test,reminder_test,open_log_folder
        ])
        .setup(move |app| {
            let open = MenuItem::with_id(app, "open", "열기", true, None::<&str>)?;
            let toggle = CheckMenuItem::with_id(
                app,
                "toggle",
                "햅틱 켜기·끄기",
                true,
                config.enabled,
                None::<&str>,
            )?;
            let quit = MenuItem::with_id(app, "quit", "종료", true, None::<&str>)?;
            let menu = Menu::with_items(app, &[&open, &toggle, &quit])?;
            let buffer=platform::InputBuffer::new();
            let runtime=RuntimeService::start(config.clone(),plugin.clone(),buffer.clone(),receiver.clone(),store.directory.clone());
            let hook=match platform::start_hook(buffer){Ok(hook)=>{runtime.input_state("전역 마우스 입력 수신 중".into());Some(hook)},Err(error)=>{tracing::error!(%error,"Input hook unavailable");runtime.input_state(error);None}};
            app.manage(AppState {
                config: Mutex::new(config),
                store,
                plugin: plugin.clone(),
                toggle,
                tray_open: open,
                tray_quit: quit,
                english: std::sync::atomic::AtomicBool::new(false),
                shutdown,
                runtime,
                input_hook:StdMutex::new(hook),
                hook_plan:StdMutex::new(None),
                watcher:StdMutex::new(None),
            });
            TrayIconBuilder::with_id("main-tray")
                .icon(tauri::image::Image::new_owned(
                    include_bytes!("../icons/tray.rgba").to_vec(),
                    32,
                    32,
                ))
                .icon_as_template(cfg!(target_os = "macos"))
                .tooltip("highgardenHaptic")
                .menu(&menu)
                .show_menu_on_left_click(true)
                .on_menu_event(|app, event| match event.id.as_ref() {
                    "open" => open_window(app),
                    "toggle" => {
                        let app = app.clone();
                        tauri::async_runtime::spawn(async move {
                            if let Err(error) = change_enabled(&app, None).await {
                                tracing::error!(%error, "Tray toggle failed");
                                let state = app.state::<AppState>();
                                let enabled = state.config.lock().await.enabled;
                                if let Err(error) = state.toggle.set_checked(enabled) {
                                    tracing::error!(%error, "Tray toggle rollback failed");
                                }
                            }
                        });
                    }
                    "quit" => {
                        app.state::<AppState>().shutdown.send_replace(true);
                        app.exit(0);
                    }
                    _ => {}
                })
                .build(app)?;
            let handle = app.handle().clone();
            let mut event_shutdown = receiver.clone();
            tauri::async_runtime::spawn(async move {
                let mut timer=tokio::time::interval(std::time::Duration::from_millis(100));
                timer.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
                let mut previous=String::new();let mut tray_state=None;
                loop {
                    tokio::select! {
                        _ = timer.tick() => {
                            let snapshot = handle.state::<AppState>().snapshot().await;
                            let json=serde_json::to_string(&snapshot).unwrap_or_default();if json!=previous{emit_snapshot(&handle,&snapshot);previous=json;}
                            let english=handle.state::<AppState>().english.load(std::sync::atomic::Ordering::Relaxed);
                            let status=(snapshot.enabled,snapshot.plugin.connected,snapshot.runtime.pending_count>0,english);
                            if tray_state!=Some(status){tray_state=Some(status);if let Some(tray)=handle.tray_by_id("main-tray"){
                                let mut pixels=include_bytes!("../icons/tray.rgba").to_vec();let color=if !status.0{[168,168,179]}else if status.1{[108,203,95]}else{[255,138,128]};
                                if !cfg!(target_os="macos"){for p in pixels.as_chunks_mut::<4>().0{if p[3]>0{p[..3].copy_from_slice(&color);}}}
                                if status.2{for y in 23..31{for x in 23..31{if (x-27i32).pow(2)+(y-27i32).pow(2)<=16{let offset=((y*32+x)*4) as usize;pixels[offset..offset+4].copy_from_slice(&[242,184,75,255]);}}}}
                                if let Err(error)=tray.set_icon(Some(tauri::image::Image::new_owned(pixels,32,32))){tracing::warn!(%error,"Tray icon update failed");}
                                if let Err(error)=tray.set_tooltip(Some(if english{format!("highgardenHaptic · Pending alerts: {}",snapshot.runtime.pending_count)}else{format!("highgardenHaptic · 대기 알림 {}개",snapshot.runtime.pending_count)})){tracing::warn!(%error,"Tray tooltip update failed");}
                            }}
                        }
                        _ = event_shutdown.changed() => break,
                    }
                }
            });
            match setup_watcher(app.handle()){Ok(watcher)=>*app.state::<AppState>().watcher.lock().unwrap_or_else(|p|p.into_inner())=Some(watcher),Err(error)=>tracing::error!(%error,"Config watcher failed")};
            tauri::async_runtime::spawn(plugin.monitor(receiver));
            tracing::info!("highgardenHaptic mapper started");
            Ok(())
        })
        .on_window_event(|window, event| {
            if let tauri::WindowEvent::CloseRequested { api, .. } = event {
                match window.hide() {
                    Ok(()) => api.prevent_close(),
                    Err(error) => tracing::error!(%error, "Hide window failed"),
                }
            }
        })
        .build(tauri::generate_context!())
        .inspect_err(|error| tracing::error!(%error, "Native app initialization failed"))?;
    app.run(|handle, event| match event {
        tauri::RunEvent::Exit => {
            handle.state::<AppState>().shutdown.send_replace(true);
            if let Some(mut hook) = handle
                .state::<AppState>()
                .input_hook
                .lock()
                .unwrap_or_else(|p| p.into_inner())
                .take()
            {
                hook.stop();
            }
        }
        #[cfg(target_os = "macos")]
        tauri::RunEvent::Reopen { .. } => open_window(handle),
        _ => {}
    });
    Ok(())
}
