mod config_store;

use std::sync::Arc;

use jwhaptic_core::config::Config;
use jwhaptic_plugin::{PluginService, PluginStatus};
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
}

struct AppState {
    config: Mutex<Config>,
    store: ConfigStore,
    plugin: Arc<PluginService>,
    toggle: CheckMenuItem<tauri::Wry>,
    shutdown: watch::Sender<bool>,
}

impl AppState {
    async fn snapshot(&self) -> Snapshot {
        let enabled = self.config.lock().await.enabled;
        Snapshot {
            enabled,
            version: env!("CARGO_PKG_VERSION").into(),
            plugin: self.plugin.snapshot().await,
        }
    }
}

fn emit_snapshot(app: &tauri::AppHandle, snapshot: &Snapshot) {
    if let Err(error) = app.emit(STATE_EVENT, snapshot) {
        tracing::error!(%error, "UI state event failed");
    }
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
    // Hold the settings gate through the short POST: once off returns, no prior
    // preview is still being submitted. This does not block Tauri's UI thread.
    let config = state.config.lock().await;
    if !config.enabled {
        return Err("햅틱이 꺼져 있습니다.".into());
    }
    if !state.plugin.snapshot().await.connected {
        return Err("플러그인이 연결되지 않았습니다.".into());
    }
    state.plugin.play(&name).await.map_err(|e| e.to_string())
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
        eprintln!("JwHaptic startup failed: {error}");
        std::process::exit(1);
    }
}

fn run_app() -> StoreResult<()> {
    let store = ConfigStore::discover()?;
    let _log_guard = init_logging(&store)?;
    let config = store
        .load()
        .inspect_err(|error| tracing::error!(%error, "Config load failed; original retained"))?;
    let plugin = PluginService::new(&config.plugin_base_url)
        .inspect_err(|error| tracing::error!(%error, "Plugin client initialization failed"))?;
    let (shutdown, receiver) = watch::channel(false);
    let app = tauri::Builder::default()
        .plugin(tauri_plugin_single_instance::init(|app, _, _| {
            open_window(app)
        }))
        .invoke_handler(tauri::generate_handler![
            get_snapshot,
            set_enabled,
            play_waveform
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
            app.manage(AppState {
                config: Mutex::new(config),
                store,
                plugin: plugin.clone(),
                toggle,
                shutdown,
            });
            TrayIconBuilder::with_id("main-tray")
                .icon(tauri::image::Image::new_owned(
                    include_bytes!("../icons/tray.rgba").to_vec(),
                    32,
                    32,
                ))
                .icon_as_template(cfg!(target_os = "macos"))
                .tooltip("JwHaptic")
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
            let mut updates = plugin.subscribe();
            let mut event_shutdown = receiver.clone();
            tauri::async_runtime::spawn(async move {
                loop {
                    tokio::select! {
                        changed = updates.changed() => {
                            if changed.is_err() { break; }
                            let snapshot = handle.state::<AppState>().snapshot().await;
                            emit_snapshot(&handle, &snapshot);
                        }
                        _ = event_shutdown.changed() => break,
                    }
                }
            });
            tauri::async_runtime::spawn(plugin.monitor(receiver));
            tracing::info!("JwHaptic Step 1 started");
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
        }
        #[cfg(target_os = "macos")]
        tauri::RunEvent::Reopen { .. } => open_window(handle),
        _ => {}
    });
    Ok(())
}
