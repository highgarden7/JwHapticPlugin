using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Threading.Channels;
using JwHapticMapper.Config;
using JwHapticMapper.Input;
using JwHapticMapper.Haptics;

if (args.Contains("--write-examples"))
{
    var defaults = AppConfig.Defaults();
    File.WriteAllText("src/JwHapticMapper/config.default.json", System.Text.Json.JsonSerializer.Serialize(defaults, AppConfig.Options));
    var sample = AppConfig.Clone(defaults);
    sample.Default.Wheel.EndWaveform = "damp_state_change";
    sample.Default.Rules.Add(new() { Trigger = new() { Type = TriggerType.LeftDown, Modifiers = new() { Modifier.Ctrl } }, Action = new() { Waveform = "damp_collision" } });
    sample.Default.Rules.Single(r => r.Trigger.Type == TriggerType.DoubleClick).Enabled = true;
    sample.Default.Rules.Single(r => r.Trigger.Type == TriggerType.LongPress).Enabled = true;
    sample.Default.Rules.Single(r => r.Trigger.Type == TriggerType.DragStart).Enabled = true;
    sample.Default.Rules.Single(r => r.Trigger.Type == TriggerType.DragEnd).Enabled = true;
    sample.Profiles.Add(new() { Name = "VS Code", Match = new() { ProcessNames = new() { "Code.exe" } }, Rules = new() { new() { Trigger = new() { Type = TriggerType.X1Down }, Action = new() { Waveform = null, Sequence = new() { new() { Waveform = "subtle_collision" }, new() { DelayMs = 80 }, new() { Waveform = "damp_collision" } } } } } });
    sample.Profiles.Add(new() { Name = "Browser", Match = new() { ProcessNames = new() { "chrome.exe", "msedge.exe", "firefox.exe" } }, Rules = new() { new() { Trigger = new() { Type = TriggerType.RightDown }, Action = new() { Waveform = "damp_state_change" } } } });
    foreach (var definition in AgentEventCatalog.Normalized)
    {
        sample.AgentMappings.Claude[definition.Key] = new() { Mode = AgentMappingMode.inherit };
        sample.AgentMappings.Codex[definition.Key] = new() { Mode = definition.Supports("codex") ? AgentMappingMode.inherit : AgentMappingMode.off };
    }
    sample.AgentMappings.Claude["question"].Conditions.Add(new() { CwdContains = "stayg", Action = new() { Sequence = new() { new() { Waveform = "knock" }, new() { DelayMs = 80 }, new() { Waveform = "damp_state_change" } } } });
    sample.AgentMappings.Codex["stop"] = new() { Mode = AgentMappingMode.custom, Action = new() { Waveform = "completed" } };
    sample.AgentMappings.Claude["raw.PreCompact"] = new() { Mode = AgentMappingMode.custom, Action = new() { Waveform = "damp_state_change" } };
    sample.AgentMappings.Codex["raw.SubagentStop"] = new() { Mode = AgentMappingMode.off, Action = new() { Waveform = "completed" } };
    sample.Validate(); File.WriteAllText("src/JwHapticMapper/config.v6.example.json", System.Text.Json.JsonSerializer.Serialize(sample, AppConfig.Options));
    var legacy = AppConfig.Clone(defaults); legacy.Version = 3; legacy.Default.Rules.AddRange(AppConfig.AgentDefaults());
    legacy.Default.Rules.Single(r => r.Trigger.Type == TriggerType.AgentDone).Action.Waveform = "completed";
    legacy.Default.Rules.Single(r => r.Trigger.Type == TriggerType.AgentDone).MinIntervalMs = 71;
    legacy.Default.Rules.Single(r => r.Trigger.Type == TriggerType.AgentDone).Trigger.IgnoreWhenForeground = true;
    legacy.Default.Rules.Add(new() { Trigger = new() { Type = TriggerType.AgentDone, Source = AgentSource.claude }, Action = new() { Waveform = "knock" }, MinIntervalMs = 99 });
    legacy.Default.Rules.Add(new() { Trigger = new() { Type = TriggerType.AgentQuestion, Source = AgentSource.codex }, Enabled = false, Action = new() { Waveform = "ringing" } });
    var oldJson = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(legacy, AppConfig.Options))!;
    oldJson.AsObject().Remove("agentMappings"); oldJson["agents"]!["foregroundProcesses"] = new System.Text.Json.Nodes.JsonArray("Code.exe", "WindowsTerminal.exe"); oldJson["agents"]!["activeInputSeconds"] = 10;
    Directory.CreateDirectory("examples");
    string oldText = oldJson.ToJsonString(AppConfig.Options);
    File.WriteAllText("examples/agent-migration.v3.json", oldText);
    File.WriteAllText("examples/agent-migration.v6.json", System.Text.Json.JsonSerializer.Serialize(AppConfig.Parse(oldText, out _), AppConfig.Options));
    var hookExamples = new JwHapticMapper.Agents.HookInstaller(Path.Combine(Path.GetTempPath(), "MapperHookExamples-" + Guid.NewGuid()));
    foreach (string source in new[] { "claude", "codex" }) File.WriteAllText("examples/reminder-hooks." + source + ".json", hookExamples.Plan(source, true).After);
    File.WriteAllText("examples/reminder-forward.ps1", JwHapticMapper.Agents.HookInstaller.ForwardScript);
}

static void Check(bool value, string name) { if (!value) throw new Exception(name); Console.WriteLine("PASS " + name); }
static async Task Until(Func<bool> condition) { var sw = Stopwatch.StartNew(); while (!condition()) { if (sw.ElapsedMilliseconds > 6000) throw new TimeoutException(); await Task.Delay(5); } }
static long At(int ms) => Stopwatch.GetTimestamp() + (long)(ms * Stopwatch.Frequency / 1000.0);
static MouseEvent E(MouseEventKind kind, int ms = 0, int x = 0, ModifierKeys mods = ModifierKeys.None) => new(kind, At(ms), x, 0, mods);
var gestures = new GestureMachine(500, 4, 4, 4, 4);
var first = E(MouseEventKind.LeftDown);
Check(gestures.Process(first).Select(e => e.Type).SequenceEqual(new[] { TriggerType.LeftDown }), "first click immediate");
gestures.Process(first with { Kind = MouseEventKind.LeftUp, Timestamp = At(20) }).ToArray();
Check(gestures.Process(first with { Timestamp = At(100) }).Any(e => e.Type == TriggerType.DoubleClick), "double click adds gesture");
gestures.Reset(); gestures.Process(first).ToArray();
Check(gestures.Tick(first.Timestamp + Stopwatch.Frequency * 499 / 1000, 500) == null && gestures.Tick(first.Timestamp + Stopwatch.Frequency * 510 / 1000, 500)?.Type == TriggerType.LongPress && gestures.Tick(first.Timestamp + Stopwatch.Frequency * 700 / 1000, 500) == null, "long press once at threshold");
gestures.Reset(); gestures.Process(first).ToArray(); gestures.Process(E(MouseEventKind.Move, 10, 1)).ToArray();
Check(gestures.Tick(At(600), 500) == null, "any movement suppresses long press");
Check(gestures.Process(E(MouseEventKind.Move, 20, 5)).Any(e => e.Type == TriggerType.DragStart) && gestures.Process(E(MouseEventKind.LeftUp, 30, 5)).Any(e => e.Type == TriggerType.DragEnd), "drag starts and ends");
var wheel = new WheelMachine(); var settings = new WheelSettings { EndWaveform = "subtle_collision" };
Check(Enumerable.Range(0, 4).All(i => wheel.Tick(At(i * 10), settings)) && !wheel.Tick(At(45), settings) && wheel.Stopped(At(250), settings) && !wheel.Stopped(At(260), settings), "wheel threshold and one stop pulse");
string v1 = "{\"enabled\":false,\"mappings\":[{\"event\":\"LeftDown\",\"waveform\":\"damp_collision\",\"enabled\":true,\"minIntervalMs\":42}]}";
string folder = Path.Combine(Path.GetTempPath(), "MapperSmoke-" + Guid.NewGuid()); Directory.CreateDirectory(folder);
try
{
    File.WriteAllText(Path.Combine(folder, "config.json"), v1); var migrated = AppConfig.Read(folder);
    Check(File.ReadAllText(Path.Combine(folder, "config.v1.bak")) == v1 && migrated.Version == 6 && !migrated.Enabled && migrated.Default.Rules.Single(r => r.Trigger.Type == TriggerType.LeftDown).MinIntervalMs == 42, "v1 migration preserves original and values");
    AppConfig.Read(folder); Check(File.ReadAllText(Path.Combine(folder, "config.v1.bak")) == v1, "migration idempotent");
}
finally { Directory.Delete(folder, true); }
var config = AppConfig.Defaults();
var sequenceJson = "{\"sequence\":[{\"waveform\":\"subtle_collision\"},{\"delayMs\":80},{\"waveform\":\"damp_collision\"}]}";
var parsedAction = System.Text.Json.JsonSerializer.Deserialize<HapticAction>(sequenceJson, AppConfig.Options)!;
AppConfig.ValidateAction(parsedAction, 1500);
Check(parsedAction.Waveform == null && parsedAction.Sequence!.Count == 3, "sequence JSON without waveform round-trips");
Rule RuleFor(TriggerType t, string wave = "subtle_collision", params Modifier[] mods) => new() { Trigger = new() { Type = t, Modifiers = mods.ToList() }, Action = new() { Waveform = wave }, MinIntervalMs = 0 };
config.Default.Rules = new() { RuleFor(TriggerType.LeftDown), RuleFor(TriggerType.LeftUp), RuleFor(TriggerType.WheelUp), RuleFor(TriggerType.WheelDown), RuleFor(TriggerType.LeftDown, "damp_collision", Modifier.Ctrl) };
var code = new Profile { Name = "VS Code", Match = new() { ProcessNames = new() { "Code.exe" } }, Rules = new() { RuleFor(TriggerType.LeftDown, "damp_collision") } };
config.Profiles.Add(code); config.Validate(new[] { "subtle_collision", "damp_collision" });
Check(HapticDispatcher.SelectProfile(config, "CODE.EXE") == code && HapticDispatcher.Resolve(config, code, TriggerType.LeftUp, ModifierKeys.None) != null && HapticDispatcher.Resolve(config, code, TriggerType.LeftDown, ModifierKeys.None)!.Action.Waveform == "damp_collision", "profile selection, inheritance and overrides");
Check(HapticDispatcher.Resolve(config, code, TriggerType.LeftDown, ModifierKeys.Ctrl)!.Action.Waveform == "damp_collision" && HapticDispatcher.Resolve(config, code, TriggerType.LeftDown, ModifierKeys.Ctrl | ModifierKeys.Shift) == null, "exact modifier matching");
config.Default.Rules[0].MinIntervalMs = -1;
try { config.Validate(); throw new Exception("negative interval accepted"); } catch (System.Text.Json.JsonException) { Check(true, "negative interval rejected"); }
config.Default.Rules[0].MinIntervalMs = 100;
using var handler = new FakePlugin(); using var http = new HttpClient(handler) { BaseAddress = new("http://localhost/"), Timeout = TimeSpan.FromMilliseconds(500) };
var context = new ForegroundContext("browser.exe", false, 1);
var channel = Channel.CreateBounded<MouseEvent>(new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest });
var dispatcher = new HapticDispatcher(http, config, channel.Reader, () => Volatile.Read(ref context));
using var stop = new CancellationTokenSource(); var worker = dispatcher.RunAsync(stop.Token);
await Until(() => dispatcher.Snapshot().Connection == "connected");
channel.Writer.TryWrite(E(MouseEventKind.LeftDown, -1000)); await Until(() => dispatcher.Snapshot().Dropped == 1);
Check(handler.Posts.Count == 0, "stale events never posted");
channel.Writer.TryWrite(E(MouseEventKind.LeftDown)); channel.Writer.TryWrite(E(MouseEventKind.LeftDown));
await Until(() => dispatcher.Snapshot().Recent.Any(r => r.Result == "throttled"));
Check(handler.Posts.Count == 1 && dispatcher.Snapshot().Samples == 1, "throttle and latency");
dispatcher.SetEnabled(false); channel.Writer.TryWrite(E(MouseEventKind.LeftUp)); await Task.Delay(30); Check(handler.Posts.Count == 1, "global off");
dispatcher.SetEnabled(true); context = context with { Fullscreen = true }; await Until(() => dispatcher.Snapshot().Paused);
channel.Writer.TryWrite(E(MouseEventKind.LeftUp)); await Task.Delay(30); Check(handler.Posts.Count == 1, "fullscreen pause");
context = new("Code.exe", false, 2); await Until(() => dispatcher.Snapshot().Profile == "VS Code");
channel.Writer.TryWrite(E(MouseEventKind.LeftDown)); await Until(() => handler.Posts.Count == 2); Check(handler.Posts.Last() == "damp_collision", "foreground selects override");
handler.Offline = true; channel.Writer.TryWrite(E(MouseEventKind.LeftUp)); await Until(() => dispatcher.Snapshot().Connection == "disconnected");
handler.Offline = false; await Until(() => dispatcher.Snapshot().Connection == "connected"); Check(true, "offline contained and health reconnect");
// Sequence delay must not stall unrelated rules; retrigger cancels old continuation.
config = dispatcher.ConfigSnapshot(); config.Profiles.RemoveAll(p => p.Match != null);
var sequence = RuleFor(TriggerType.RightDown); sequence.Action = new() { Waveform = null, Sequence = new() { new() { Waveform = "subtle_collision" }, new() { DelayMs = 250 }, new() { Waveform = "damp_collision" } } };
config.Default.Rules.Add(sequence); dispatcher.Apply(config); await Task.Delay(30); handler.Posts.Clear();
channel.Writer.TryWrite(E(MouseEventKind.RightDown)); await Until(() => handler.Posts.Count == 1);
channel.Writer.TryWrite(E(MouseEventKind.LeftUp)); await Until(() => handler.Posts.Count == 2); Check(!handler.Posts.Contains("damp_collision"), "sequence does not block other input");
await Task.Delay(70); channel.Writer.TryWrite(E(MouseEventKind.RightDown)); await Until(() => handler.Posts.Count == 3);
await Task.Delay(200); Check(!handler.Posts.Contains("damp_collision"), "retrigger cancels old sequence");
await Until(() => handler.Posts.Count == 4); Check(handler.Posts.Last() == "damp_collision", "restarted sequence completes");
handler.Posts.Clear(); channel.Writer.TryWrite(E(MouseEventKind.RightDown)); await Until(() => handler.Posts.Count == 1);
context = context with { Fullscreen = true }; await Until(() => dispatcher.Snapshot().Paused); await Task.Delay(300);
Check(handler.Posts.Count == 1, "fullscreen cancels in-progress sequence");
context = context with { Fullscreen = false }; await Until(() => !dispatcher.Snapshot().Paused); await Task.Delay(20);
int errorsBefore404 = dispatcher.Snapshot().Recent.Count(r => r.Result == "error" && r.Event == "LeftUp");
handler.NotFound = true; channel.Writer.TryWrite(E(MouseEventKind.LeftUp)); await Until(() => dispatcher.Snapshot().Recent.Count(r => r.Result == "error" && r.Event == "LeftUp") > errorsBefore404);
int before404 = handler.Posts.Count; channel.Writer.TryWrite(E(MouseEventKind.LeftUp)); await Task.Delay(30);
Check(handler.Posts.Count == before404, "404 disables unavailable action"); handler.NotFound = false;
config.Default.SequenceMaxMs = 100;
try { config.Validate(); throw new Exception("overlong sequence accepted"); } catch (System.Text.Json.JsonException) { Check(true, "sequence length validated"); }
stop.Cancel(); await worker; Check(worker.IsCompletedSuccessfully, "clean cancellation");

sealed class FakePlugin : HttpMessageHandler
{
    public volatile bool Offline;
    public volatile bool NotFound;
    public ConcurrentQueue<string> Posts = new();
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (Offline) throw new HttpRequestException("Simulated offline");
        if (request.Method == HttpMethod.Post) { Posts.Enqueue(request.RequestUri!.Segments.Last()); return Task.FromResult(new HttpResponseMessage(NotFound ? HttpStatusCode.NotFound : HttpStatusCode.NoContent)); }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.AbsolutePath == "/health" ? "{\"ok\":true}" : "[\"subtle_collision\",\"damp_collision\"]", Encoding.UTF8, "application/json") });
    }
}
