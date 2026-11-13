using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using JwHapticMapper.Agents;
using JwHapticMapper.Config;
using JwHapticMapper.Haptics;
using JwHapticMapper.Input;
using Xunit;
namespace AgentHooks.Tests;

public class AlertDuckingTests
{
    private sealed class Clock : IAlertClock { public double Time; public double NowMs => Volatile.Read(ref Time); public void At(double time) => Volatile.Write(ref Time, time); }
    private static AgentEvent Approval(string source = "codex", string session = "s") => new(AgentEventKind.AgentApproval, source, session, "", "", "PermissionRequest", DateTimeOffset.UtcNow);
    [Fact] public void GapPlaybackTailAndThreeWaitingAlertsDropOldest()
    {
        var clock = new Clock(); var queue = new AlertQueue<string>(clock); var options = new AgentDuckingOptions();
        Assert.Equal(HapticPriority.Low, default); Assert.True(HapticPriority.High > HapticPriority.Low);
        Assert.Null(queue.Enqueue("first", options, 250)); Assert.True(queue.Ducking); Assert.Null(queue.TryStart());
        queue.Enqueue("oldest", options, 250); queue.Enqueue("second", options, 250); queue.Enqueue("third", options, 250);
        Assert.Equal("oldest", queue.Enqueue("fourth", options, 250)); Assert.Equal(3, queue.Pending);
        clock.At(149); Assert.Null(queue.TryStart()); clock.At(150); Assert.Equal("first", queue.TryStart());
        clock.At(399); queue.Complete(true); Assert.Null(queue.TryStart());
        clock.At(400); queue.Complete(false); Assert.Equal(3, queue.Pending); queue.Complete(true); Assert.True(queue.Ducking);
        clock.At(549); Assert.Null(queue.TryStart()); clock.At(550); Assert.Equal("second", queue.TryStart());
        clock.At(800); queue.Complete(true); clock.At(950); Assert.Equal("third", queue.TryStart());
        clock.At(1200); queue.Complete(true); clock.At(1350); Assert.Equal("fourth", queue.TryStart());
        clock.At(1600); queue.Complete(true); clock.At(2199); Assert.True(queue.Ducking); clock.At(2200); Assert.False(queue.Ducking);
    }
    [Fact] public void NewHighDuringTailExtendsPauseAndDisabledDuckingHasNoGaps()
    {
        var clock = new Clock(); var queue = new AlertQueue<string>(clock); var options = new AgentDuckingOptions();
        queue.Enqueue("a", options, 250); clock.At(150); queue.TryStart(); clock.At(400); queue.Complete(true);
        clock.At(900); queue.Enqueue("b", options, 250); clock.At(1050); Assert.Equal("b", queue.TryStart());
        clock.At(1300); queue.Complete(true); clock.At(1899); Assert.True(queue.Ducking); clock.At(1900); Assert.False(queue.Ducking);
        options.Enabled = false; queue.Enqueue("c", options, 250); Assert.False(queue.Ducking); Assert.Equal("c", queue.TryStart());
        clock.At(2150); queue.Complete(true); Assert.False(queue.Ducking);
        Assert.Equal(250, AlertQueue<string>.Duration(new() { Waveform = "knock" }, 250));
        Assert.Equal(620, AlertQueue<string>.Duration(new() { Sequence = new() { new() { Waveform = "knock" }, new() { DelayMs = 120 }, new() { Waveform = "knock" } } }, 250));
    }
    [Fact] public void RepeatStopsOnlyOnSameSourceSessionOrFreshTargetInputOrOff()
    {
        var clock = new Clock(); var repeats = new AlertRepeater<string>(clock); var options = new AgentRepeatOptions { Enabled = true, IntervalSec = 1, MaxRepeats = 3 };
        repeats.Register(Approval(), "a", options); clock.At(1000);
        var first = Assert.Single(repeats.Tick(true, new("browser.exe", 0), new[] { "Code.exe" })); Assert.Equal(1, first.Number); Assert.Equal(3, first.Maximum);
        repeats.Observe("claude", "s"); repeats.Observe("codex", "other"); Assert.True(repeats.IsValid(first.Id));
        repeats.Observe("codex", "s"); Assert.False(repeats.IsValid(first.Id));
        repeats.Register(Approval(), "b", options); clock.At(2000);
        Assert.Single(repeats.Tick(true, new("Code.exe", 10), new[] { "Code.exe" })); // foreground alone / prior input is insufficient
        clock.At(2010); Assert.Empty(repeats.Tick(true, new("Code.exe", 0), new[] { "Code.exe" })); Assert.False(repeats.HasEntries);
        repeats.Register(Approval(), "c", options); Assert.Empty(repeats.Tick(false, new("", 10), Array.Empty<string>())); Assert.False(repeats.HasEntries);
    }
    [Fact] public void RepeatLimitsCountAndCancelsQueuedRepeatBeforePlayback()
    {
        var clock = new Clock(); var repeats = new AlertRepeater<string>(clock); var options = new AgentRepeatOptions { Enabled = true, IntervalSec = 1, MaxRepeats = 2 };
        repeats.Register(Approval(), "a", options);
        clock.At(999); Assert.Empty(repeats.Tick(true, new("", 0), Array.Empty<string>()));
        clock.At(1000); var first = Assert.Single(repeats.Tick(true, new("", 0), Array.Empty<string>()));
        clock.At(2000); var last = Assert.Single(repeats.Tick(true, new("", 0), Array.Empty<string>())); Assert.Equal(2, last.Number);
        clock.At(3000); Assert.Empty(repeats.Tick(true, new("", 0), Array.Empty<string>()));
        repeats.PruneCompleted(id => id == last.Id); Assert.True(repeats.IsValid(first.Id)); // earlier repeats may still be playing with later repeats queued
        repeats.PruneCompleted(_ => false); Assert.False(repeats.HasEntries);
        var queue = new AlertQueue<string>(clock); queue.Enqueue("repeat", new(), 250); queue.RemoveWaiting(_ => true); Assert.Null(queue.TryStart());
        repeats.Register(Approval(), "disabled", new()); Assert.False(repeats.HasEntries);
    }
    [Fact] public void V4MigrationBacksUpAndPreservesMappingsAndMouseRules()
    {
        using var temp = new TemporaryFolder(); var original = AppConfig.Defaults(); original.Version = 4;
        original.AgentMappings.Codex["stop"] = new() { Mode = AgentMappingMode.custom, Action = new() { Waveform = "knock" } };
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(original, AppConfig.Options))!;
        legacy["agentMappings"]!["options"]!.AsObject().Remove("ducking"); legacy["agentMappings"]!["options"]!.AsObject().Remove("repeat");
        string json = legacy.ToJsonString(); File.WriteAllText(Path.Combine(temp.Path, "config.json"), json);
        var migrated = AppConfig.Read(temp.Path); Assert.Equal(5, migrated.Version); Assert.Equal(json, File.ReadAllText(Path.Combine(temp.Path, "config.v4.bak")));
        Assert.Equal(JsonSerializer.Serialize(original.Profiles, AppConfig.Options), JsonSerializer.Serialize(migrated.Profiles, AppConfig.Options));
        Assert.Equal("knock", migrated.AgentMappings.Codex["stop"].Action!.Waveform); Assert.True(migrated.AgentMappings.Options.Ducking.Enabled);
        Assert.All(migrated.AgentMappings.Options.Repeat.Values, r => Assert.False(r.Enabled)); Assert.False(AppConfig.Parse(JsonSerializer.Serialize(migrated, AppConfig.Options), out var again) == null); Assert.False(again);
        migrated.AgentMappings.Options.Ducking.PreGapMs = -1; Assert.Throws<JsonException>(() => migrated.Validate());
    }
    private sealed class Plugin : HttpMessageHandler
    {
        public ConcurrentQueue<string> Posts = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post) { Posts.Enqueue(request.RequestUri!.Segments.Last()); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)); }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.AbsolutePath == "/health" ? "{\"ok\":true}" : "[\"ringing\",\"knock\",\"damp_state_change\",\"subtle_collision\",\"damp_collision\"]") });
        }
    }
    private static async Task Until(Func<bool> condition) { using var limit = new CancellationTokenSource(5000); while (!condition()) await Task.Delay(5, limit.Token); }
    [Fact] public async Task InFlightMouseSequenceNeverResumesAfterHighArrives()
    {
        var clock = new Clock(); using var plugin = new Plugin(); using var http = new HttpClient(plugin) { BaseAddress = new("http://localhost/") };
        var config = AppConfig.Defaults(); config.AgentMappings.Options.Ducking.PreGapMs = 0;
        config.Default.Rules.Single(r => r.Trigger.Type == TriggerType.LeftDown).Action = new() { Sequence = new() { new() { Waveform = "subtle_collision" }, new() { DelayMs = 120 }, new() { Waveform = "damp_collision" } } };
        var mouse = Channel.CreateUnbounded<MouseEvent>(); var dispatcher = new HapticDispatcher(http, config, mouse.Reader, alertClock: clock);
        using var stop = new CancellationTokenSource(); var worker = dispatcher.RunAsync(stop.Token);
        try
        {
            await Until(() => dispatcher.Snapshot().Connection == "connected");
            mouse.Writer.TryWrite(new(MouseEventKind.LeftDown, System.Diagnostics.Stopwatch.GetTimestamp())); await Until(() => plugin.Posts.Count == 1);
            dispatcher.SubmitAgent(Approval()); await Until(() => plugin.Posts.Count == 2);
            clock.At(250); await Task.Delay(30); clock.At(850); await Until(() => !dispatcher.IsDucking);
            await Until(() => dispatcher.Snapshot().Recent.Any(r => r.Result == "ducked"));
            Assert.Equal(new[] { "subtle_collision", "ringing" }, plugin.Posts.ToArray());
        }
        finally { stop.Cancel(); await worker; }
    }
    [Fact] public async Task DispatcherDucksQueuedAndNewMouseThenResumesAfterTail()
    {
        var clock = new Clock(); using var plugin = new Plugin(); using var http = new HttpClient(plugin) { BaseAddress = new("http://localhost/") };
        var config = AppConfig.Defaults(); var mouse = Channel.CreateUnbounded<MouseEvent>();
        var dispatcher = new HapticDispatcher(http, config, mouse.Reader, alertClock: clock);
        // Both queues filled before the dispatcher starts: High takes precedence over waiting Low.
        mouse.Writer.TryWrite(new(MouseEventKind.LeftDown, System.Diagnostics.Stopwatch.GetTimestamp())); dispatcher.SubmitAgent(Approval());
        using var stop = new CancellationTokenSource(); var worker = dispatcher.RunAsync(stop.Token);
        try
        {
            await Until(() => dispatcher.Snapshot().Ducking); Assert.Empty(plugin.Posts); Assert.Contains(dispatcher.Snapshot().Recent, r => r.Result == "ducked");
            mouse.Writer.TryWrite(new(MouseEventKind.RightDown, System.Diagnostics.Stopwatch.GetTimestamp())); await Until(() => dispatcher.Snapshot().Recent.Count(r => r.Result == "ducked") == 2);
            clock.At(149); await Task.Delay(20); Assert.Empty(plugin.Posts);
            clock.At(150); await Until(() => plugin.Posts.Count == 1); Assert.Equal("ringing", plugin.Posts.Single());
            clock.At(400); await Task.Delay(30); clock.At(999); await Task.Delay(20); Assert.True(dispatcher.Snapshot().Ducking);
            clock.At(1000); await Until(() => !dispatcher.Snapshot().Ducking);
            mouse.Writer.TryWrite(new(MouseEventKind.LeftDown, System.Diagnostics.Stopwatch.GetTimestamp())); await Until(() => plugin.Posts.Count == 2); Assert.Equal("subtle_collision", plugin.Posts.Last());
        }
        finally { stop.Cancel(); await worker; }
    }
    [Fact] public async Task UnknownNextHookCancelsRepeatsThroughPipelineWithoutChangingClassification()
    {
        using var temp = new TemporaryFolder(); var clock = new Clock(); using var plugin = new Plugin(); using var http = new HttpClient(plugin) { BaseAddress = new("http://localhost/") };
        var config = AppConfig.Defaults(); config.AgentMappings.Options.Ducking = new() { PreGapMs = 0, TailMs = 0, WaveformAssumedMs = 1 };
        config.AgentMappings.Options.Repeat["approval"] = new() { Enabled = true, IntervalSec = 1, MaxRepeats = 3 };
        var dispatcher = new HapticDispatcher(http, config, Channel.CreateUnbounded<MouseEvent>().Reader, agentForeground: () => new("browser.exe", 100), alertClock: clock);
        var pipeline = new AgentPipeline(dispatcher, temp.Path); using var stop = new CancellationTokenSource(); var worker = dispatcher.RunAsync(stop.Token);
        try
        {
            await Until(() => dispatcher.Snapshot().Connection == "connected");
            pipeline.Process(new("codex", "{\"hook_event_name\":\"PermissionRequest\",\"session_id\":\"s\"}", DateTimeOffset.UtcNow)); await Until(() => plugin.Posts.Count == 1);
            clock.At(1000); await Until(() => plugin.Posts.Count == 2); Assert.Contains(dispatcher.Snapshot().Recent, r => r.Repeat == "repeat 1/3");
            var ignored = pipeline.Process(new("codex", "{\"hook_event_name\":\"UnknownHook\",\"session_id\":\"s\"}", DateTimeOffset.UtcNow)); Assert.Equal(AgentEventKind.Unknown, ignored.Kind);
            await Until(() => dispatcher.Snapshot().Recent.Any(r => r.Result == "disabled")); await Task.Delay(20); clock.At(2000); await Task.Delay(40); Assert.Equal(2, plugin.Posts.Count);
        }
        finally { stop.Cancel(); await worker; }
    }
}
