using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using JwHapticMapper.Config;
namespace JwHapticMapper.Agents;

public sealed record AgentPayload(string Source, string Json, DateTimeOffset ReceivedAt);
public sealed record AgentSourceStatus(DateTimeOffset? LastReceived, string Event, string Project);
public sealed class AgentHttpServer : IAsyncDisposable
{
    public const string Address = "http://127.0.0.1:47801/";
    public const int MaxBodyBytes = 1024 * 1024;
    private readonly HttpListener _listener = new();
    private readonly Channel<AgentPayload> _queue = Channel.CreateBounded<AgentPayload>(new BoundedChannelOptions(128) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, AllowSynchronousContinuations = false });
    private readonly Func<AgentPayload, Task> _consume;
    private readonly Func<bool> _codexObserved;
    public string ListenAddress { get; }
    public bool CodexToolObserved => _codexObserved();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(16, 16);
    private readonly System.Collections.Generic.List<Task> _requests = new();
    private Task _accept = Task.CompletedTask, _worker = Task.CompletedTask;
    private int _disposed;
    private readonly object _gate = new();
    private readonly System.Collections.Generic.Dictionary<string, AgentSourceStatus> _status = new();
    public string State { get; private set; } = "수신 서버 중지";
    public AgentHttpServer(Func<AgentPayload, Task> consume, Func<bool>? codexObserved = null, int port = 47801)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        ListenAddress = "http://127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/";
        _consume = consume; _codexObserved = codexObserved ?? (() => false); _listener.Prefixes.Add(ListenAddress);
    }
    public void Start()
    {
        try { _listener.Start(); State = "수신 중 · " + ListenAddress; _accept = Task.Run(AcceptLoop); _worker = Task.Run(ConsumeLoop); }
        catch (Exception ex) { State = "수신 실패: " + ex.Message; AppLog.Write("Agent HTTP server start failed", ex); }
    }
    public AgentSourceStatus Snapshot(string source) { lock (_gate) return _status.TryGetValue(source, out var status) ? status : new(null, "아직 수신 없음", ""); }
    public void Classified(AgentEvent input) { lock (_gate) _status[input.Source] = new(input.ReceivedAt, input.Kind == AgentEventKind.Raw ? "원본 · " + input.HookEvent : input.Kind.ToString(), input.Project); }
    private async Task AcceptLoop()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var context = await _listener.GetContextAsync().WaitAsync(_stop.Token);
                _requests.RemoveAll(t => t.IsCompleted);
                if (!_slots.Wait(0)) { context.Response.StatusCode = 503; context.Response.Close(); continue; }
                _requests.Add(Handle(context));
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (HttpListenerException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) { State = "수신 오류"; AppLog.Write("Agent listener failed", ex); }
    }
    private async Task Handle(HttpListenerContext context)
    {
        var response = context.Response;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token); timeout.CancelAfter(1500);
        try
        {
            string path = context.Request.Url?.AbsolutePath ?? "";
            if (context.Request.HttpMethod == "GET" && path == "/health")
            { response.StatusCode = 200; response.ContentType = "application/json"; byte[] bytes = Encoding.UTF8.GetBytes("{\"ok\":true}"); await response.OutputStream.WriteAsync(bytes, timeout.Token); return; }
            string source = path == "/agent/claude" ? "claude" : path == "/agent/codex" ? "codex" : "";
            if (source.Length == 0) { response.StatusCode = 404; return; }
            if (context.Request.HttpMethod != "POST") { response.StatusCode = 405; return; }
            if (context.Request.ContentLength64 > MaxBodyBytes) { response.StatusCode = 413; return; }
            using var body = new MemoryStream(); var buffer = new byte[8192]; int count;
            while ((count = await context.Request.InputStream.ReadAsync(buffer, timeout.Token)) > 0)
            {
                if (body.Length + count > MaxBodyBytes) { response.StatusCode = 413; return; }
                body.Write(buffer, 0, count);
            }
            var payload = new AgentPayload(source, Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length), DateTimeOffset.UtcNow);
            // No JSON parsing, transcript IO, rule lookup or HTTP haptics on the request path.
            response.StatusCode = _queue.Writer.TryWrite(payload) ? 202 : 503;
            if (response.StatusCode == 202) lock (_gate) _status[source] = new(payload.ReceivedAt, "처리 대기", "");
        }
        catch (OperationCanceledException) { try { response.StatusCode = 408; } catch { } }
        catch (Exception ex) { AppLog.Write("Agent request failed", ex); try { response.StatusCode = 400; } catch { } }
        finally { try { response.Close(); } catch { } _slots.Release(); }
    }
    private async Task ConsumeLoop()
    {
        try
        {
            await foreach (var input in _queue.Reader.ReadAllAsync(_stop.Token))
                try { await _consume(input); } catch (Exception ex) { AppLog.Write("Agent payload rejected", ex); }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) { AppLog.Write("Agent worker failed", ex); }
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel(); _listener.Close(); _queue.Writer.TryComplete();
        await _accept; await Task.WhenAll(_requests); await _worker;
        _slots.Dispose(); _stop.Dispose();
    }
}
