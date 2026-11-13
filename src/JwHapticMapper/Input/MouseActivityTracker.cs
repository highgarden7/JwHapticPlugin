using System;
using System.Threading;
using JwHapticMapper.Haptics;
namespace JwHapticMapper.Input;

public enum MouseActivityState { Active, Idle }
public readonly record struct MouseActivitySnapshot(double LastInputMs, long Activation, double ActivatedAtMs);
// One hook-thread writer. Dispatcher reads atomically; no queue, locks, logging or allocation on input.
public sealed class MouseActivityTracker
{
    private readonly IAlertClock _clock;
    private double _lastInput, _activatedAt;
    private long _activation;
    private int _tracking, _threshold = 15, _generation, _seenGeneration, _sampleVersion;
    private bool _point;
    private int _lastX, _lastY;
    private double _dx, _dy;
    public MouseActivityTracker(IAlertClock? clock = null) { _clock = clock ?? new AlertClock(); _lastInput = _clock.NowMs; }
    public MouseActivitySnapshot Snapshot()
    {
        while (true)
        {
            int before = Volatile.Read(ref _sampleVersion); if ((before & 1) != 0) continue;
            var sample = new MouseActivitySnapshot(Volatile.Read(ref _lastInput), Interlocked.Read(ref _activation), Volatile.Read(ref _activatedAt));
            if (before == Volatile.Read(ref _sampleVersion)) return sample;
        }
    }
    public MouseActivityState State(int idleSec) => _clock.NowMs - Volatile.Read(ref _lastInput) >= idleSec * 1000.0 ? MouseActivityState.Idle : MouseActivityState.Active;
    public double IdleSeconds => Math.Max(0, _clock.NowMs - Volatile.Read(ref _lastInput)) / 1000;
    public void Monitor(bool enabled, int threshold)
    {
        Volatile.Write(ref _threshold, threshold);
        int value = enabled ? 1 : 0;
        if (Interlocked.Exchange(ref _tracking, value) != value) Interlocked.Increment(ref _generation);
    }
    public void Observe(int x, int y, bool move, double? atMs = null)
    {
        double now = atMs ?? _clock.NowMs;
        Volatile.Write(ref _lastInput, now);
        if (Volatile.Read(ref _tracking) != 0)
        {
            int generation = Volatile.Read(ref _generation);
            if (_seenGeneration != generation) { _dx = _dy = 0; _seenGeneration = generation; }
            if (move && _point) { _dx += (double)x - _lastX; _dy += (double)y - _lastY; }
            int threshold = Volatile.Read(ref _threshold);
            // Net displacement ignores desk jitter that returns to the same spot; slow consecutive moves still accumulate.
            if (!move || _dx * _dx + _dy * _dy >= (double)threshold * threshold)
            {
                _dx = _dy = 0; Interlocked.Increment(ref _sampleVersion);
                Volatile.Write(ref _activatedAt, now); Interlocked.Increment(ref _activation); Interlocked.Increment(ref _sampleVersion);
            }
        }
        _lastX = x; _lastY = y; _point = true;
    }
}
