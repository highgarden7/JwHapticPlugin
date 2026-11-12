using System.Diagnostics;
using System.Net;
using System.Text;
using System.Threading.Channels;
using JwHapticMapper.Config;
using JwHapticMapper.Input;
using JwHapticMapper.Haptics;

static void Check(bool value, string name) { if (!value) throw new Exception(name); Console.WriteLine("PASS " + name); }
static async Task Until(Func<bool> condition)
{
    var timeout = Stopwatch.StartNew();
    while (!condition()) { if (timeout.ElapsedMilliseconds > 6000) throw new TimeoutException(); await Task.Delay(10); }
}
var handler = new FakePlugin();
using var http = new HttpClient(handler) { BaseAddress = new("http://localhost/"), Timeout = TimeSpan.FromMilliseconds(500) };
var config = AppConfig.Defaults();
config.Mappings.Single(m => m.Event == MouseEventKind.RightDown).Waveform = "unknown";
var channel = Channel.CreateBounded<MouseEvent>(new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest });
var dispatcher = new HapticDispatcher(http, config, channel.Reader);
using var stop = new CancellationTokenSource();
var worker = dispatcher.RunAsync(stop.Token);
await Until(() => dispatcher.Snapshot().Connection == "connected");
Check(!dispatcher.MappingSnapshot().Single(m => m.Event == MouseEventKind.RightDown).Active, "unknown waveform disabled");
channel.Writer.TryWrite(new(MouseEventKind.LeftDown, Stopwatch.GetTimestamp() - Stopwatch.Frequency));
await Until(() => dispatcher.Snapshot().Dropped == 1);
Check(handler.Posts == 0, "stale event never posted");
config.Mappings.Single(m => m.Event == MouseEventKind.LeftDown).MinIntervalMs = 1000;
channel.Writer.TryWrite(new(MouseEventKind.LeftDown, Stopwatch.GetTimestamp()));
channel.Writer.TryWrite(new(MouseEventKind.LeftDown, Stopwatch.GetTimestamp()));
await Until(() => dispatcher.Snapshot().Recent.Any(r => r.Result == "throttled"));
Check(handler.Posts == 1 && dispatcher.Snapshot().Samples == 1, "throttle and latency statistics");
dispatcher.SetEnabled(false);
channel.Writer.TryWrite(new(MouseEventKind.WheelUp, Stopwatch.GetTimestamp()));
await Until(() => dispatcher.Snapshot().Recent.Any(r => r.Event == "WheelUp"));
Check(handler.Posts == 1, "global off prevents posts");
dispatcher.SetEnabled(true);
handler.Offline = true;
channel.Writer.TryWrite(new(MouseEventKind.WheelDown, Stopwatch.GetTimestamp()));
await Until(() => dispatcher.Snapshot().Connection == "disconnected");
Check(true, "HTTP failure contained");
handler.Offline = false;
await Until(() => dispatcher.Snapshot().Connection == "connected");
channel.Writer.TryWrite(new(MouseEventKind.WheelUp, Stopwatch.GetTimestamp()));
await Until(() => dispatcher.Snapshot().Samples == 2);
Check(true, "health reconnect resumes posts");
handler.NotFound = true;
channel.Writer.TryWrite(new(MouseEventKind.WheelDown, Stopwatch.GetTimestamp()));
await Until(() => !dispatcher.MappingSnapshot().Single(m => m.Event == MouseEventKind.WheelDown).Active);
Check(true, "404 disables mapping");
stop.Cancel(); await worker;
Check(worker.IsCompletedSuccessfully, "clean cancellation");

sealed class FakePlugin : HttpMessageHandler
{
    public volatile bool Offline, NotFound;
    public int Posts;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (Offline) throw new HttpRequestException("Simulated offline plugin");
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Post) { Interlocked.Increment(ref Posts); return Task.FromResult(new HttpResponseMessage(NotFound ? HttpStatusCode.NotFound : HttpStatusCode.NoContent)); }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(path == "/health" ? "{\"ok\":true}" : "[\"subtle_collision\"]", Encoding.UTF8, "application/json") });
    }
}
