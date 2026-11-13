using System;
using System.Collections.Generic;
using System.Linq;
using JwHapticMapper.Config;
using JwHapticMapper.Agents;
using JwHapticMapper.Input;
namespace JwHapticMapper.Haptics;

public sealed record PendingReminder<T>(long Id, AgentEvent Input, T Value, string Key, double Created, double ReactionUntil, double Expires) where T : class;
public sealed record ReminderChange<T>(PendingReminder<T> Entry, string Result, string Reason) where T : class;
public static class ReminderPattern
{
    public static HapticAction Compose(HapticAction main, int count, bool ticks, bool tickAvailable)
    {
        var action = AppConfig.Clone(main);
        if (!ticks || !tickAvailable || count <= 1) return action;
        var steps = action.Sequence ?? new List<SequenceStep> { new() { Waveform = action.Waveform } };
        for (int i = 0; i < Math.Min(3, count - 1); i++) { steps.Add(new() { DelayMs = 120 }); steps.Add(new() { Waveform = "subtle_collision" }); }
        return new() { Sequence = steps };
    }
}
// Dispatcher-thread state machine; no OS APIs. Every cancellation is also checked while a reminder waits in the High queue.
public sealed class PendingReminderQueue<T> where T : class
{
    private readonly IAlertClock _clock;
    private readonly List<PendingReminder<T>> _items = new();
    private readonly List<ReminderChange<T>> _changes = new();
    private readonly Dictionary<string, AgentEvent> _signals = new();
    private long _id, _lastActivation;
    private double? _due;
    private double _dueActivation;
    private bool _queued;
    private long[]? _queuedIds;
    public PendingReminderQueue(IAlertClock clock) => _clock = clock;
    public int Count => _items.Count;
    public void Register(AgentEvent input, T value, AgentReminderOptions options)
    {
        string key = AgentMappingResolver.Key(input);
        if (!options.Enabled || !options.Events.TryGetValue(key, out bool enabled) || !enabled) return;
        if (input.SessionId.Length > 0 && _signals.TryGetValue(input.Source + ":" + input.SessionId, out var signal) && (signal.Kind == AgentEventKind.CancelSignal ? signal.ReceivedAt >= input.ReceivedAt : signal.ReceivedAt > input.ReceivedAt) && key is "approval" or "question") return;
        if (_items.Count >= 128) Remove(_items[0], "expired", "capacity");
        var item = new PendingReminder<T>(++_id, input, value, key, _clock.NowMs, _clock.NowMs + options.ReactionWindowMs, _clock.NowMs + (key is "approval" or "question" ? options.MaxPendingMin : options.StopExpireMin) * 60000.0);
        _items.Add(item); _changes.Add(new(item, "pending", "idle"));
    }
    public void Observe(AgentEvent input)
    {
        if (input.SessionId.Length == 0) return;
        bool handled = input.Kind == AgentEventKind.CancelSignal;
        bool superseded = input.HookEvent == "Stop" || input.Kind is AgentEventKind.AgentDone or AgentEventKind.AgentApproval or AgentEventKind.AgentQuestion;
        if (!handled && !superseded) return;
        string identity = input.Source + ":" + input.SessionId;
        if (!_signals.TryGetValue(identity, out var previous) || previous.ReceivedAt <= input.ReceivedAt)
        {
            if (_signals.Count >= 4096 && !_signals.ContainsKey(identity)) _signals.Remove(_signals.Keys.First());
            _signals[identity] = input;
        }
        foreach (var item in _items.Where(e => e.Input.Source == input.Source && e.Input.SessionId == input.SessionId && e.Key is "approval" or "question").ToArray()) Remove(item, "cancelled", handled ? "handled" : "superseded");
    }
    public void Clear(string reason) { foreach (var item in _items.ToArray()) Remove(item, "cancelled", reason); _due = null; _queued = false; _queuedIds = null; }
    private void Remove(PendingReminder<T> item, string result, string reason) { if (_items.Remove(item)) _changes.Add(new(item, result, reason)); if (_items.Count == 0) { _queued = false; _queuedIds = null; _due = null; } }
    public void Tick(MouseActivitySnapshot mouse, AgentReminderOptions options)
    {
        foreach (var item in _items.Where(e => _clock.NowMs >= e.Expires).ToArray()) Remove(item, "expired", "timeout");
        if (mouse.Activation == _lastActivation) return;
        _lastActivation = mouse.Activation;
        foreach (var item in _items.Where(e => e.ReactionUntil > e.Created && mouse.ActivatedAtMs >= e.Created && mouse.ActivatedAtMs <= e.ReactionUntil).ToArray()) Remove(item, "acknowledged", "reaction");
        if (_items.Any(e => mouse.ActivatedAtMs >= e.Created) && !_due.HasValue) { _due = mouse.ActivatedAtMs + options.ActivateDelayMs; _dueActivation = mouse.ActivatedAtMs; }
    }
    public PendingReminder<T>[] TakeDue()
    {
        if (_queued || !_due.HasValue || _clock.NowMs < _due) return Array.Empty<PendingReminder<T>>();
        var batch = Current().Where(e => e.Created <= _dueActivation).ToArray();
        _due = null; _queued = batch.Length > 0; _queuedIds = _queued ? batch.Select(e => e.Id).ToArray() : null; return batch;
    }
    public PendingReminder<T>[] Current(long[]? ids = null) => _items.Where(e => ids == null || ids.Contains(e.Id)).OrderBy(e => e.Key switch { "approval" => 0, "question" => 1, "idle" => 2, "stop" => 3, _ => 4 }).ThenByDescending(e => e.Created).ToArray();
    public void Complete(long[] ids) { foreach (var item in Current(ids)) Remove(item, "reminded", "mouse activation"); Retry(ids); }
    public void Retry(long[]? ids = null) { if (ids == null || _queuedIds?.SequenceEqual(ids) == true) { _queued = false; _queuedIds = null; } }
    public ReminderChange<T>[] Changes() { var result = _changes.ToArray(); _changes.Clear(); return result; }
}
