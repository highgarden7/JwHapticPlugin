use jwhaptic_agent::hook_server::{MAX_BODY, serve};
use tokio::{
    io::{AsyncReadExt, AsyncWriteExt},
    net::TcpStream,
    sync::{mpsc, watch},
};

async fn request(port: u16, headers: &str, body: &[u8]) -> Vec<u8> {
    let mut socket = TcpStream::connect(("127.0.0.1", port)).await.unwrap();
    socket.write_all(headers.as_bytes()).await.unwrap();
    if !body.is_empty() {
        let _ = socket.write_all(body).await;
    }
    let mut response = Vec::new();
    socket.read_to_end(&mut response).await.unwrap();
    response
}
fn status(response: &[u8]) -> u16 {
    std::str::from_utf8(response)
        .unwrap()
        .split_whitespace()
        .nth(1)
        .unwrap()
        .parse()
        .unwrap()
}
#[tokio::test]
async fn t01_acknowledges_before_consumer_and_recovers_from_malformed_json() {
    let reservation = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
    let port = reservation.local_addr().unwrap().port();
    drop(reservation);
    let (tx, mut rx) = mpsc::channel(4);
    let (stop, stopped) = watch::channel(false);
    let (state, mut ready) = watch::channel(String::new());
    let server = tokio::spawn(serve(port, || 42, tx, stopped, state));
    ready.changed().await.unwrap();
    assert!(ready.borrow().starts_with("수신 중"));
    for (source, body) in [("claude", "{"), ("codex", r#"{"hook_event_name":"Stop"}"#)] {
        let headers = format!(
            "POST /agent/{source} HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\nContent-Length: {}\r\n\r\n",
            body.len()
        );
        assert_eq!(status(&request(port, &headers, body.as_bytes()).await), 202);
    }
    assert_eq!(
        status(
            &request(
                port,
                "GET /health HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n",
                b""
            )
            .await
        ),
        200
    );
    let headers = format!(
        "POST /agent/codex HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\nContent-Length: {}\r\n\r\n",
        MAX_BODY + 1
    );
    assert_eq!(status(&request(port, &headers, b"").await), 413);
    let mut chunked = format!("{:X}\r\n", MAX_BODY + 1).into_bytes();
    chunked.extend(vec![b'x'; MAX_BODY + 1]);
    chunked.extend(b"\r\n0\r\n\r\n");
    assert_eq!(status(&request(port,"POST /agent/codex HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\nTransfer-Encoding: chunked\r\n\r\n",&chunked).await),413);
    assert_eq!(status(&request(port,"POST /agent/other HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\nContent-Length: 0\r\n\r\n",b"").await),404);
    let first = rx.recv().await.unwrap();
    assert!(serde_json::from_str::<serde_json::Value>(&first.json).is_err());
    let second = rx.recv().await.unwrap();
    assert_eq!(second.source, "codex");
    assert_eq!(
        serde_json::from_str::<serde_json::Value>(&second.json).unwrap()["hook_event_name"],
        "Stop"
    );
    stop.send_replace(true);
    server.await.unwrap();
}

#[cfg(windows)]
mod windows {
    use super::*;
    use base64::Engine;
    use jwhaptic_agent::hook_installer::Installer;
    use jwhaptic_core::agents::AgentMappings;
    use std::{
        io::Write,
        os::windows::process::CommandExt,
        process::{Command, Stdio},
        time::{Duration, Instant},
    };

    fn run(command: String, shell: &str, input: &[u8]) -> std::process::Output {
        let mut process = Command::new(if shell == "cmd" {
            "cmd.exe"
        } else {
            "powershell.exe"
        });
        if shell == "cmd" {
            process.raw_arg(format!("/d /s /c \"{command}\""));
        } else {
            let bytes: Vec<u8> = command.encode_utf16().flat_map(u16::to_le_bytes).collect();
            process.args([
                "-NoProfile",
                "-NonInteractive",
                "-EncodedCommand",
                &base64::engine::general_purpose::STANDARD.encode(bytes),
            ]);
        }
        let mut child = process
            .creation_flags(0x08000000)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped())
            .spawn()
            .unwrap();
        child.stdin.take().unwrap().write_all(input).unwrap();
        let deadline = Instant::now() + Duration::from_secs(8);
        while child.try_wait().unwrap().is_none() {
            if Instant::now() > deadline {
                child.kill().unwrap();
                panic!("forwarder did not exit within its process safety timeout");
            }
            std::thread::sleep(Duration::from_millis(5));
        }
        child.wait_with_output().unwrap()
    }
    async fn forward(source: &str, shell: &str) {
        let root = tempfile::tempdir().unwrap();
        let installer = Installer::new(root.path().into(), root.path().join("한글 forward path"));
        let plan = installer
            .plan(source, true, &AgentMappings::default())
            .unwrap();
        installer.apply(&plan).unwrap();
        let parsed: serde_json::Value = serde_json::from_str(&plan.after).unwrap();
        let command = parsed["hooks"]["Stop"][0]["hooks"][0]["command"]
            .as_str()
            .unwrap()
            .to_owned();
        let reservation = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
        let port = reservation.local_addr().unwrap().port();
        drop(reservation);
        // Redirect only this temporary installed script to the isolated fixture server.
        std::fs::write(
            &plan.forward_path,
            plan.forward_after.replace(":47801/", &format!(":{port}/")),
        )
        .unwrap();
        let (tx, mut rx) = mpsc::channel(4);
        let (stop, stopped) = watch::channel(false);
        let (state, mut ready) = watch::channel(String::new());
        let server = tokio::spawn(serve(port, || 0, tx, stopped, state));
        ready.changed().await.unwrap();
        let input=serde_json::json!({"hook_event_name":"Stop","last_assistant_message":"한글 질문？ \" quotes ' & $ ` \nlast"}).to_string().into_bytes();
        let c = command.clone();
        let sh = shell.to_owned();
        let bytes = input.clone();
        let result = tokio::task::spawn_blocking(move || run(c, &sh, &bytes))
            .await
            .unwrap();
        assert!(
            result.status.success(),
            "forwarder exit {:?}, stderr {:?}",
            result.status.code(),
            String::from_utf8_lossy(&result.stderr)
        );
        assert!(result.stdout.is_empty());
        assert!(result.stderr.is_empty());
        let payload = tokio::time::timeout(Duration::from_secs(3), rx.recv())
            .await
            .unwrap()
            .unwrap();
        assert_eq!(payload.source, source);
        assert_eq!(payload.json.as_bytes(), input);
        stop.send_replace(true);
        server.await.unwrap();
        let sh = shell.to_owned();
        let offline = tokio::task::spawn_blocking(move || run(command, &sh, b"{}"))
            .await
            .unwrap();
        assert!(offline.status.success());
        assert!(offline.stdout.is_empty());
        assert!(offline.stderr.is_empty());
    }
    #[tokio::test]
    async fn t02_claude_powershell_bytes_silence_and_offline() {
        forward("claude", "powershell").await;
    }
    #[tokio::test]
    async fn t03_codex_powershell_bytes_silence_and_offline() {
        forward("codex", "powershell").await;
    }
    #[tokio::test]
    async fn t04_codex_cmd_bytes_silence_and_offline() {
        forward("codex", "cmd").await;
    }
}
