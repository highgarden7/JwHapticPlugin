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
        var config = AppConfig.Defaults(); var approval = config.Default.Rules.Single(r => r.Trigger.Type == TriggerType.AgentApproval); approval.Trigger.IgnoreWhenForeground = true; approval.MinIntervalMs = 0;
        config.Default.Rules.Add(new Rule { Trigger = new() { Type = TriggerType.AgentDone, Source = AgentSource.codex }, Enabled = false });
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
