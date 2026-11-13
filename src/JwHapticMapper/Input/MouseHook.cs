using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using JwHapticMapper.Config;

namespace JwHapticMapper.Input;

public sealed class MouseHook : IDisposable
{
    private readonly ChannelWriter<MouseEvent> _writer;
    private readonly HookProc _callback;
    private readonly MouseActivityTracker? _activity;
    private readonly Thread _thread;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private uint _threadId;
    private nint _hook;
    private int _wheel;
    private int _buttons;
    private MouseData _current;
    private ModifierKeys _modifiers;
    private int _callbackErrors;
    public MouseHook(ChannelWriter<MouseEvent> writer, MouseActivityTracker? activity = null)
    {
        _writer = writer; _activity = activity;
        _callback = Callback;
        _thread = new Thread(Run) { IsBackground = true, Name = "JwHaptic mouse hook" };
    }
    public Task StartAsync() { _thread.Start(); return _ready.Task; }
    private void Run()
    {
        try
        {
            _threadId = GetCurrentThreadId();
            if (GetCursorPos(out var point)) _activity?.Observe(point.X, point.Y, true);
            PeekMessage(out _, 0, 0, 0, 0); // Create queue before publishing readiness.
            _hook = SetWindowsHookEx(14, _callback, GetModuleHandle(null), 0);
            if (_hook == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            _ready.TrySetResult();
            int result;
            while ((result = GetMessage(out var message, 0, 0, 0)) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
            if (result == -1) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch (Exception ex) { AppLog.Write("Mouse hook thread failed", ex); _ready.TrySetException(ex); }
        finally
        {
            if (_hook != 0 && !UnhookWindowsHookEx(_hook)) AppLog.Write("Unhook failed", new Win32Exception(Marshal.GetLastWin32Error()));
            _hook = 0;
            _writer.TryComplete();
        }
    }
    private nint Callback(int code, nuint message, nint data)
    {
        try
        {
            if (code >= 0)
            {
                var input = Marshal.PtrToStructure<MouseData>(data);
                if ((input.Flags & 1) == 0)
                {
                    long timestamp = Stopwatch.GetTimestamp();
                    if (message is >= 0x0200 and <= 0x020E) _activity?.Observe(input.Point.X, input.Point.Y, message == 0x0200, timestamp * 1000.0 / Stopwatch.Frequency);
                    // Ordinary movement updates only activity; existing gesture queue is unchanged.
                    if (message == 0x0200 && _buttons == 0) return CallNextHookEx(0, code, message, data);
                    _current = input;
                    _modifiers = (GetAsyncKeyState(0x11) < 0 ? ModifierKeys.Ctrl : 0) | (GetAsyncKeyState(0x10) < 0 ? ModifierKeys.Shift : 0) | (GetAsyncKeyState(0x12) < 0 ? ModifierKeys.Alt : 0);
                    switch (message)
                    {
                        case 0x0201: _buttons |= 1; break; case 0x0202: _buttons &= ~1; break;
                        case 0x0204: _buttons |= 2; break; case 0x0205: _buttons &= ~2; break;
                        case 0x0207: _buttons |= 4; break; case 0x0208: _buttons &= ~4; break;
                        case 0x020B: _buttons |= (input.MouseDataValue >> 16) == 1 ? 8 : 16; break;
                        case 0x020C: _buttons &= ~((input.MouseDataValue >> 16) == 1 ? 8 : 16); break;
                    }
                    if (message == 0x020A)
                    {
                        _wheel += unchecked((short)(input.MouseDataValue >> 16));
                        while (_wheel >= 120) { Emit(MouseEventKind.WheelUp, timestamp); _wheel -= 120; }
                        while (_wheel <= -120) { Emit(MouseEventKind.WheelDown, timestamp); _wheel += 120; }
                    }
                    else
                    {
                        MouseEventKind? kind = message switch
                        {
                            0x0201 => MouseEventKind.LeftDown, 0x0202 => MouseEventKind.LeftUp,
                            0x0204 => MouseEventKind.RightDown, 0x0205 => MouseEventKind.RightUp,
                            0x0207 => MouseEventKind.MiddleDown,
                            0x0200 => MouseEventKind.Move, 0x0208 => MouseEventKind.MiddleUp,
                            0x020C when (input.MouseDataValue >> 16) == 1 => MouseEventKind.X1Up,
                            0x020C when (input.MouseDataValue >> 16) == 2 => MouseEventKind.X2Up,
                            0x020B when (input.MouseDataValue >> 16) == 1 => MouseEventKind.X1Down,
                            0x020B when (input.MouseDataValue >> 16) == 2 => MouseEventKind.X2Down,
                            _ => null
                        };
                        if (kind.HasValue) Emit(kind.Value, timestamp);
                    }
                }
            }
        }
        catch { Interlocked.Increment(ref _callbackErrors); }
        return CallNextHookEx(0, code, message, data);
    }
    private void Emit(MouseEventKind kind, long timestamp) => _writer.TryWrite(new(kind, timestamp, _current.Point.X, _current.Point.Y, _modifiers));
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    public int TakeCallbackErrors() => Interlocked.Exchange(ref _callbackErrors, 0);
    public void Dispose()
    {
        if (_thread.IsAlive)
        {
            if (!PostThreadMessage(_threadId, 0x0012, 0, 0)) AppLog.Write("Hook quit message failed", new Win32Exception(Marshal.GetLastWin32Error()));
            _thread.Join();
        }
        GC.KeepAlive(_callback);
    }
    private delegate nint HookProc(int code, nuint message, nint data);
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseData { public Point Point; public uint MouseDataValue, Flags, Time; public nuint ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct Message { public nint Window; public uint Id; public nuint WParam; public nint LParam; public uint Time; public Point Point; public uint Private; }
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, HookProc callback, nint module, uint threadId);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nuint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)] private static extern int GetMessage(out Message message, nint window, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Message message, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref Message message);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostThreadMessage(uint threadId, uint message, nuint wParam, nint lParam);
}
