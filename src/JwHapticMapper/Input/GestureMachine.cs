using System;
using System.Collections.Generic;
using System.Diagnostics;
using JwHapticMapper.Config;
namespace JwHapticMapper.Input;

public readonly record struct TriggerEvent(TriggerType Type, MouseEvent Input);
public sealed class GestureMachine
{
    private readonly int _doubleMs, _doubleX, _doubleY, _dragX, _dragY;
    private MouseEvent? _down, _click;
    private MouseEvent? _dragDown;
    private MouseEventKind _dragRelease;
    private bool _dragging, _moved, _longFired, _released;
    public GestureMachine(int doubleMs, int doubleX, int doubleY, int dragX, int dragY)
    { _doubleMs = doubleMs; _doubleX = Math.Max(1, doubleX / 2); _doubleY = Math.Max(1, doubleY / 2); _dragX = Math.Max(1, dragX); _dragY = Math.Max(1, dragY); }
    public void Reset() { _down = _click = _dragDown = null; _dragging = _moved = _longFired = _released = false; }
    public IEnumerable<TriggerEvent> Process(MouseEvent input)
    {
        if (Enum.TryParse<TriggerType>(input.Kind.ToString(), out var raw)) yield return new(raw, input);
        if (_dragDown == null && input.Kind is MouseEventKind.LeftDown or MouseEventKind.RightDown or MouseEventKind.MiddleDown or MouseEventKind.X1Down or MouseEventKind.X2Down)
        {
            _dragDown = input;
            _dragRelease = input.Kind switch { MouseEventKind.LeftDown => MouseEventKind.LeftUp, MouseEventKind.RightDown => MouseEventKind.RightUp, MouseEventKind.MiddleDown => MouseEventKind.MiddleUp, MouseEventKind.X1Down => MouseEventKind.X1Up, _ => MouseEventKind.X2Up };
            _dragging = false;
        }
        if (input.Kind == MouseEventKind.LeftDown)
        {
            bool doubleClick = _released && _click is MouseEvent click && Elapsed(click.Timestamp, input.Timestamp) <= _doubleMs && Math.Abs((long)input.X - click.X) <= _doubleX && Math.Abs((long)input.Y - click.Y) <= _doubleY;
            _down = input; _moved = _longFired = _released = false;
            if (doubleClick) { _click = null; yield return new(TriggerType.DoubleClick, input); }
            else _click = input;
        }
        else if (input.Kind == MouseEventKind.Move)
        {
            if (_down is MouseEvent left && (input.X != left.X || input.Y != left.Y)) _moved = true;
            if (_dragDown is MouseEvent down && !_dragging && (Math.Abs((long)input.X - down.X) >= _dragX || Math.Abs((long)input.Y - down.Y) >= _dragY))
            { _dragging = true; _click = null; yield return new(TriggerType.DragStart, input); }
        }
        else if (input.Kind == MouseEventKind.LeftUp)
        {
            _released = _down != null && !_dragging; _down = null;
        }
        if (_dragDown != null && input.Kind == _dragRelease)
        { if (_dragging) yield return new(TriggerType.DragEnd, input); _dragDown = null; _dragging = false; }
    }
    public TriggerEvent? Tick(long now, int longPressMs)
    {
        if (_down is MouseEvent down && !_moved && !_longFired && Elapsed(down.Timestamp, now) >= longPressMs)
        { _longFired = true; _click = null; return new(TriggerType.LongPress, down with { Timestamp = now }); }
        return null;
    }
    private static double Elapsed(long start, long end) => (end - start) * 1000.0 / Stopwatch.Frequency;
}

public sealed class WheelMachine
{
    private readonly Queue<long> _ticks = new();
    private long _last;
    private bool _fast;
    public void Reset() { _ticks.Clear(); _last = 0; _fast = false; }
    public bool Tick(long now, WheelSettings settings)
    {
        while (_ticks.TryPeek(out var tick) && (now - tick) * 1000.0 / Stopwatch.Frequency > settings.WindowMs) _ticks.Dequeue();
        if (_last != 0 && (now - _last) * 1000.0 / Stopwatch.Frequency >= settings.StopMs) Reset();
        _last = now; _ticks.Enqueue(now); _fast |= _ticks.Count > settings.SlowTicks;
        return !_fast;
    }
    public bool Stopped(long now, WheelSettings settings)
    {
        if (_last == 0 || (now - _last) * 1000.0 / Stopwatch.Frequency < settings.StopMs) return false;
        bool play = _fast; Reset(); return play;
    }
}
