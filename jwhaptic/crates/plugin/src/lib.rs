use std::{
    fmt,
    sync::Arc,
    time::{Duration, Instant},
};

use reqwest::{Client, StatusCode, Url};
use serde::{Deserialize, Serialize};
use tokio::sync::{Mutex, watch};

const REQUEST_TIMEOUT: Duration = Duration::from_millis(500);
const PROBE_DELAY: Duration = Duration::from_secs(2);

#[derive(Debug)]
pub enum PluginError {
    InvalidBaseUrl(String),
    Transport(reqwest::Error),
    Unhealthy,
    UnknownWaveform(String),
    HttpStatus(StatusCode),
}

impl fmt::Display for PluginError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::InvalidBaseUrl(s) => write!(f, "Invalid plugin URL: {s}"),
            Self::Transport(e) => write!(f, "Plugin request failed: {e}"),
            Self::Unhealthy => f.write_str("Plugin health returned ok=false"),
            Self::UnknownWaveform(s) => write!(f, "Unknown waveform: {s}"),
            Self::HttpStatus(status) => write!(f, "Plugin returned HTTP {status}"),
        }
    }
}
impl std::error::Error for PluginError {}
impl From<reqwest::Error> for PluginError {
    fn from(value: reqwest::Error) -> Self {
        Self::Transport(value)
    }
}

fn success(response: reqwest::Response) -> Result<reqwest::Response, PluginError> {
    if !response.status().is_success() {
        return Err(PluginError::HttpStatus(response.status()));
    }
    Ok(response)
}

#[derive(Clone)]
pub struct PluginClient {
    http: Client,
    base: Url,
}

impl PluginClient {
    pub fn new(base: &str) -> Result<Self, PluginError> {
        let mut base = Url::parse(base).map_err(|e| PluginError::InvalidBaseUrl(e.to_string()))?;
        if !matches!(base.scheme(), "http" | "https")
            || base.host_str().is_none()
            || !base.username().is_empty()
            || base.password().is_some()
            || base.query().is_some()
            || base.fragment().is_some()
        {
            return Err(PluginError::InvalidBaseUrl(base.to_string()));
        }
        if !base.path().ends_with('/') {
            base.set_path(&format!("{}/", base.path()));
        }
        // Clones share this pool. No proxy/redirect for the local control API.
        let http = Client::builder()
            .timeout(REQUEST_TIMEOUT)
            .no_proxy()
            .redirect(reqwest::redirect::Policy::none())
            .build()?;
        Ok(Self { http, base })
    }

    fn endpoint(&self, path: &str) -> Url {
        self.base.join(path).expect("fixed relative API path")
    }

    pub async fn health(&self) -> Result<(), PluginError> {
        #[derive(Deserialize)]
        struct Health {
            ok: bool,
        }
        let result: Health = success(self.http.get(self.endpoint("health")).send().await?)?
            .json()
            .await?;
        if !result.ok {
            return Err(PluginError::Unhealthy);
        }
        Ok(())
    }

    pub async fn waveforms(&self) -> Result<Vec<String>, PluginError> {
        Ok(
            success(self.http.get(self.endpoint("waveforms")).send().await?)?
                .json()
                .await?,
        )
    }

    pub async fn play(&self, name: &str) -> Result<(), PluginError> {
        let mut url = self.endpoint("haptic/");
        url.path_segments_mut()
            .expect("HTTP base supports paths")
            .pop_if_empty()
            .push(name);
        // HTTP.sys rejects an unframed empty POST with 411. The contract has no
        // body, but still needs an explicit zero length on Windows.
        let response = self
            .http
            .post(url)
            .header(reqwest::header::CONTENT_LENGTH, "0")
            .send()
            .await?;
        if response.status() == StatusCode::NOT_FOUND {
            return Err(PluginError::UnknownWaveform(name.into()));
        }
        success(response)?;
        Ok(())
    }
}

#[derive(Clone, Debug, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct PluginStatus {
    pub connected: bool,
    pub base_url: String,
    pub waveforms: Vec<String>,
    pub unavailable_waveforms: Vec<String>,
    pub successful_plays: u64,
    pub last_latency_ms: Option<f64>,
    pub last_error: Option<String>,
}

/// Shared app-wide client, observable status and the SPEC's serial probe loop.
pub struct PluginService {
    client: PluginClient,
    status: Mutex<PluginStatus>,
    updates: watch::Sender<PluginStatus>,
}

impl PluginService {
    /// The app may clone this pool for loopback hook test requests.
    pub fn http_client(&self) -> Client {
        self.client.http.clone()
    }
    pub fn new(base: &str) -> Result<Arc<Self>, PluginError> {
        let client = PluginClient::new(base)?;
        let status = PluginStatus {
            connected: false,
            base_url: client.base.to_string(),
            waveforms: vec![],
            unavailable_waveforms: vec![],
            successful_plays: 0,
            last_latency_ms: None,
            last_error: None,
        };
        let (updates, _) = watch::channel(status.clone());
        Ok(Arc::new(Self {
            client,
            status: Mutex::new(status),
            updates,
        }))
    }

    pub fn subscribe(&self) -> watch::Receiver<PluginStatus> {
        self.updates.subscribe()
    }
    pub async fn snapshot(&self) -> PluginStatus {
        self.status.lock().await.clone()
    }

    fn publish(&self, status: &PluginStatus) {
        self.updates.send_if_modified(|old| {
            if old == status {
                false
            } else {
                *old = status.clone();
                true
            }
        });
    }

    pub async fn probe(&self) {
        let result = async {
            self.client.health().await?;
            self.client.waveforms().await
        }
        .await;
        let mut status = self.status.lock().await;
        match result {
            Ok(names) => {
                status.connected = true;
                status.waveforms = names;
                status.unavailable_waveforms.clear();
                status.last_error = None;
            }
            Err(error) => {
                tracing::warn!(%error, "Plugin probe failed");
                status.connected = false;
                status.last_error = Some(error.to_string());
            }
        }
        self.publish(&status);
    }

    pub async fn play(&self, name: &str) -> Result<(), PluginError> {
        {
            let status = self.status.lock().await;
            if !status.waveforms.iter().any(|n| n == name)
                || status.unavailable_waveforms.iter().any(|n| n == name)
            {
                return Err(PluginError::UnknownWaveform(name.into()));
            }
        }
        let started = Instant::now();
        let result = self.client.play(name).await;
        let mut status = self.status.lock().await;
        match &result {
            Ok(()) => {
                status.successful_plays += 1;
                status.last_latency_ms = Some(started.elapsed().as_secs_f64() * 1000.0);
            }
            Err(error) => {
                tracing::warn!(%error, waveform = name, "Playback failed");
                if matches!(error, PluginError::UnknownWaveform(_)) {
                    if !status.unavailable_waveforms.iter().any(|n| n == name) {
                        status.unavailable_waveforms.push(name.into());
                    }
                } else {
                    status.connected = false;
                }
                status.last_error = Some(error.to_string());
            }
        }
        self.publish(&status);
        result
    }

    pub async fn monitor(self: Arc<Self>, mut shutdown: watch::Receiver<bool>) {
        loop {
            if *shutdown.borrow() {
                break;
            }
            tokio::select! {
                _ = self.probe() => {},
                _ = shutdown.changed() => break,
            }
            tokio::select! {
                _ = tokio::time::sleep(PROBE_DELAY) => {},
                _ = shutdown.changed() => break,
            }
        }
    }
}
