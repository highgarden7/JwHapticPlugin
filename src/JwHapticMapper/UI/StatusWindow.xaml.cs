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
    public TriggerType[] TriggerTypes { get; } = Enum.GetValues<TriggerType>();
    public string[] ActionTypes { get; } = { "Waveform", "Sequence" };
    private AppConfig _draft = new();
    private Profile? _editing;
    private ObservableCollection<RuleEditor> _rules = new();
    private bool _loading;
    private string _lastExternalProcess = "";
    public StatusWindow(HapticDispatcher dispatcher, Action<bool> setEnabled)
    {
        _dispatcher = dispatcher; _setEnabled = setEnabled;
        InitializeComponent(); Closing += (_, e) => { e.Cancel = true; Hide(); };
        Reload(); Refresh();
    }
    private void Toggle_Click(object sender, RoutedEventArgs e) => _setEnabled(EnabledBox.IsChecked == true);
    public void Refresh()
    {
        var status = _dispatcher.Snapshot();
        if (!string.IsNullOrEmpty(status.Process) && !status.Process.Equals("JwHapticMapper.exe", StringComparison.OrdinalIgnoreCase)) _lastExternalProcess = status.Process;
        if (!IsVisible && IsLoaded) return;
        EnabledBox.IsChecked = _dispatcher.Enabled;
        ConnectionText.Text = $"플러그인: {status.Connection} · 프로필: {status.Profile} · 앱: {status.Process}" + (status.Paused ? " · 전체화면 일시 정지" : "");
        StatsText.Text = $"최근 {status.Samples}/100 응답 · 평균 {status.Average:F1} ms · 최대 {status.Maximum:F1} ms · 폐기 {status.Dropped}";
        RecentGrid.ItemsSource = status.Recent.Where(r => SentOnly.IsChecked != true || r.Result == "sent").Take(10).ToArray();
        CaptureButton.Content = $"포그라운드 앱으로 만들기 ({_lastExternalProcess})";
        var names = _dispatcher.Waveforms;
        if (!Waveforms.SequenceEqual(names)) { Waveforms.Clear(); foreach (string n in names) Waveforms.Add(n); }
    }
    public void Reload()
    {
        _loading = true; _draft = _dispatcher.ConfigSnapshot(); _draft.Enabled = _dispatcher.Enabled;
        _editing = null; ProfileBox.ItemsSource = _draft.Profiles; ProfileBox.SelectedItem = _draft.Default;
        var defaults = _draft.Default;
        WheelWindow.Text = defaults.Wheel.WindowMs.ToString(); WheelTicks.Text = defaults.Wheel.SlowTicks.ToString(); WheelStop.Text = defaults.Wheel.StopMs.ToString();
        EndEnabled.IsChecked = defaults.Wheel.EndWaveform != null; EndWaveform.SelectedItem = defaults.Wheel.EndWaveform;
        LongPress.Text = defaults.LongPressMs.ToString(); SequenceMax.Text = defaults.SequenceMaxMs.ToString(); FullscreenBox.IsChecked = _draft.FullscreenAutoDisable;
        _loading = false; ShowProfile(_draft.Default); EditStatus.Text = "";
    }
    private void CommitProfile()
    {
        if (_editing == null) return;
        if (!RulesGrid.CommitEdit(DataGridEditingUnit.Cell, true) || !RulesGrid.CommitEdit(DataGridEditingUnit.Row, true) || HasErrors(RulesGrid)) throw new ArgumentException("간격은 0 이상의 정수여야 합니다.");
        _editing.Rules = _rules.Select(r => r.ToRule()).ToList();
        if (_editing.Match != null) { _editing.Match.ProcessNames = ProcessNames.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(); _editing.InheritDefault = InheritBox.IsChecked == true; }
    }
    private void ShowProfile(Profile profile)
    {
        _editing = profile; ProfileName.Text = profile.Name; ProcessNames.Text = string.Join(", ", profile.Match?.ProcessNames ?? new());
        ProcessNames.IsEnabled = InheritBox.IsEnabled = ProfileName.IsEnabled = profile.Match != null; InheritBox.IsChecked = profile.InheritDefault;
        _rules = new(profile.Rules.Select(RuleEditor.From)); RulesGrid.ItemsSource = _rules; StepsList.ItemsSource = null;
    }
    private void Profile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ProfileBox.SelectedItem is not Profile profile) return;
        try { CommitProfile(); ShowProfile(profile); }
        catch (Exception ex) { EditStatus.Text = ex.Message; _loading = true; ProfileBox.SelectedItem = _editing; _loading = false; }
    }
    private void RefreshProfiles(Profile selected) { _loading = true; ProfileBox.ItemsSource = null; ProfileBox.ItemsSource = _draft.Profiles; ProfileBox.SelectedItem = selected; _loading = false; ShowProfile(selected); }
    private string NewName(string stem) { string name = stem; for (int i = 2; _draft.Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); i++) name = stem + " " + i; return name; }
    private void AddProfile(string process)
    {
        CommitProfile(); var profile = new Profile { Name = NewName(process.Length == 0 ? "New profile" : process), Match = new() { ProcessNames = process.Length == 0 ? new() : new() { process } } };
        _draft.Profiles.Add(profile); RefreshProfiles(profile);
    }
    private void AddProfile_Click(object sender, RoutedEventArgs e) { try { AddProfile(""); } catch (Exception ex) { EditStatus.Text = ex.Message; } }
    private void CaptureProfile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_lastExternalProcess.Length == 0) throw new ArgumentException("먼저 대상 앱으로 전환한 뒤 이 창으로 돌아오세요.");
            var existing = _draft.Profiles.FirstOrDefault(p => p.Match?.ProcessNames.Contains(_lastExternalProcess, StringComparer.OrdinalIgnoreCase) == true);
            if (existing != null) { CommitProfile(); RefreshProfiles(existing); } else AddProfile(_lastExternalProcess);
        }
        catch (Exception ex) { EditStatus.Text = ex.Message; }
    }
    private void DeleteProfile_Click(object sender, RoutedEventArgs e) { if (_editing?.Match == null) { EditStatus.Text = "Default는 삭제할 수 없습니다."; return; } _draft.Profiles.Remove(_editing); RefreshProfiles(_draft.Default); }
    private void RenameProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_editing?.Match == null) return;
        string name = ProfileName.Text.Trim();
        if (name.Length == 0 || _draft.Profiles.Any(p => p != _editing && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { EditStatus.Text = "이름은 비어 있거나 중복될 수 없습니다."; return; }
        try { CommitProfile(); _editing.Name = name; RefreshProfiles(_editing); } catch (Exception ex) { EditStatus.Text = ex.Message; }
    }
    private void Rule_Changed(object sender, SelectionChangedEventArgs e) { if (RulesGrid.SelectedItem is RuleEditor rule) StepsList.ItemsSource = rule.Steps; }
    private void AddRule_Click(object sender, RoutedEventArgs e) { var rule = new RuleEditor(); _rules.Add(rule); RulesGrid.SelectedItem = rule; }
    private void DeleteRule_Click(object sender, RoutedEventArgs e) { if (RulesGrid.SelectedItem is RuleEditor rule) { _rules.Remove(rule); StepsList.ItemsSource = null; } }
    private void AddWave_Click(object sender, RoutedEventArgs e) { if (RulesGrid.SelectedItem is RuleEditor rule && StepWaveform.SelectedItem is string name) rule.Steps.Add(new() { Waveform = name }); }
    private void AddDelay_Click(object sender, RoutedEventArgs e)
    {
        if (RulesGrid.SelectedItem is RuleEditor rule && int.TryParse(DelayText.Text, out int delay) && delay >= 0) rule.Steps.Add(new() { DelayMs = delay });
        else EditStatus.Text = "지연은 0 이상의 정수여야 합니다.";
    }
    private void RemoveStep_Click(object sender, RoutedEventArgs e) { if (RulesGrid.SelectedItem is RuleEditor rule && StepsList.SelectedItem is SequenceStep step) rule.Steps.Remove(step); }
    private void MoveStep(int delta) { if (RulesGrid.SelectedItem is RuleEditor rule) { int i = StepsList.SelectedIndex; if (i >= 0 && i + delta >= 0 && i + delta < rule.Steps.Count) { rule.Steps.Move(i, i + delta); StepsList.SelectedIndex = i + delta; } } }
    private void UpStep_Click(object sender, RoutedEventArgs e) => MoveStep(-1);
    private void DownStep_Click(object sender, RoutedEventArgs e) => MoveStep(1);
    private async System.Threading.Tasks.Task Preview(HapticAction action)
    {
        try { AppConfig.ValidateAction(action, int.Parse(SequenceMax.Text), Waveforms); await _dispatcher.PreviewAsync(action); EditStatus.Text = "미리느끼기 요청됨 (전체 off/전체화면 정지 중에는 재생하지 않습니다)"; }
        catch (Exception ex) { AppLog.Write("Preview rejected in editor", ex); EditStatus.Text = ex.Message; }
    }
    private async void TestSequence_Click(object sender, RoutedEventArgs e) { if (RulesGrid.SelectedItem is RuleEditor rule) await Preview(new HapticAction { Waveform = null, Sequence = rule.Steps.ToList() }); }
    private async void Test_Click(object sender, RoutedEventArgs e) { if (((FrameworkElement)sender).DataContext is RuleEditor rule) await Preview(rule.ToRule().Action); }
    private async void Preview_Click(object sender, RoutedEventArgs e) { if (((FrameworkElement)sender).DataContext is string name) await Preview(new HapticAction { Waveform = name }); }
    private void Revert_Click(object sender, RoutedEventArgs e) => Reload();
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            CommitProfile();
            var defaults = _draft.Default; defaults.Wheel.WindowMs = int.Parse(WheelWindow.Text); defaults.Wheel.SlowTicks = int.Parse(WheelTicks.Text); defaults.Wheel.StopMs = int.Parse(WheelStop.Text);
            defaults.Wheel.EndWaveform = EndEnabled.IsChecked == true ? EndWaveform.SelectedItem as string ?? throw new ArgumentException("끝 웨이브폼을 선택하세요.") : null;
            defaults.LongPressMs = int.Parse(LongPress.Text); defaults.SequenceMaxMs = int.Parse(SequenceMax.Text); _draft.FullscreenAutoDisable = FullscreenBox.IsChecked == true;
            _draft.Enabled = _dispatcher.Enabled; _draft.Validate(Waveforms); _draft.Save(); _dispatcher.Apply(_draft); Reload(); EditStatus.Text = "저장됨";
        }
        catch (Exception ex) { AppLog.Write("Config save rejected", ex); EditStatus.Text = ex.Message; }
    }
    private static bool HasErrors(DependencyObject node)
    {
        if (Validation.GetHasError(node)) return true;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) if (HasErrors(VisualTreeHelper.GetChild(node, i))) return true;
        return false;
    }
}
