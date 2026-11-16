use jwhaptic_plugin::{PluginClient, PluginError, PluginService};
use tokio::{
    io::{AsyncReadExt, AsyncWriteExt},
    net::TcpListener,
};

#[tokio::test]
async fn s18_offline_probe_failure_then_recovery() {
    let (base, requests) = server(vec![
        (503, "{}"),
        (200, r#"{"ok":true}"#),
        (200, r#"["subtle_collision"]"#),
        (204, ""),
    ])
    .await;
    let service = PluginService::new(&base).unwrap();
    service.probe().await;
    assert!(!service.snapshot().await.connected);
    service.probe().await;
    assert!(service.snapshot().await.connected);
    service.play("subtle_collision").await.unwrap();
    assert_eq!(requests.await.unwrap().len(), 4);
}

#[tokio::test]
async fn s23_404_blocks_repeated_post_until_successful_probe() {
    let (base, requests) = server(vec![
        (200, r#"{"ok":true}"#),
        (200, r#"["subtle_collision"]"#),
        (404, "{}"),
        (200, r#"{"ok":true}"#),
        (200, r#"["subtle_collision"]"#),
        (204, ""),
    ])
    .await;
    let service = PluginService::new(&base).unwrap();
    service.probe().await;
    assert!(service.play("subtle_collision").await.is_err());
    assert!(service.play("subtle_collision").await.is_err());
    service.probe().await;
    service.play("subtle_collision").await.unwrap();
    let requests = requests.await.unwrap();
    assert_eq!(requests.iter().filter(|r| r.starts_with("POST")).count(), 2);
}

async fn server(
    replies: Vec<(u16, &'static str)>,
) -> (String, tokio::task::JoinHandle<Vec<String>>) {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let base = format!("http://{}/", listener.local_addr().unwrap());
    let task = tokio::spawn(async move {
        let mut requests = vec![];
        for (status, body) in replies {
            let (mut socket, _) = listener.accept().await.unwrap();
            let mut input = Vec::new();
            let mut buffer = [0; 1024];
            while !input.windows(4).any(|b| b == b"\r\n\r\n") {
                let n = socket.read(&mut buffer).await.unwrap();
                assert!(n > 0);
                input.extend_from_slice(&buffer[..n]);
            }
            let input = String::from_utf8(input).unwrap();
            if input.starts_with("POST ") {
                assert!(
                    input.lines().any(|line| {
                        line.split_once(':').is_some_and(|(name, value)| {
                            name.eq_ignore_ascii_case("content-length") && value.trim() == "0"
                        })
                    }),
                    "empty POST must explicitly frame its body for HTTP.sys"
                );
            }
            requests.push(input.lines().next().unwrap().into());
            let response = format!(
                "HTTP/1.1 {status} Test\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{body}",
                body.len()
            );
            socket.write_all(response.as_bytes()).await.unwrap();
        }
        requests
    });
    (base, task)
}

#[tokio::test]
async fn probe_play_404_and_reconnection_follow_the_contract() {
    let (base, requests) = server(vec![
        (200, r#"{"ok":true}"#),
        (200, r#"["subtle_collision"]"#),
        (404, "{}"),
        (200, r#"{"ok":true}"#),
        (200, r#"["subtle_collision"]"#),
        (204, ""),
        (503, "{}"),
    ])
    .await;
    let service = PluginService::new(&base).unwrap();
    assert!(!service.snapshot().await.connected);
    service.probe().await;
    assert!(service.snapshot().await.connected);
    assert!(matches!(
        service.play("subtle_collision").await,
        Err(PluginError::UnknownWaveform(_))
    ));
    assert!(service.snapshot().await.connected); // 404 is not a disconnect.
    assert_eq!(
        service.snapshot().await.unavailable_waveforms,
        ["subtle_collision"]
    );
    service.probe().await;
    assert!(service.snapshot().await.unavailable_waveforms.is_empty());
    service.play("subtle_collision").await.unwrap();
    assert_eq!(service.snapshot().await.successful_plays, 1);
    service.probe().await;
    assert!(!service.snapshot().await.connected);
    assert_eq!(
        requests.await.unwrap(),
        [
            "GET /health HTTP/1.1",
            "GET /waveforms HTTP/1.1",
            "POST /haptic/subtle_collision HTTP/1.1",
            "GET /health HTTP/1.1",
            "GET /waveforms HTTP/1.1",
            "POST /haptic/subtle_collision HTTP/1.1",
            "GET /health HTTP/1.1",
        ]
    );
}

#[tokio::test]
async fn names_are_single_encoded_segments_and_only_2xx_succeeds() {
    let (base, requests) = server(vec![(204, ""), (302, ""), (200, r#"{"ok":false}"#)]).await;
    let client = PluginClient::new(&base).unwrap();
    client.play("odd/name ?").await.unwrap();
    assert!(matches!(
        client.play("redirect").await,
        Err(PluginError::HttpStatus(_))
    ));
    assert!(matches!(client.health().await, Err(PluginError::Unhealthy)));
    assert_eq!(
        requests.await.unwrap()[0],
        "POST /haptic/odd%2Fname%20%3F HTTP/1.1"
    );
    assert!(PluginClient::new("file:///tmp/").is_err());
}

#[tokio::test]
async fn stalled_response_times_out_instead_of_waiting_for_the_server() {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let client = PluginClient::new(&format!("http://{}/", listener.local_addr().unwrap())).unwrap();
    let task = tokio::spawn(async move {
        let (_socket, _) = listener.accept().await.unwrap();
        tokio::time::sleep(std::time::Duration::from_secs(10)).await;
    });
    let result = tokio::time::timeout(std::time::Duration::from_secs(2), client.health())
        .await
        .unwrap();
    assert!(matches!(result, Err(PluginError::Transport(error)) if error.is_timeout()));
    task.abort();
}
