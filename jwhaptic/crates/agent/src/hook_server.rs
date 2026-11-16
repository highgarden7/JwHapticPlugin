use axum::{
    Router,
    body::{Body, to_bytes},
    extract::{Request, State},
    http::{Method, StatusCode},
    response::Response,
};
use std::sync::Arc;
use tokio::sync::{Semaphore, mpsc, watch};
pub const MAX_BODY: usize = 1024 * 1024;
#[derive(Clone, Debug)]
pub struct Payload {
    pub source: String,
    pub json: String,
    pub at_ms: u64,
}
#[derive(Clone)]
struct Server {
    tx: mpsc::Sender<Payload>,
    slots: Arc<Semaphore>,
    clock: fn() -> u64,
}
fn response(status: StatusCode) -> Response {
    Response::builder()
        .status(status)
        .body(Body::empty())
        .expect("constant HTTP status")
}
async fn handle(State(server): State<Server>, request: Request) -> Response {
    let Ok(_slot) = server.slots.try_acquire() else {
        return response(StatusCode::SERVICE_UNAVAILABLE);
    };
    let path = request.uri().path();
    if request.method() == Method::GET && path == "/health" {
        return Response::builder()
            .status(200)
            .header("content-type", "application/json")
            .body(Body::from(r#"{"ok":true}"#))
            .expect("health response");
    }
    let source = match path {
        "/agent/claude" => "claude",
        "/agent/codex" => "codex",
        _ => return response(StatusCode::NOT_FOUND),
    };
    if request.method() != Method::POST {
        return response(StatusCode::METHOD_NOT_ALLOWED);
    }
    if request
        .headers()
        .get("content-length")
        .and_then(|n| n.to_str().ok())
        .and_then(|n| n.parse::<u64>().ok())
        .is_some_and(|n| n > MAX_BODY as u64)
    {
        return response(StatusCode::PAYLOAD_TOO_LARGE);
    }
    let source = source.to_string();
    match tokio::time::timeout(
        std::time::Duration::from_millis(1500),
        to_bytes(request.into_body(), MAX_BODY),
    )
    .await
    {
        Ok(Ok(bytes)) => {
            let payload = Payload {
                source,
                json: String::from_utf8_lossy(&bytes).into_owned(),
                at_ms: (server.clock)(),
            };
            response(if server.tx.try_send(payload).is_ok() {
                StatusCode::ACCEPTED
            } else {
                StatusCode::SERVICE_UNAVAILABLE
            })
        }
        Ok(Err(error)) => {
            tracing::warn!(%error,"Agent request body rejected");
            response(StatusCode::PAYLOAD_TOO_LARGE)
        }
        Err(_) => response(StatusCode::REQUEST_TIMEOUT),
    }
}
pub async fn serve(
    port: u16,
    clock: fn() -> u64,
    tx: mpsc::Sender<Payload>,
    mut shutdown: watch::Receiver<bool>,
    status: watch::Sender<String>,
) {
    let listener = match tokio::net::TcpListener::bind((std::net::Ipv4Addr::LOCALHOST, port)).await
    {
        Ok(l) => l,
        Err(error) => {
            tracing::error!(%error,"Agent listener failed");
            status.send_replace(format!("수신 실패: {error}"));
            return;
        }
    };
    status.send_replace(format!("수신 중 · 127.0.0.1:{port}"));
    let router = Router::new().fallback(handle).with_state(Server {
        tx,
        slots: Arc::new(Semaphore::new(16)),
        clock,
    });
    if let Err(error) = axum::serve(listener, router)
        .with_graceful_shutdown(async move {
            if !*shutdown.borrow() {
                let _ = shutdown.changed().await;
            }
        })
        .await
    {
        tracing::error!(%error,"Agent server stopped unexpectedly");
        status.send_replace(format!("수신 오류: {error}"));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[tokio::test]
    async fn queue_acceptance_never_parses_json_and_has_limits() {
        let (tx, mut rx) = mpsc::channel(1);
        let server = Server {
            tx,
            slots: Arc::new(Semaphore::new(16)),
            clock: || 42,
        };
        let request = |body: &str| {
            Request::builder()
                .method("POST")
                .uri("/agent/codex")
                .body(Body::from(body.to_string()))
                .unwrap()
        };
        assert_eq!(
            handle(State(server.clone()), request("{broken"))
                .await
                .status(),
            202
        );
        assert_eq!(
            handle(State(server.clone()), request("{}")).await.status(),
            503
        );
        assert_eq!(rx.recv().await.unwrap().json, "{broken");
        let oversized = Request::builder()
            .method("POST")
            .uri("/agent/codex")
            .header("content-length", MAX_BODY + 1)
            .body(Body::empty())
            .unwrap();
        assert_eq!(handle(State(server.clone()), oversized).await.status(), 413);
        let chunked = Request::builder()
            .method("POST")
            .uri("/agent/codex")
            .body(Body::from(vec![b'x'; MAX_BODY + 1]))
            .unwrap();
        assert_eq!(handle(State(server), chunked).await.status(), 413);
    }
}
