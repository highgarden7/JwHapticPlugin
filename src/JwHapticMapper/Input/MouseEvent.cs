using System.Diagnostics;

namespace JwHapticMapper.Input;

public enum MouseEventKind { LeftDown, LeftUp, RightDown, RightUp, MiddleDown, WheelUp, WheelDown, X1Down, X2Down }
public readonly record struct MouseEvent(MouseEventKind Kind, long Timestamp)
{
    public double AgeMs => Stopwatch.GetElapsedTime(Timestamp).TotalMilliseconds;
}
