using System;
using System.Windows;
using JwHapticMapper.Haptics;

namespace JwHapticMapper.UI;

public partial class StatusWindow : Window
{
    private readonly HapticDispatcher _dispatcher;
    private readonly Action<bool> _setEnabled;
    public StatusWindow(HapticDispatcher dispatcher, Action<bool> setEnabled)
    {
        InitializeComponent(); _dispatcher = dispatcher; _setEnabled = setEnabled;
        Closing += (_, e) => { e.Cancel = true; Hide(); };
        Refresh();
    }
    private void Toggle_Click(object sender, RoutedEventArgs e) => _setEnabled(EnabledBox.IsChecked == true);
    public void Refresh()
    {
        if (!IsVisible && IsLoaded) return;
        var status = _dispatcher.Snapshot();
        EnabledBox.IsChecked = _dispatcher.Enabled;
        ConnectionText.Text = $"플러그인: {status.Connection}";
        StatsText.Text = $"최근 {status.Samples}/100 HTTP 응답 · 평균 {status.Average:F1} ms · 최대 {status.Maximum:F1} ms · 큐/만료 폐기 {status.Dropped}";
        RecentGrid.ItemsSource = status.Recent;
        MappingsGrid.ItemsSource = _dispatcher.MappingSnapshot();
    }
}
