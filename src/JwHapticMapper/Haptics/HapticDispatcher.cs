using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using JwHapticMapper.Config;
using JwHapticMapper.Input;
using JwHapticMapper.Agents;
namespace JwHapticMapper.Haptics;

public sealed record EventResult(string Event, string Waveform, double? LatencyMs, string Result, string Profile, string? Source = null, string? Project = null, string? Classification = null, string? HookEvent = null, string? ToolName = null, string? AppliedMapping = null, string? Repeat = null, string? DetailReason = null);
public sealed record StatusSnapshot(string Connection, EventResult[] Recent, double Average, double Maximum, int Samples, long Dropped, string Profile, string Process, bool Paused, bool Ducking = false, int PendingReminders = 0);
public sealed class HapticDispatcher
{
    private readonly HttpClient _http;
    private AppConfig _config;
    private readonly ChannelReader<MouseEvent> _reader;
    private readonly Func<ForegroundContext> _foreground;
    private readonly GestureMachine _gestures;
    private readonly Func<AgentForegroundState> _agentForeground;
    private readonly Channel<(AgentEvent Input, bool Play)> _agentEvents = Channel.CreateBounded<(AgentEvent, bool)>(128);
    private sealed record AlertWork(AgentEvent Input, Rule Rule, AppConfig Config, ForegroundContext Context, long Epoch, long RepeatId = 0, string? Repeat = null, long[]? ReminderIds = null)
    { public HapticPriority Priority => HapticPriority.High; }
    private readonly IAlertClock _alertClock;
    private readonly MouseActivityTracker _mouseActivity;
    private readonly PendingReminderQueue<AlertWork> _pending;
    private readonly Channel<AgentEvent> _cancelSignals = Channel.CreateBounded<AgentEvent>(128);
    private readonly Channel<(long[] Ids, bool Sent)> _reminderCompletions = Channel.CreateUnbounded<(long[], bool)>();
    private int _pendingCount, _clearReminders;
    public double MouseIdleSeconds => _mouseActivity.IdleSeconds;
    public void ClearReminders() => Interlocked.Exchange(ref _clearReminders, 1);
    public void CancelAgent(AgentEvent input) { if (!_cancelSignals.Writer.TryWrite(input)) ObserveAgent(input); }
    private readonly AlertQueue<AlertWork> _alerts;
    private readonly AlertRepeater<AlertWork> _repeats;
    private Task _alertPlayback = Task.CompletedTask;
    private CancellationTokenSource? _alertStop;
    private AgentForegroundState _repeatActivity = new("", double.MaxValue);
    private double _nextActivityAt, _activitySampleAt;
    private int _ducking;
    private long _duckGeneration;
    public bool IsDucking => Volatile.Read(ref _ducking) != 0;
    private readonly WheelMachine _wheel = new();
    private readonly object _gate = new();
    private readonly Queue<EventResult> _recent = new();
    private readonly Queue<double> _latencies = new();
    private readonly Channel<MouseEvent> _overflow = Channel.CreateBounded<MouseEvent>(new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest, AllowSynchronousContinuations = false });
    private readonly Channel<HapticAction> _previews = Channel.CreateBounded<HapticAction>(32);
    private readonly Dictionary<string, long> _last = new();
    private readonly Dictionary<string, Job> _active = new();
    private readonly List<Job> _retired = new();
    private string[] _waveforms = Array.Empty<string>();
    private readonly HashSet<string> _missing = new(StringComparer.Ordinal);
    private string _profile = "Default", _process = "";
    private bool _paused;
    private int _connected, _enabled;
    private long _enabledSince = Stopwatch.GetTimestamp(), _dropped;
    public bool Enabled => Volatile.Read(ref _enabled) != 0;
    public string[] Waveforms { get { lock (_gate) return (string[])_waveforms.Clone(); } }
    public HapticDispatcher(HttpClient http, AppConfig config, ChannelReader<MouseEvent> reader, Func<ForegroundContext>? foreground = null, GestureMachine? gestures = null, Func<AgentForegroundState>? agentForeground = null, IAlertClock? alertClock = null, MouseActivityTracker? mouseActivity = null)
    {
        _http = http; _config = AppConfig.Clone(config); _reader = reader; _enabled = config.Enabled ? 1 : 0;
        _foreground = foreground ?? (() => new("", false)); _gestures = gestures ?? new(500, 4, 4, 4, 4);
        _agentForeground = agentForeground ?? AgentForeground.Current;
        _alertClock = alertClock ?? new AlertClock(); _alerts = new(_alertClock); _repeats = new(_alertClock);
        _mouseActivity = mouseActivity ?? new(_alertClock); _pending = new(_alertClock);
    }
    public bool SubmitAgent(AgentEvent input) => _agentEvents.Writer.TryWrite((input, true));
    public void ObserveAgent(AgentEvent input) { if (!_agentEvents.Writer.TryWrite((input, false))) AppLog.Write("Agent repeat observation queue full"); }
    public void AgentSuppressed(AgentEvent input) => Record(input.Kind.ToString(), "—", null, "dropped", "Default", input);
    public void AgentIgnored(AgentEvent input) => Record(input.Kind.ToString(), "—", null, "disabled", "Default", input);
    public AppConfig ConfigSnapshot() => AppConfig.Clone(Volatile.Read(ref _config));
    public void Apply(AppConfig config) { config.Validate(); Volatile.Write(ref _config, AppConfig.Clone(config)); SetEnabled(config.Enabled); }
    public void SetEnabled(bool enabled) { Interlocked.Exchange(ref _enabledSince, Stopwatch.GetTimestamp()); Volatile.Write(ref _enabled, enabled ? 1 : 0); }
    public void CountDropped() => Interlocked.Increment(ref _dropped);
    // Called by the hook's bounded channel drop callback: no locks/logging/allocations.
    public void Dropped(MouseEvent input) { CountDropped(); _overflow.Writer.TryWrite(input); }
    public StatusSnapshot Snapshot()
    {
        lock (_gate) return new(Volatile.Read(ref _connected) == 1 ? "connected" : "disconnected", _recent.Reverse().ToArray(), _latencies.Count == 0 ? 0 : _latencies.Average(), _latencies.Count == 0 ? 0 : _latencies.Max(), _latencies.Count, Interlocked.Read(ref _dropped), _profile, _process, _paused, IsDucking, Volatile.Read(ref _pendingCount));
    }
    private void Record(string trigger, string waveform, double? latency, string result, string profile, AgentEvent? agent = null, string? repeat = null, string? reason = null)
    {
        string? mapping = agent == null ? null : agent.AppliedMapping ?? AgentMappingResolver.Resolve(Volatile.Read(ref _config).AgentMappings, agent).Origin;
        if (agent?.Kind == AgentEventKind.Raw) trigger = "raw." + agent.HookEvent;
        lock (_gate)
        {
            _recent.Enqueue(new(trigger, waveform, latency, result, profile, agent?.Source, agent?.Project, agent?.Kind.ToString(), agent?.HookEvent, agent?.ToolName, mapping, repeat, reason)); while (_recent.Count > 200) _recent.Dequeue();
            if (latency.HasValue) { _latencies.Enqueue(latency.Value); while (_latencies.Count > 100) _latencies.Dequeue(); }
        }
    }
    public Task PreviewAsync(string waveform) => PreviewAsync(new HapticAction { Waveform = waveform });
    public Task PreviewAsync(HapticAction action)
    {
        try { AppConfig.ValidateAction(action, Volatile.Read(ref _config).Default.SequenceMaxMs, Waveforms); if (!_previews.Writer.TryWrite(AppConfig.Clone(action))) throw new InvalidOperationException("Preview queue full"); }
        catch (Exception ex) { AppLog.Write("Preview rejected", ex); Record("Preview", "", null, "error", "Preview"); }
        return Task.CompletedTask;
    }
    private async Task ProbeLoop(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var health = await _http.GetAsync("health", token); health.EnsureSuccessStatusCode();
                    using var json = JsonDocument.Parse(await health.Content.ReadAsStringAsync(token));
                    if (!json.RootElement.GetProperty("ok").GetBoolean()) throw new HttpRequestException("Health ok=false");
                    using var response = await _http.GetAsync("waveforms", token); response.EnsureSuccessStatusCode();
                    var names = JsonSerializer.Deserialize<string[]>(await response.Content.ReadAsStringAsync(token)) ?? throw new JsonException("Missing waveforms");
                    lock (_gate)
                    {
                        _waveforms = names; _missing.Clear();
                        foreach (var name in Volatile.Read(ref _config).Profiles.SelectMany(p => p.Rules).Select(r => r.Action).Concat(Volatile.Read(ref _config).AgentMappings.Actions).SelectMany(a => a.Waveforms).Distinct())
                            if (!names.Contains(name)) { _missing.Add(name); AppLog.Write($"WARNING: unknown waveform '{name}'; related rules disabled"); }
                    }
                    Volatile.Write(ref _connected, 1);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception ex) { Volatile.Write(ref _connected, 0); AppLog.Write("Plugin probe failed", ex); }
                await Task.Delay(2000, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Volatile.Write(ref _connected, 0); AppLog.Write("Probe loop failed", ex); }
    }
    public static Profile SelectProfile(AppConfig config, string process) => config.Profiles.FirstOrDefault(p => p.Match?.ProcessNames.Any(n => string.Equals(n, process, StringComparison.OrdinalIgnoreCase)) == true) ?? config.Default;
    public static Rule? Resolve(AppConfig config, Profile profile, TriggerType type, ModifierKeys modifiers)
    {
        // Exact modifier sets are keys. Profile-specific rules override the same Default key, including disabled rules.
        var own = profile.Rules.FirstOrDefault(r => r.Trigger.Type == type && r.Trigger.Keys == modifiers);
        return own ?? (profile != config.Default && profile.InheritDefault ? config.Default.Rules.FirstOrDefault(r => r.Trigger.Type == type && r.Trigger.Keys == modifiers) : null);
    }
    private bool CanRun(AppConfig config, ForegroundContext context, long epoch)
    {
        var current = _foreground();
        return Enabled && Volatile.Read(ref _connected) == 1 && ReferenceEquals(config, Volatile.Read(ref _config)) && epoch == Interlocked.Read(ref _enabledSince) && current.Window == context.Window && current.ProcessName == context.ProcessName && !(config.FullscreenAutoDisable && current.Fullscreen);
    }
    private bool Available(HapticAction action) { lock (_gate) return action.Waveforms.All(n => _waveforms.Contains(n) && !_missing.Contains(n)); }
    private void CancelJobs(bool all = false) { foreach (var j in _active.Values.Where(j => all || j.Priority == HapticPriority.Low)) j.Stop.Cancel(); }
    private sealed class Job
    {
        public CancellationTokenSource Stop = new();
        public Task Task = Task.CompletedTask;
        public HapticPriority Priority;
    }
    private void Start(string key, HapticAction action, string trigger, string profile, MouseEvent input, AppConfig config, ForegroundContext context, long epoch, int maxMs, CancellationToken token, AgentEvent? agent = null, Rule? agentRule = null)
    {
        if (agent == null && IsDucking) { Record(trigger, action.Waveform ?? "sequence", null, "ducked", profile); return; }
        if (_active.Remove(key, out var old)) { old.Stop.Cancel(); _retired.Add(old); }
        var job = new Job { Stop = CancellationTokenSource.CreateLinkedTokenSource(token), Priority = agent == null ? HapticPriority.Low : HapticPriority.High };
        _active[key] = job;
        job.Task = Execute(action, trigger, profile, input, config, context, epoch, maxMs, job.Stop.Token, agent, agentRule);
    }
    private async Task<bool> Execute(HapticAction action, string trigger, string profile, MouseEvent input, AppConfig config, ForegroundContext context, long epoch, int maxMs, CancellationToken token, AgentEvent? agent = null, Rule? agentRule = null, string? repeat = null)
    {
        long duckGeneration = Interlocked.Read(ref _duckGeneration);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (action.Sequence != null) limit.CancelAfter(maxMs);
        token = limit.Token;
        try
        {
            if (agent == null && input.AgeMs > 150) { CountDropped(); Record(trigger, action.Waveform ?? "sequence", null, "dropped", profile); return false; }
            var steps = action.Sequence ?? new List<SequenceStep> { new() { Waveform = action.Waveform } };
            foreach (var step in steps)
            {
                token.ThrowIfCancellationRequested();
                if (agent == null && (IsDucking || duckGeneration != Interlocked.Read(ref _duckGeneration))) { Record(trigger, step.Waveform ?? "sequence", null, "ducked", profile); return false; }
                if (agent == null ? !CanRun(config, context, epoch) : !Enabled || Volatile.Read(ref _connected) != 1 || !ReferenceEquals(config, Volatile.Read(ref _config)) || epoch != Interlocked.Read(ref _enabledSince) || IgnoreAgent(config, agentRule!)) return false;
                if (step.DelayMs is int delay) { await Task.Delay(delay, token); continue; }
                using var response = await _http.PostAsync("haptic/" + Uri.EscapeDataString(step.Waveform!), null, token);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    lock (_gate) _missing.Add(step.Waveform!);
                    AppLog.Write($"WARNING: waveform {step.Waveform} returned 404");
                    Record(trigger, step.Waveform!, null, "error", profile, agent, repeat); return false;
                }
                response.EnsureSuccessStatusCode();
                Record(trigger, step.Waveform!, input.AgeMs, "sent", profile, agent, repeat);
            }
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { CountDropped(); Record(trigger, "sequence", null, "dropped", profile, agent, repeat); return false; }
        catch (Exception ex) { Volatile.Write(ref _connected, 0); Record(trigger, action.Waveform ?? "sequence", null, "error", profile, agent, repeat); AppLog.Write("Haptic request failed", ex); return false; }
    }
    private bool IgnoreAgent(AppConfig config, Rule rule)
    {
        if (!rule.Trigger.IgnoreWhenForeground) return false;
        try { var state = _agentForeground(); var options = config.AgentMappings.Options.SuppressWhenForeground; return state.IdleSeconds <= options.ActiveInputSeconds && options.ProcessNames.Contains(state.ProcessName, StringComparer.OrdinalIgnoreCase); }
        catch (Exception ex) { AppLog.Write("Agent foreground check failed", ex); return false; }
    }
    private void DispatchAgent(AgentEvent input, AppConfig config, ForegroundContext context, long epoch, CancellationToken token)
    {
        var mapping = AgentMappingResolver.Resolve(config.AgentMappings, input);
        input = input with { AppliedMapping = mapping.Origin };
        var rule = new Rule { Action = mapping.Action ?? new(), Enabled = mapping.Enabled, MinIntervalMs = mapping.MinIntervalMs, Trigger = new() { IgnoreWhenForeground = mapping.SuppressWhenForeground } };
        string waveform = mapping.Action?.Waveform ?? (mapping.Enabled ? "sequence" : "—");
        if (!Enabled || !rule.Enabled || !Available(rule.Action) || IgnoreAgent(config, rule)) { Record(input.Kind.ToString(), waveform, null, "disabled", "Default", input); return; }
        if (Volatile.Read(ref _connected) != 1) { Record(input.Kind.ToString(), waveform, null, "error", "Default", input); return; }
        string key = "agent/" + input.Source + "/" + mapping.EventKey;
        if (_last.TryGetValue(key, out long last) && Stopwatch.GetElapsedTime(last).TotalMilliseconds < rule.MinIntervalMs) { Record(input.Kind.ToString(), waveform, null, "throttled", "Default", input); return; }
        _last[key] = Stopwatch.GetTimestamp();
        var work = new AlertWork(input, rule, config, context, epoch);
        QueueAlert(work);
        if (config.AgentMappings.Options.Repeat.TryGetValue(mapping.EventKey, out var repeatOptions)) _repeats.Register(input, work, repeatOptions);
    }
    private void QueueAlert(AlertWork work)
    {
        var options = work.Config.AgentMappings.Options.Ducking;
        var dropped = _alerts.Enqueue(work, options, AlertQueue<AlertWork>.Duration(work.Rule.Action, options.WaveformAssumedMs));
        if (dropped?.ReminderIds != null) _pending.Retry(dropped.ReminderIds);
        if (dropped != null) { CountDropped(); Record(dropped.Input.Kind.ToString(), dropped.Rule.Action.Waveform ?? "sequence", null, "dropped", "Default", dropped.Input, dropped.Repeat); }
        SyncDucking();
    }
    private void SyncDucking()
    {
        bool duck = _alerts.Ducking;
        if (duck && !IsDucking)
        {
            Interlocked.Increment(ref _duckGeneration); _gestures.Reset(); _wheel.Reset();
            while (_previews.Reader.TryRead(out var preview)) Record("Preview", preview.Waveform ?? "sequence", null, "ducked", "Preview");
            while (_reader.TryRead(out var low)) Record(low.Kind.ToString(), "—", null, "ducked", _profile);
            while (_overflow.Reader.TryRead(out var low)) Record(low.Kind.ToString(), "—", null, "ducked", _profile);
        }
        Volatile.Write(ref _ducking, duck ? 1 : 0);
    }
    private void TickAlerts(AppConfig config, CancellationToken token)
    {
        AgentForegroundState activity;
        try
        {
            if (_repeats.HasEntries && _alertClock.NowMs >= _nextActivityAt) { _repeatActivity = _agentForeground(); _activitySampleAt = _alertClock.NowMs; _nextActivityAt = _alertClock.NowMs + 100; }
            activity = _repeatActivity with { IdleSeconds = _repeatActivity.IdleSeconds + Math.Max(0, _alertClock.NowMs - _activitySampleAt) / 1000 };
        }
        catch (Exception ex) { AppLog.Write("Repeat foreground check failed", ex); activity = new("", double.MaxValue); }
        foreach (var repeat in _repeats.Tick(Enabled, activity, config.AgentMappings.Options.SuppressWhenForeground.ProcessNames, config.AgentMappings.Options.Reminder.Enabled && (_mouseActivity.State(config.AgentMappings.Options.Reminder.IdleSec) == MouseActivityState.Idle || _pending.Count > 0)))
        {
            var work = repeat.Value;
            if (ReferenceEquals(work.Config, config) && Available(work.Rule.Action) && !IgnoreAgent(config, work.Rule) && Volatile.Read(ref _connected) == 1)
                QueueAlert(work with { Input = work.Input with { ReceivedAt = DateTimeOffset.UtcNow }, RepeatId = repeat.Id, Repeat = $"repeat {repeat.Number}/{repeat.Maximum}" });
        }
        _alerts.RemoveWaiting(w => { if (w.ReminderIds != null && _pending.Current(w.ReminderIds).Length == 0) { _pending.Retry(w.ReminderIds); return true; } return !_repeats.IsValid(w.RepeatId); });
        _alerts.Complete(_alertPlayback.IsCompleted);
        var next = _alerts.TryStart();
        if (next != null)
        {
            if (next.ReminderIds != null)
            {
                var batch = _pending.Current(next.ReminderIds);
                if (batch.Length == 0) { _alerts.AdjustDuration(0); _pending.Retry(next.ReminderIds); return; }
                next = MakeReminder(batch, config, next.ReminderIds);
                _alerts.AdjustDuration(AlertQueue<AlertWork>.Duration(next.Rule.Action, config.AgentMappings.Options.Ducking.WaveformAssumedMs));
            }
            else if (next.RepeatId == 0 && _mouseActivity.State(config.AgentMappings.Options.Reminder.IdleSec) == MouseActivityState.Idle)
            {
                _pending.Register(next.Input, next, config.AgentMappings.Options.Reminder);
                PublishReminderChanges(config);
            }
            _alertStop?.Dispose(); _alertStop = CancellationTokenSource.CreateLinkedTokenSource(token);
            long timestamp = Stopwatch.GetTimestamp() - (long)(Math.Max(0, (DateTimeOffset.UtcNow - next.Input.ReceivedAt).TotalSeconds) * Stopwatch.Frequency);
            _alertPlayback = PlayAlert(next, timestamp, _alertStop.Token);
        }
        _repeats.PruneCompleted(id => _alerts.Contains(w => w.RepeatId == id));
        SyncDucking();
    }
    private async Task PlayAlert(AlertWork work, long timestamp, CancellationToken token)
    {
        bool sent = await Execute(work.Rule.Action, work.Input.Kind.ToString(), "Default", new(MouseEventKind.LeftDown, timestamp), work.Config, work.Context, work.Epoch, work.Config.Default.SequenceMaxMs + (work.ReminderIds == null ? 0 : 360), token, work.Input, work.Rule, work.Repeat);
        if (work.ReminderIds != null) _reminderCompletions.Writer.TryWrite((work.ReminderIds, sent));
    }
    private AlertWork MakeReminder(PendingReminder<AlertWork>[] batch, AppConfig config, long[] ids)
    {
        var main = batch[0].Value;
        var action = ReminderPattern.Compose(main.Rule.Action, batch.Length, config.AgentMappings.Options.Reminder.CountTicks, Available(new() { Waveform = "subtle_collision" }));
        var rule = new Rule { Action = action, MinIntervalMs = 0 };
        return main with { Input = main.Input with { ReceivedAt = DateTimeOffset.UtcNow }, Rule = rule, RepeatId = 0, Repeat = "reminder", ReminderIds = ids };
    }
    private void PublishReminderChanges(AppConfig config)
    {
        foreach (var change in _pending.Changes())
        {
            var input = change.Entry.Input;
            Record(input.Kind.ToString(), change.Entry.Value.Rule.Action.Waveform ?? "sequence", null, change.Result, "Default", input, reason: change.Reason);
            if (change.Result is "acknowledged" or "reminded" or "cancelled") _repeats.Observe(input.Source, input.SessionId);
        }
        Volatile.Write(ref _pendingCount, _pending.Count);
        _mouseActivity.Monitor(config.AgentMappings.Options.Reminder.Enabled && _pending.Count > 0, config.AgentMappings.Options.Reminder.ActivateMovePx);
    }
    private void TickReminders(AppConfig config)
    {
        if (Interlocked.Exchange(ref _clearReminders, 0) != 0) _pending.Clear("manual");
        while (_reminderCompletions.Reader.TryRead(out var complete)) { if (complete.Sent) _pending.Complete(complete.Ids); else _pending.Retry(complete.Ids); }
        _pending.Tick(_mouseActivity.Snapshot(), config.AgentMappings.Options.Reminder);
        var batch = _pending.TakeDue();
        if (batch.Length > 0)
        {
            foreach (var item in batch) _repeats.Observe(item.Input.Source, item.Input.SessionId);
            if (Enabled && Volatile.Read(ref _connected) == 1 && Available(batch[0].Value.Rule.Action)) QueueAlert(MakeReminder(batch, config, batch.Select(e => e.Id).ToArray()));
            else _pending.Retry(batch.Select(e => e.Id).ToArray());
        }
        PublishReminderChanges(config);
    }
    private void Dispatch(TriggerEvent ev, AppConfig config, Profile profile, ForegroundContext context, long epoch, CancellationToken token)
    {
        if (IsDucking) { Record(ev.Type.ToString(), "—", null, "ducked", profile.Name); return; }
        var rule = Resolve(config, profile, ev.Type, ev.Input.Modifiers);
        string waveform = rule?.Action.Waveform ?? (rule == null ? "—" : "sequence");
        if (rule?.Enabled != true || !Enabled || config.FullscreenAutoDisable && context.Fullscreen || ev.Input.Timestamp < epoch || rule != null && !Available(rule.Action))
        { Record(ev.Type.ToString(), waveform, null, "disabled", profile.Name); return; }
        if (Volatile.Read(ref _connected) != 1) { Record(ev.Type.ToString(), waveform, null, "error", profile.Name); return; }
        string key = profile.Name + "/" + rule!.Trigger.Key;
        if (_last.TryGetValue(key, out long last) && Stopwatch.GetElapsedTime(last).TotalMilliseconds < rule.MinIntervalMs)
        { Record(ev.Type.ToString(), waveform, null, "throttled", profile.Name); return; }
        _last[key] = Stopwatch.GetTimestamp();
        Start(key, rule.Action, ev.Type.ToString(), profile.Name, ev.Input, config, context, epoch, config.Default.SequenceMaxMs, token);
    }
    public async Task RunAsync(CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        token = lifetime.Token;
        Task probe = ProbeLoop(token);
        AppConfig? previous = null; ForegroundContext? oldContext = null; long oldEpoch = 0, contextSince = 0;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(5));
            while (await timer.WaitForNextTickAsync(token))
            {
                foreach (var pair in _active.Where(p => p.Value.Task.IsCompleted).ToArray()) { pair.Value.Stop.Dispose(); _active.Remove(pair.Key); }
                foreach (var job in _retired.Where(j => j.Task.IsCompleted).ToArray()) { job.Stop.Dispose(); _retired.Remove(job); }
                var config = Volatile.Read(ref _config); var context = _foreground(); long epoch = Interlocked.Read(ref _enabledSince);
                var profile = SelectProfile(config, context.ProcessName);
                if (!ReferenceEquals(config, previous) || context != oldContext || epoch != oldEpoch)
                {
                    if (previous != null) contextSince = Stopwatch.GetTimestamp();
                    bool all = !ReferenceEquals(config, previous) || epoch != oldEpoch;
                    CancelJobs(all); _gestures.Reset(); _wheel.Reset();
                    if (all) { _last.Clear(); _alerts.Reset(); _repeats.Reset(); _pending.Clear(Enabled ? "settings" : "off"); PublishReminderChanges(config);
                        if (_alertStop != null) { _alertStop.Cancel(); _retired.Add(new Job { Stop = _alertStop, Task = _alertPlayback, Priority = HapticPriority.High }); _alertStop = null; }
                        _alertPlayback = Task.CompletedTask; SyncDucking(); } else foreach (string key in _last.Keys.Where(k => !k.StartsWith("agent/", StringComparison.Ordinal)).ToArray()) _last.Remove(key);
                    previous = config; oldContext = context; oldEpoch = epoch;
                }
                lock (_gate) { _profile = profile.Name; _process = context.ProcessName; _paused = config.FullscreenAutoDisable && context.Fullscreen; }
                while (_cancelSignals.Reader.TryRead(out var signal)) { _pending.Observe(signal); _repeats.Observe(signal.Source, signal.SessionId); }
                for (int i = 0; i < 128 && _agentEvents.Reader.TryRead(out var agent); i++)
                {
                    _repeats.Observe(agent.Input.Source, agent.Input.SessionId); _pending.Observe(agent.Input);
                    if (agent.Play && agent.Input.Kind != AgentEventKind.CancelSignal) DispatchAgent(agent.Input, config, context, epoch, token);
                }
                TickReminders(config);
                TickAlerts(config, token);
                while (_overflow.Reader.TryRead(out var lost)) { _gestures.Reset(); _wheel.Reset(); Record(lost.Kind.ToString(), "—", null, IsDucking ? "ducked" : "dropped", profile.Name); }
                for (int i = 0; i < 32 && _reader.TryRead(out var input); i++)
                {
                    if (IsDucking) { Record(input.Kind.ToString(), "—", null, "ducked", profile.Name); continue; }
                    if (input.AgeMs > 150 || input.Timestamp < Math.Max(epoch, contextSince)) { CountDropped(); _gestures.Reset(); Record(input.Kind.ToString(), "—", null, "dropped", profile.Name); continue; }
                    if (input.Kind is MouseEventKind.WheelUp or MouseEventKind.WheelDown && !_wheel.Tick(input.Timestamp, config.Default.Wheel))
                    { Record(input.Kind.ToString(), "—", null, "throttled", profile.Name); continue; }
                    foreach (var ev in _gestures.Process(input)) Dispatch(ev, config, profile, context, epoch, token);
                }
                long now = Stopwatch.GetTimestamp();
                if (_gestures.Tick(now, config.Default.LongPressMs) is TriggerEvent longPress) Dispatch(longPress, config, profile, context, epoch, token);
                if (_wheel.Stopped(now, config.Default.Wheel) && config.Default.Wheel.EndWaveform is string end)
                {
                    var action = new HapticAction { Waveform = end };
                    if (Available(action) && CanRun(config, context, epoch)) Start("wheel-end", action, "WheelStop", profile.Name, new(MouseEventKind.WheelDown, now), config, context, epoch, config.Default.SequenceMaxMs, token);
                }
                if (_previews.Reader.TryRead(out var preview) && CanRun(config, context, epoch)) Start("preview", preview, "Preview", "Preview", new(MouseEventKind.LeftDown, now), config, context, epoch, config.Default.SequenceMaxMs, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { AppLog.Write("Dispatcher failed", ex); }
        finally
        {
            lifetime.Cancel();
            _alertStop?.Cancel(); _repeats.Reset(); _pending.Clear("off"); _mouseActivity.Monitor(false, 15); Volatile.Write(ref _pendingCount, 0); _alerts.Reset(); Volatile.Write(ref _ducking, 0);
            await _alertPlayback; _alertStop?.Dispose();
            CancelJobs(true);
            foreach (var j in _retired) j.Stop.Cancel();
            await Task.WhenAll(_active.Values.Concat(_retired).Select(j => j.Task));
            foreach (var j in _active.Values.Concat(_retired)) j.Stop.Dispose();
            await probe;
        }
    }
}
