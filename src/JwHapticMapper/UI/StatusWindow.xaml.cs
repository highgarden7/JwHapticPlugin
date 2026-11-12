using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using JwHapticMapper.Config;
using JwHapticMapper.Haptics;

namespace JwHapticMapper.UI;

public partial class StatusWindow : Window
{
    private readonly HapticDispatcher _dispatcher;
    private readonly Action<bool> _setEnabled;
    public ObservableCollection<string> Waveforms { get; } = new();
    private AppConfig _draft = new();
    public StatusWindow(HapticDispatcher dispatcher, Action<bool> setEnabled)
    {
        InitializeComponent(); _dispatcher = dispatcher; _setEnabled = setEnabled;
        Closing += (_, e) => { e.Cancel = true; Hide(); };
        Reload();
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
        RecentGrid.ItemsSource = status.Recent.Where(r => SentOnly.IsChecked != true || r.Result == "sent").Take(10).ToArray();
        var names = _dispatcher.Waveforms;
        if (!Waveforms.SequenceEqual(names)) { Waveforms.Clear(); foreach (var name in names) Waveforms.Add(name); }
    }
    public void Reload() { _draft = _dispatcher.ConfigSnapshot(); MappingsGrid.ItemsSource = _draft.Mappings; EditStatus.Text = ""; }
    private void Revert_Click(object sender, RoutedEventArgs e) => Reload();
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!MappingsGrid.CommitEdit(DataGridEditingUnit.Cell, true) || !MappingsGrid.CommitEdit(DataGridEditingUnit.Row, true) || HasErrors(MappingsGrid)) throw new ArgumentException("간격은 0 이상의 정수여야 합니다.");
            ConfigWatcher.Validate(_draft);
            if (_draft.Mappings.Any(m => !Waveforms.Contains(m.Waveform))) throw new ArgumentException("목록에 없는 웨이브폼입니다. 플러그인 연결을 확인하세요.");
            _draft.Enabled = _dispatcher.Enabled;
            _draft.Save(); _dispatcher.Apply(_draft); Reload(); EditStatus.Text = "저장됨";
        }
        catch (Exception ex) { AppLog.Write("Mapping save rejected", ex); EditStatus.Text = ex.Message; }
    }
    private static bool HasErrors(DependencyObject node)
    {
        if (Validation.GetHasError(node)) return true;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) if (HasErrors(VisualTreeHelper.GetChild(node, i))) return true;
        return false;
    }
    private async void Test_Click(object sender, RoutedEventArgs e) { if (((FrameworkElement)sender).DataContext is Mapping mapping) await _dispatcher.PreviewAsync(mapping.Waveform); }
    private async void Preview_Click(object sender, RoutedEventArgs e) { if (((FrameworkElement)sender).DataContext is string name) await _dispatcher.PreviewAsync(name); }
}
