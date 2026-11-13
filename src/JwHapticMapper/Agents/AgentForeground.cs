using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
namespace JwHapticMapper.Agents;

public sealed record AgentForegroundState(string ProcessName, double IdleSeconds);
public static class AgentForeground
{
    public static AgentForegroundState Current()
    {
        nint window = GetForegroundWindow(); GetWindowThreadProcessId(window, out uint pid);
        using var process = Process.GetProcessById((int)pid);
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref info)) return new(process.ProcessName + ".exe", double.MaxValue);
        uint elapsed = unchecked((uint)Environment.TickCount - info.Time);
        return new(process.ProcessName + ".exe", elapsed / 1000.0);
    }
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
}
