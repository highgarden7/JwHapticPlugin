using System;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
namespace JwHapticMapper.UI;

// Presentation only: equal columns, including incomplete final rows, and natural content height.
public sealed class AdaptiveGrid : Panel
{
    public static readonly DependencyProperty ReferenceWidthProperty = DependencyProperty.Register(nameof(ReferenceWidth), typeof(double), typeof(AdaptiveGrid), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty WideColumnsProperty = DependencyProperty.Register(nameof(WideColumns), typeof(int), typeof(AdaptiveGrid), new FrameworkPropertyMetadata(4, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(nameof(Gap), typeof(double), typeof(AdaptiveGrid), new FrameworkPropertyMetadata(16d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty MidColumnsProperty = DependencyProperty.Register(nameof(MidColumns), typeof(int), typeof(AdaptiveGrid), new FrameworkPropertyMetadata(2, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public double ReferenceWidth { get => (double)GetValue(ReferenceWidthProperty); set => SetValue(ReferenceWidthProperty, value); }
    public int WideColumns { get => (int)GetValue(WideColumnsProperty); set => SetValue(WideColumnsProperty, value); }
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }
    public int MidColumns { get => (int)GetValue(MidColumnsProperty); set => SetValue(MidColumnsProperty, value); }
    public int Columns { get; private set; } = 1;
    private double _rowHeight;
    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 1200 : available.Width;
        // Frame navigation is a binding ancestor boundary; Window.GetWindow crosses it reliably.
        double reference = ReferenceWidth > 0 ? ReferenceWidth : Window.GetWindow(this)?.ActualWidth ?? width;
        Columns = reference >= 1100 ? Math.Max(1, WideColumns) : reference >= 760 ? Math.Max(1, MidColumns) : 1;
        double cell = Math.Max(0, (width - Gap * (Columns - 1)) / Columns);
        _rowHeight = 0;
        foreach (UIElement child in InternalChildren) { child.Measure(new Size(cell, double.PositiveInfinity)); _rowHeight = Math.Max(_rowHeight, child.DesiredSize.Height); }
        int rows = (InternalChildren.Count + Columns - 1) / Columns;
        return new Size(width, rows == 0 ? 0 : rows * _rowHeight + (rows - 1) * Gap);
    }
    protected override Size ArrangeOverride(Size final)
    {
        double cell = Math.Max(0, (final.Width - Gap * (Columns - 1)) / Columns);
        for (int i = 0; i < InternalChildren.Count; i++) InternalChildren[i].Arrange(new Rect((i % Columns) * (cell + Gap), (i / Columns) * (_rowHeight + Gap), cell, _rowHeight));
        return final;
    }
}
public sealed class GroupCornersConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type type, object parameter, CultureInfo culture)
    {
        int index = values[0] is int i ? i : 0, count = values[1] is int n ? n : 1;
        return new CornerRadius(index == 0 ? 12 : 0, index == 0 ? 12 : 0, index == count - 1 ? 12 : 0, index == count - 1 ? 12 : 0);
    }
    public object[] ConvertBack(object value, Type[] types, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
public static class VersionInfo
{
    public static string Label => "v" + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0");
}
