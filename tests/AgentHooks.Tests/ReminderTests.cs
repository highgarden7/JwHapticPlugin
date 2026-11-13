using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using JwHapticMapper.Agents;
using JwHapticMapper.Config;
using JwHapticMapper.Haptics;
using JwHapticMapper.Input;
using Xunit;
namespace AgentHooks.Tests;
public sealed class ReminderTests
{
    private sealed class Clock : IAlertClock { public double Time; public double NowMs => Volatile.Read(ref Time); public void At(double t) => Volatile.Write(ref Time, t); }
    private static AgentEvent E(Clock clock, AgentEventKind kind = AgentEventKind.AgentApproval, string source = "codex", string session = "s", string hook = "PermissionRequest") => new(kind, source, session, "C:/project", "project", hook, DateTimeOffset.UnixEpoch.AddMilliseconds(clock.NowMs));
    [Fact] public void MouseIdleBoundaryDisplacementJitterAndClicks()
    {
        var clock = new Clock(); var tracker = new MouseActivityTracker(clock); tracker.Observe(0, 0, true);
        clock.At(19999); Assert.Equal(MouseActivityState.Active, tracker.State(20)); clock.At(20000); Assert.Equal(MouseActivityState.Idle, tracker.State(20));
        tracker.Monitor(true, 15);
        for (int i = 0; i < 100; i++) { tracker.Observe(1, 1, true); tracker.Observe(0, 0, true); }
        Assert.Equal(0, tracker.Snapshot().Activation); Assert.Equal(MouseActivityState.Active, tracker.State(20));
        tracker.Observe(8, 0, true); Assert.Equal(0, tracker.Snapshot().Activation); tracker.Observe(15, 0, true); Assert.Equal(1, tracker.Snapshot().Activation);
        tracker.Observe(15, 0, false); Assert.Equal(2, tracker.Snapshot().Activation);
        tracker.Monitor(false, 15); long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) tracker.Observe(i, 0, true, 20000);
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }
    [Fact] public void ReactionAcknowledgesButLaterActivationWaitsConfiguredDelay()
    {
        var clock = new Clock(); var queue = new PendingReminderQueue<string>(clock); var options = new AgentReminderOptions();
        queue.Register(E(clock), "ring", options); Assert.Equal("pending", Assert.Single(queue.Changes()).Result);
        clock.At(1999); queue.Tick(new(1999, 1, 1999), options); Assert.Equal(0, queue.Count); Assert.Equal("acknowledged", Assert.Single(queue.Changes()).Result);
        clock.At(3000); queue.Register(E(clock), "ring", options); queue.Changes();
        clock.At(5001); queue.Tick(new(5001, 2, 5001), options); clock.At(5400); Assert.Empty(queue.TakeDue());
        clock.At(5401); var batch = queue.TakeDue(); Assert.Single(batch); Assert.Empty(queue.TakeDue()); queue.Complete(batch.Select(e => e.Id).ToArray());
        Assert.Equal("reminded", Assert.Single(queue.Changes()).Result); Assert.Equal(0, queue.Count);
    }
    [Theory] [InlineData("claude", "PostToolUse")] [InlineData("claude", "UserPromptSubmit")] [InlineData("codex", "PostToolUse")] [InlineData("codex", "UserPromptSubmit")]
    public void CancelSignalsAreSilentAndClearOnlyMatchingAttention(string source, string hook)
    {
        var clock = new Clock(); var queue = new PendingReminderQueue<string>(clock); var options = new AgentReminderOptions();
        queue.Register(E(clock, source: source), "approval", options); queue.Register(E(clock, AgentEventKind.AgentQuestion, source), "question", options); queue.Register(E(clock, AgentEventKind.AgentIdle, source), "idle", options);
        queue.Register(E(clock, source: source, session: "other"), "other", options); queue.Changes(); clock.At(1);
        var signal = AgentEventClassifier.Classify(source, JsonSerializer.Serialize(new { hook_event_name = hook, session_id = "s", tool_name = "Bash", cwd = "C:/project" }), Array.Empty<string>(), receivedAt: E(clock).ReceivedAt);
        Assert.Equal(AgentEventKind.CancelSignal, signal.Kind); Assert.DoesNotContain(AgentEventCatalog.All, e => e.HookName == hook);
        queue.Observe(signal); Assert.Equal(2, queue.Count); Assert.All(queue.Changes(), c => { Assert.Equal("cancelled", c.Result); Assert.Equal("handled", c.Reason); });
    }
    [Fact] public void SessionProgressSupersedesAndLateRegistrationCannotReviveHandledAlert()
    {
        var clock = new Clock(); var queue = new PendingReminderQueue<string>(clock); var options = new AgentReminderOptions();
        var old = E(clock); queue.Register(old, "old", options); clock.At(10); var newer = E(clock); queue.Observe(newer); queue.Register(newer, "new", options);
        Assert.Equal("new", Assert.Single(queue.Current()).Value); Assert.Contains(queue.Changes(), c => c.Reason == "superseded");
        clock.At(20); queue.Observe(E(clock, AgentEventKind.AgentDone, hook: "Stop")); Assert.Equal(0, queue.Count);
        clock.At(30); queue.Observe(E(clock, AgentEventKind.CancelSignal, hook: "PostToolUse")); queue.Register(old, "late old", options); Assert.Equal(0, queue.Count);
    }
    [Fact] public void ExpiryOffPriorityAndCountTicks()
    {
        var clock = new Clock(); var queue = new PendingReminderQueue<string>(clock); var options = new AgentReminderOptions { MaxPendingMin = 1, StopExpireMin = 2 }; options.Events["stop"] = true;
        queue.Register(E(clock, AgentEventKind.AgentDone), "stop", options); queue.Register(E(clock, AgentEventKind.AgentIdle), "idle", options); queue.Register(E(clock, AgentEventKind.AgentQuestion), "question", options); queue.Register(E(clock), "approval", options);
        Assert.Equal(new[] { "approval", "question", "idle", "stop" }, queue.Current().Select(e => e.Value)); queue.Changes();
        clock.At(60000); queue.Tick(new(0, 0, 0), options); Assert.Equal(2, queue.Count); Assert.Equal(2, queue.Changes().Length);
        queue.Clear("off"); Assert.All(queue.Changes(), c => Assert.Equal("off", c.Reason)); Assert.Equal(0, queue.Count);
        var action = ReminderPattern.Compose(new() { Waveform = "ringing" }, 20, true, true);
        Assert.Equal(3, action.Sequence!.Count(s => s.Waveform == "subtle_collision")); Assert.Equal(360, action.Sequence!.Sum(s => s.DelayMs ?? 0));
        Assert.Null(ReminderPattern.Compose(new() { Waveform = "ringing" }, 20, false, true).Sequence);
        Assert.Null(ReminderPattern.Compose(new() { Waveform = "ringing" }, 20, true, false).Sequence);
    }
    [Fact] public void RepeatsDeferWithoutConsumingCountAndCancelOnReplacement()
    {
        var clock = new Clock(); var repeat = new AlertRepeater<string>(clock); repeat.Register(E(clock), "ring", new() { Enabled = true, IntervalSec = 1 });
        clock.At(5000); Assert.Empty(repeat.Tick(true, new("browser.exe", 100), Array.Empty<string>(), defer: true));
        var next = Assert.Single(repeat.Tick(true, new("browser.exe", 100), Array.Empty<string>())); Assert.Equal(1, next.Number);
        repeat.Observe("codex", "s"); clock.At(10000); Assert.Empty(repeat.Tick(true, new("browser.exe", 100), Array.Empty<string>()));
    }
    [Fact] public void ActivationDuringQueuedBatchIsRetainedOnlyForAlertsAlreadyCreated()
    {
        var clock = new Clock(); var queue = new PendingReminderQueue<string>(clock); var options = new AgentReminderOptions { ReactionWindowMs = 0, ActivateDelayMs = 0 };
        queue.Register(E(clock), "first", options); clock.At(1); queue.Tick(new(1, 1, 1), options); var first = queue.TakeDue(); Assert.Single(first);
        clock.At(2); queue.Register(E(clock, session: "second"), "second", options); clock.At(3); queue.Tick(new(3, 2, 3), options);
        Assert.Empty(queue.TakeDue()); queue.Complete(first.Select(e => e.Id).ToArray());
        Assert.Equal("second", Assert.Single(queue.TakeDue()).Value);
        queue.Complete(first.Select(e => e.Id).ToArray()); // a late completion from an older batch cannot release the new batch
        clock.At(4); queue.Tick(new(4, 3, 4), options); Assert.Empty(queue.TakeDue());
        queue.Clear("off"); Assert.Equal(0, queue.Count); Assert.Contains(queue.Changes(), c => c.Reason == "off");
    }
    [Fact] public void V5BackupPreservesMouseAndRemovesNowReservedRawMappings()
    {
        using var temp = new TemporaryFolder(); var config = AppConfig.Defaults(); config.Version = 5;
        config.AgentMappings.Codex["raw.PostToolUse"] = new() { Mode = AgentMappingMode.custom, Action = new() { Waveform = "knock" } };
        var node = JsonNode.Parse(JsonSerializer.Serialize(config, AppConfig.Options))!; node["agentMappings"]!["options"]!.AsObject().Remove("reminder");
        string json = node.ToJsonString(); File.WriteAllText(Path.Combine(temp.Path, "config.json"), json);
        var migrated = AppConfig.Read(temp.Path); Assert.Equal(6, migrated.Version); Assert.Equal(json, File.ReadAllText(Path.Combine(temp.Path, "config.v5.bak")));
        Assert.Equal(JsonSerializer.Serialize(config.Profiles, AppConfig.Options), JsonSerializer.Serialize(migrated.Profiles, AppConfig.Options)); Assert.False(migrated.AgentMappings.Codex.ContainsKey("raw.PostToolUse")); Assert.True(migrated.AgentMappings.Options.Reminder.Enabled);
        migrated.AgentMappings.Options.Reminder.IdleSec = 0; Assert.Throws<JsonException>(() => migrated.Validate());
    }
    private sealed class Plugin : HttpMessageHandler
    {
        public ConcurrentQueue<string> Posts = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Post) { Posts.Enqueue(request.RequestUri!.Segments.Last()); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)); }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.AbsolutePath == "/health" ? "{\"ok\":true}" : "[\"ringing\",\"knock\",\"subtle_collision\",\"damp_collision\",\"damp_state_change\"]") });
        }
    }
    private static async Task Until(Func<bool> condition) { using var limit = new CancellationTokenSource(6000); while (!condition()) await Task.Delay(5, limit.Token); }
    [Fact] public async Task IdleStillPlaysImmediatelyDefersRepeatsThenRemindsOnceOnMouseActivation()
    {
        var clock = new Clock(); var tracker = new MouseActivityTracker(clock); tracker.Observe(0, 0, true);
        using var plugin = new Plugin(); using var http = new HttpClient(plugin) { BaseAddress = new("http://localhost/") };
        var config = AppConfig.Defaults(); config.AgentMappings.Options.Ducking = new() { PreGapMs = 0, TailMs = 0, WaveformAssumedMs = 1 };
        config.AgentMappings.Options.Reminder = new() { IdleSec = 1, ReactionWindowMs = 200 }; config.AgentMappings.Options.RuleOptions["common:approval"] = new() { MinIntervalMs = 0 };
        config.AgentMappings.Options.Repeat["approval"] = new() { Enabled = true, IntervalSec = 1 };
        var dispatcher = new HapticDispatcher(http, config, Channel.CreateUnbounded<MouseEvent>().Reader, agentForeground: () => new("browser.exe", 100), alertClock: clock, mouseActivity: tracker);
        using var stop = new CancellationTokenSource(); var worker = dispatcher.RunAsync(stop.Token);
        try
        {
            await Until(() => dispatcher.Snapshot().Connection == "connected"); dispatcher.SubmitAgent(E(clock)); await Until(() => plugin.Posts.Count == 1); Assert.Equal(0, dispatcher.Snapshot().PendingReminders);
            clock.At(2000); dispatcher.SubmitAgent(E(clock)); await Until(() => plugin.Posts.Count == 2 && dispatcher.Snapshot().PendingReminders == 1);
            clock.At(4000); await Task.Delay(40); Assert.Equal(2, plugin.Posts.Count); // repeat remains deferred
            tracker.Observe(14, 0, true); await Task.Delay(20); Assert.Equal(2, plugin.Posts.Count); tracker.Observe(15, 0, true); await Task.Delay(20);
            clock.At(4399); await Task.Delay(20); Assert.Equal(2, plugin.Posts.Count); clock.At(4400); await Until(() => plugin.Posts.Count == 3 && dispatcher.Snapshot().PendingReminders == 0);
            Assert.Contains(dispatcher.Snapshot().Recent, r => r.Result == "reminded"); clock.At(10000); await Task.Delay(40); Assert.Equal(3, plugin.Posts.Count);
        }
        finally { stop.Cancel(); await worker; }
    }
    [Fact] public async Task ControlSignalCannotSoundOrReviveQueuedPending()
    {
        var clock = new Clock(); var tracker = new MouseActivityTracker(clock); clock.At(30000);
        using var plugin = new Plugin(); using var http = new HttpClient(plugin) { BaseAddress = new("http://localhost/") };
        var config = AppConfig.Defaults(); config.AgentMappings.Options.Ducking.PreGapMs = 0;
        var dispatcher = new HapticDispatcher(http, config, Channel.CreateUnbounded<MouseEvent>().Reader, alertClock: clock, mouseActivity: tracker);
        using var temp = new TemporaryFolder(); var pipeline = new AgentPipeline(dispatcher, temp.Path);
        dispatcher.SubmitAgent(E(clock)); clock.At(30001);
        var signal = pipeline.Process(new("codex", "{\"hook_event_name\":\"PostToolUse\",\"session_id\":\"s\",\"tool_name\":\"Bash\",\"cwd\":\"C:/project\"}", E(clock).ReceivedAt));
        Assert.Equal(AgentEventKind.CancelSignal, signal.Kind);
        using var stop = new CancellationTokenSource(); var worker = dispatcher.RunAsync(stop.Token);
        try { await Until(() => plugin.Posts.Count == 1); Assert.Equal(0, dispatcher.Snapshot().PendingReminders); Assert.DoesNotContain(dispatcher.Snapshot().Recent, r => r.Event == "CancelSignal"); }
        finally { stop.Cancel(); await worker; }
    }
}
