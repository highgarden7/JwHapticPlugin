using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using JwHapticMapper.Config;
using JwHapticMapper.Agents;
namespace JwHapticMapper.Haptics;

public enum HapticPriority { Low, High }
public interface IAlertClock { double NowMs { get; } }
public sealed class AlertClock : IAlertClock { public double NowMs => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency; }

// Single dispatcher-thread owner. HTTP completion and estimated physical playback must both finish.
public sealed class AlertQueue<T> where T : class
{
    private readonly IAlertClock _clock;
    private readonly Queue<(T Request, AgentDuckingOptions Options, int Duration)> _waiting = new();
    private (T Request, AgentDuckingOptions Options, int Duration)? _current;
    private bool _started, _tailDucking;
    private double _readyAt, _endsAt, _releaseAt;
    public AlertQueue(IAlertClock clock) => _clock = clock;
    public bool Ducking => _current?.Options.Enabled == true || _tailDucking && _clock.NowMs < _releaseAt;
    public bool HasCurrent => _current != null;
    public int Pending => _waiting.Count;
    public bool Contains(Predicate<T> match) => _current != null && match(_current.Value.Request) || _waiting.Any(i => match(i.Request));
    public T? Enqueue(T request, AgentDuckingOptions options, int duration)
    {
        var item = (request, AppConfig.Clone(options), duration);
        if (_current == null) Begin(item);
        else { T? dropped = _waiting.Count == 3 ? _waiting.Dequeue().Request : null; _waiting.Enqueue(item); return dropped; }
        return null;
    }
    private void Begin((T Request, AgentDuckingOptions Options, int Duration) item)
    { _current = item; _started = false; _tailDucking = false; _readyAt = _clock.NowMs + (item.Options.Enabled ? item.Options.PreGapMs : 0); }
    public T? TryStart()
    {
        if (_current == null || _started || _clock.NowMs < _readyAt) return null;
        _started = true; _endsAt = _clock.NowMs + _current.Value.Duration; return _current.Value.Request;
    }
    public void Complete(bool taskCompleted)
    {
        if (_current == null || !_started || !taskCompleted || _clock.NowMs < _endsAt) return;
        var options = _current.Value.Options; _current = null;
        if (_waiting.Count > 0) Begin(_waiting.Dequeue());
        else { _tailDucking = options.Enabled; _releaseAt = _clock.NowMs + options.TailMs; }
    }
    public void RemoveWaiting(Predicate<T> remove)
    {
        var kept = _waiting.Where(i => !remove(i.Request)).ToArray(); _waiting.Clear(); foreach (var item in kept) _waiting.Enqueue(item);
        if (_current != null && !_started && remove(_current.Value.Request))
        {
            var options = _current.Value.Options; _current = null;
            if (_waiting.Count > 0) Begin(_waiting.Dequeue()); else { _tailDucking = options.Enabled; _releaseAt = _clock.NowMs + options.TailMs; }
        }
    }
    public void AdjustDuration(int duration) { if (_started) _endsAt = _clock.NowMs + duration; }
    public void Reset() { _waiting.Clear(); _current = null; _started = _tailDucking = false; }
    public static int Duration(HapticAction action, int assumedMs) => action.Sequence == null ? assumedMs : action.Sequence.Sum(s => s.DelayMs ?? assumedMs);
}

public sealed record AlertRepeat<T>(long Id, T Value, int Number, int Maximum) where T : class;
public sealed class AlertRepeater<T> where T : class
{
    private sealed class Entry
    {
        public long Id; public string Source = "", Session = ""; public T Value = null!;
        public int Count, Max, Interval; public double Next, ForegroundSince = double.NaN;
    }
    private readonly IAlertClock _clock;
    private readonly List<Entry> _entries = new();
    private long _id;
    public AlertRepeater(IAlertClock clock) => _clock = clock;
    public void Observe(string source, string session) => _entries.RemoveAll(e => e.Source == source && e.Session == session);
    public void Register(AgentEvent input, T value, AgentRepeatOptions options)
    {
        if (!options.Enabled || input.SessionId.Length == 0) return;
        Observe(input.Source, input.SessionId);
        if (_entries.Count >= 128) _entries.RemoveAt(0);
        _entries.Add(new() { Id = ++_id, Source = input.Source, Session = input.SessionId, Value = value, Max = options.MaxRepeats, Interval = options.IntervalSec * 1000, Next = _clock.NowMs + options.IntervalSec * 1000 });
    }
    public bool IsValid(long id) => id == 0 || _entries.Any(e => e.Id == id);
    public bool HasEntries => _entries.Count != 0;
    public void Reset() => _entries.Clear();
    public void PruneCompleted(Func<long, bool> outstanding) => _entries.RemoveAll(e => e.Count >= e.Max && !outstanding(e.Id));
    public AlertRepeat<T>[] Tick(bool enabled, AgentForegroundState state, IReadOnlyCollection<string> targets, bool defer = false)
    {
        if (!enabled) { Reset(); return Array.Empty<AlertRepeat<T>>(); }
        var ready = new List<AlertRepeat<T>>();
        foreach (var e in _entries.ToArray())
        {
            if (targets.Contains(state.ProcessName, StringComparer.OrdinalIgnoreCase))
            {
                if (double.IsNaN(e.ForegroundSince)) e.ForegroundSince = _clock.NowMs;
                // GetLastInputInfo is sampled as an idle age; only an input AFTER entering the target cancels.
                if (_clock.NowMs - state.IdleSeconds * 1000 > e.ForegroundSince) { _entries.Remove(e); continue; }
            }
            else e.ForegroundSince = double.NaN;
            if (!defer && e.Count < e.Max && _clock.NowMs >= e.Next)
            {
                e.Count++; e.Next = _clock.NowMs + e.Interval; ready.Add(new(e.Id, e.Value, e.Count, e.Max));
            }
        }
        return ready.ToArray();
    }
}
