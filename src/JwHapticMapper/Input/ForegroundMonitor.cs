using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using JwHapticMapper.Config;
namespace JwHapticMapper.Input;

public sealed record ForegroundContext(string ProcessName, bool Fullscreen, nint Window = 0);
public sealed class ForegroundMonitor : IDisposable
{
    private readonly WinEventProc _callback;
    private readonly nint _hook;
    private int _dirty = 1;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private ForegroundContext _current = new("", false);
    public ForegroundContext Current => Volatile.Read(ref _current);
    // Construct/dispose on the WPF message-loop thread; callback performs no inspection.
    public ForegroundMonitor()
    {
        _callback = (_, _, _, _, _, _, _) => Interlocked.Exchange(ref _dirty, 1);
        _hook = SetWinEventHook(3, 3, 0, _callback, 0, 0, 0);
        if (_hook == 0) AppLog.Write("SetWinEventHook failed; foreground polling remains active");
        _worker = Task.Run(async () =>
        {
            try
            {
                int ticks = 0;
                while (!_stop.IsCancellationRequested)
                {
                    if (Interlocked.Exchange(ref _dirty, 0) != 0 || ++ticks >= 3)
                    {
                        ticks = 0;
                        try { var context = Inspect(); if (context != null) Volatile.Write(ref _current, context); }
                        catch (Exception ex) { AppLog.Write("Foreground inspection failed", ex); Volatile.Write(ref _current, new("", false)); }
                    }
                    await Task.Delay(50, _stop.Token);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (Exception ex) { AppLog.Write("Foreground worker failed", ex); }
        });
    }
    private static ForegroundContext? Inspect()
    {
        nint window = GetForegroundWindow();
        if (window == 0) return new("", false);
        GetWindowThreadProcessId(window, out uint pid);
        if (pid == Environment.ProcessId) return null; // Keep the last external app/profile while the mapper is foreground.
        using var process = Process.GetProcessById((int)pid);
        string name = process.ProcessName + ".exe";
        bool full = false;
        if (window != GetShellWindow() && window != GetDesktopWindow() && !IsIconic(window))
        {
            Rect rect;
            bool valid = DwmGetWindowAttribute(window, 9, out rect, Marshal.SizeOf<Rect>()) == 0 || GetWindowRect(window, out rect);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (valid && GetMonitorInfo(MonitorFromWindow(window, 2), ref info))
                full = rect.Left <= info.Monitor.Left && rect.Top <= info.Monitor.Top && rect.Right >= info.Monitor.Right && rect.Bottom >= info.Monitor.Bottom;
        }
        return new(name, full, window);
    }
    public static GestureMachine CreateGestures() => new((int)GetDoubleClickTime(), GetSystemMetrics(36), GetSystemMetrics(37), GetSystemMetrics(68), GetSystemMetrics(69));
    public void Dispose() { if (_hook != 0) UnhookWinEvent(_hook); _stop.Cancel(); _worker.GetAwaiter().GetResult(); _stop.Dispose(); GC.KeepAlive(_callback); }
    private delegate void WinEventProc(nint hook, uint ev, nint window, int obj, int child, uint thread, uint time);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern nint GetDesktopWindow();
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out Rect value, int size);
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
