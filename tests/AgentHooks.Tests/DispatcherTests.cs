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

public class DispatcherTests
{
    private static async Task Until(Func<bool> predicate) { using var limit = new CancellationTokenSource(5000); while (!predicate()) await Task.Delay(10, limit.Token); }
    private sealed class Plugin : HttpMessageHandler
    {
        public ConcurrentQueue<string> Posts = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post) { Posts.Enqueue(request.RequestUri!.Segments.Last()); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)); }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.AbsolutePath == "/health" ? "{\"ok\":true}" : "[\"ringing\",\"knock\",\"completed\",\"damp_state_change\",\"subtle_collision\",\"damp_collision\"]") });
        }
    }
    [Fact] public async Task HttpSamplesClassifyResolveConditionsAndUseExistingSequenceEngine()
    {
        using var temp = new TemporaryFolder(); using var plugin = new Plugin(); using var http = new HttpClient(plugin) { BaseAddress = new("http://localhost/") };
        var config = AppConfig.Defaults();
        config.AgentMappings.Claude["question"] = new() { Mode = AgentMappingMode.inherit, Conditions = new() { new() { CwdContains = "stayg", Action = new() { Sequence = new() { new() { Waveform = "ringing" }, new() { DelayMs = 20 }, new() { Waveform = "completed" } } } } } };
        config.AgentMappings.Codex["stop"] = new() { Mode = AgentMappingMode.custom, Action = new() { Waveform = "knock" } };
        config.AgentMappings.Claude["raw.SessionStart"] = new() { Mode = AgentMappingMode.custom, Action = new() { Waveform = "completed" } };
        var dispatcher = new HapticDispatcher(http, config, Channel.CreateBounded<MouseEvent>(32).Reader, () => new("browser.exe", true, 10));
        var pipeline = new AgentPipeline(dispatcher, temp.Path); int port = TestPorts.Free();
        await using var server = new AgentHttpServer(p => { pipeline.Process(p); return Task.CompletedTask; }, port: port); server.Start(); Assert.StartsWith("수신 중", server.State);
        using var sender = new HttpClient { BaseAddress = new(server.ListenAddress), Timeout = TimeSpan.FromSeconds(2) };
        using var stop = new CancellationTokenSource(); var worker = dispatcher.RunAsync(stop.Token);
        async Task Send(string source, string key, string cwd)
        {
            using var response = await sender.PostAsync("agent/" + source, new StringContent(AgentTestSamples.Json(new(source, key, cwd)), System.Text.Encoding.UTF8, "application/json")); Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        }
        try
        {
            await Until(() => dispatcher.Snapshot().Connection == "connected");
            await Send("claude", "question", @"C:\work\stayg"); await Until(() => plugin.Posts.Count == 2);
            Assert.Equal(new[] { "ringing", "completed" }, plugin.Posts.ToArray()); Assert.All(dispatcher.Snapshot().Recent.Where(r => r.Source == "claude"), row => Assert.Equal("조건: stayg", row.AppliedMapping));
            await Send("codex", "stop", "other"); await Until(() => plugin.Posts.Count == 3); Assert.Equal("knock", plugin.Posts.Last());
            Assert.Contains(dispatcher.Snapshot().Recent, r => r.Source == "codex" && r.AppliedMapping == "직접");
            await Send("claude", "raw.SessionStart", "other"); await Until(() => plugin.Posts.Count == 4); Assert.Contains(dispatcher.Snapshot().Recent, r => r.Event == "raw.SessionStart" && r.HookEvent == "SessionStart" && r.AppliedMapping == "직접");
            dispatcher.SetEnabled(false); await Send("codex", "approval", "other"); await Until(() => dispatcher.Snapshot().Recent.Any(r => r.Event == "AgentApproval")); Assert.Equal(4, plugin.Posts.Count);
        }
        finally { stop.Cancel(); await worker; }
    }
    [Fact] public async Task AgentsUseDefaultAcrossFullscreenAndProfileSwitches()
    {
        using var plugin = new Plugin(); using var http = new HttpClient(plugin) { BaseAddress = new("http://localhost/") };
        var config = AppConfig.Defaults(); config.FullscreenAutoDisable = true; config.Profiles.Add(new() { Name = "Code", Match = new() { ProcessNames = new() { "Code.exe" } } });
        var foreground = new ForegroundContext("Code.exe", true, 10);
        var dispatcher = new HapticDispatcher(http, config, Channel.CreateBounded<MouseEvent>(32).Reader, () => foreground);
        using var stop = new CancellationTokenSource(); var worker = dispatcher.RunAsync(stop.Token);
        try
        {
            await Until(() => dispatcher.Snapshot().Connection == "connected");
            dispatcher.SubmitAgent(new(AgentEventKind.AgentQuestion, "codex", "s", "C:/project", "project", "PreToolUse", DateTimeOffset.UtcNow, "request_user_input"));
            await Until(() => plugin.Posts.Count == 1); foreground = new("browser.exe", false, 20);
            await Until(() => plugin.Posts.Count == 2);
            Assert.All(plugin.Posts, n => Assert.Equal("knock", n));
            var rows = dispatcher.Snapshot().Recent.Where(r => r.Source == "codex").ToArray(); Assert.All(rows, r => { Assert.Equal("Default", r.Profile); Assert.Equal("project", r.Project); Assert.Equal("PreToolUse", r.HookEvent); Assert.Equal("request_user_input", r.ToolName); });
        }
        finally { stop.Cancel(); await worker; }
    }
    [Fact] public async Task SourceSpecificRulesAndActiveInputFilter()
    {
        using var plugin = new Plugin(); using var http = new HttpClient(plugin) { BaseAddress = new("http://localhost/") };
        var config = AppConfig.Defaults(); config.AgentMappings.Options.SuppressWhenForeground.Enabled = true; config.AgentMappings.Options.RuleOptions["common:approval"] = new() { MinIntervalMs = 0 };
        config.AgentMappings.Codex["stop"] = new() { Mode = AgentMappingMode.off };
        var activity = new AgentForegroundState("Code.exe", 1);
        var dispatcher = new HapticDispatcher(http, config, Channel.CreateBounded<MouseEvent>(32).Reader, agentForeground: () => activity);
        using var stop = new CancellationTokenSource(); var worker = dispatcher.RunAsync(stop.Token);
        try
        {
            await Until(() => dispatcher.Snapshot().Connection == "connected");
            AgentEvent Input(AgentEventKind type, string source = "codex") => new(type, source, "s", "", "", "PermissionRequest", DateTimeOffset.UtcNow);
            dispatcher.SubmitAgent(Input(AgentEventKind.AgentApproval)); await Until(() => dispatcher.Snapshot().Recent.Any()); Assert.Empty(plugin.Posts);
            activity = activity with { IdleSeconds = 15 }; dispatcher.SubmitAgent(Input(AgentEventKind.AgentApproval)); await Until(() => plugin.Posts.Count == 1); Assert.Equal("ringing", plugin.Posts.Single());
            dispatcher.SubmitAgent(Input(AgentEventKind.AgentDone)); await Until(() => dispatcher.Snapshot().Recent.Any(r => r.Event == "AgentDone")); Assert.Single(plugin.Posts);
            dispatcher.SubmitAgent(Input(AgentEventKind.AgentDone, "claude")); await Until(() => plugin.Posts.Count == 2); Assert.Equal("damp_state_change", plugin.Posts.Last());
        }
        finally { stop.Cancel(); await worker; }
    }
    [Fact] public void AutoToolObservationPersistsButStopTestDoesNotConfirmIt()
    {
        using var temp = new TemporaryFolder(); using var http = new HttpClient { BaseAddress = new("http://localhost/") };
        var dispatcher = new HapticDispatcher(http, AppConfig.Defaults(), Channel.CreateBounded<MouseEvent>(32).Reader);
        var pipeline = new AgentPipeline(dispatcher, temp.Path);
        pipeline.Process(new("codex", ClassifierTests.Payload("Stop", "Sample response ended."), DateTimeOffset.UtcNow)); Assert.False(pipeline.CodexToolObserved);
        var tool = pipeline.Process(new("codex", ClassifierTests.Payload("PreToolUse", tool: "request_user_input_async"), DateTimeOffset.UtcNow)); Assert.Equal(AgentEventKind.AgentQuestion, tool.Kind); Assert.True(pipeline.CodexToolObserved);
        Assert.True(new AgentPipeline(dispatcher, temp.Path).CodexToolObserved);
        Assert.Equal(AgentEventKind.AgentDone, pipeline.Process(new("codex", ClassifierTests.Payload("Stop", "Continue?"), DateTimeOffset.UtcNow)).Kind);
    }
}
