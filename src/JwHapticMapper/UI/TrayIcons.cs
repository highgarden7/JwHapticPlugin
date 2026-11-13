using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
namespace JwHapticMapper.UI;

public sealed class TrayIcons : IDisposable
{
    public Icon Connected { get; } = Create("ConnectedBrush", false);
    public Icon Disconnected { get; } = Create("ErrorBrush", false);
    public Icon Disabled { get; } = Create("SecondaryBrush", true);
    public Icon ConnectedPending { get; } = Create("ConnectedBrush", false, true);
    public Icon DisconnectedPending { get; } = Create("ErrorBrush", false, true);
    private static Icon Create(string key, bool disabled, bool pending = false)
    {
        var color = ((SolidColorBrush)Application.Current.FindResource(key)).Color;
        using var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap); graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(color.A, color.R, color.G, color.B), 3);
        graphics.DrawEllipse(pen, 3, 3, 26, 26);
        if (disabled) graphics.DrawLine(pen, 9, 23, 23, 9);
        else graphics.DrawLines(pen, new[] { new PointF(7, 17), new PointF(11, 17), new PointF(14, 10), new PointF(18, 23), new PointF(21, 17), new PointF(25, 17) });
        if (pending) { var warning = ((SolidColorBrush)Application.Current.FindResource("WarningBrush")).Color; using var badge = new SolidBrush(System.Drawing.Color.FromArgb(warning.A, warning.R, warning.G, warning.B)); graphics.FillEllipse(badge, 22, 0, 10, 10); }
        nint handle = bitmap.GetHicon();
        try { using var borrowed = Icon.FromHandle(handle); return (Icon)borrowed.Clone(); }
        finally { DestroyIcon(handle); }
    }
    public void Dispose() { Connected.Dispose(); Disconnected.Dispose(); Disabled.Dispose(); ConnectedPending.Dispose(); DisconnectedPending.Dispose(); }
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
}
