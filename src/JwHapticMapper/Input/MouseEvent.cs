using System.Diagnostics;
using System;

namespace JwHapticMapper.Input;

public enum MouseEventKind { LeftDown, LeftUp, RightDown, RightUp, MiddleDown, WheelUp, WheelDown, X1Down, X2Down, Move, MiddleUp, X1Up, X2Up }
[Flags] public enum ModifierKeys { None = 0, Ctrl = 1, Shift = 2, Alt = 4 }
public readonly record struct MouseEvent(MouseEventKind Kind, long Timestamp, int X = 0, int Y = 0, ModifierKeys Modifiers = ModifierKeys.None)
{
    public double AgeMs => Stopwatch.GetElapsedTime(Timestamp).TotalMilliseconds;
}
