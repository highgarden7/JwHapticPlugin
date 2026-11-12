using System.Text.Json;
using System.Net.Http;
using JwHapticMapper;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using JwHapticMapper.Config;
using JwHapticMapper.Haptics;
using JwHapticMapper.Input;
using JwHapticMapper.UI;
using JwHapticMapper.UI.Pages;
using JwHapticMapper.UI.ViewModels;

internal static class Program
{
    [STAThread] private static void Main()
    {
        static void Check(bool value, string label) { if (!value) throw new Exception(label); Console.WriteLine("PASS " + label); }
        using var http = new HttpClient { BaseAddress = new("http://localhost/") };
        var config = AppConfig.Defaults();
        config.Default.Rules[0].MinIntervalMs = 5000;
        var dispatcher = new HapticDispatcher(http, config, Channel.CreateBounded<MouseEvent>(32).Reader);
        var shell = new ShellViewModel(dispatcher, dispatcher.SetEnabled, () => Task.FromResult(true), () => { });
        var editor = shell.Editor;
        editor.RefreshWaveforms(new[] { "subtle_collision", "damp_collision", "damp_state_change", "new_waveform", "completed", "jingle" });
        Check(!editor.Dirty && !editor.SaveCommand.CanExecute(null), "initial draft is clean");
        var rule = shell.Rules.SelectedProfile!.Rules[0];
        Check(rule.IntervalMaximum >= 5000, "slider retains existing long interval");
        rule.Waveform = "damp_collision";
        Check(editor.Dirty && editor.SaveCommand.CanExecute(null) && dispatcher.ConfigSnapshot().Default.Rules[0].Action.Waveform == "subtle_collision", "draft edits do not affect runtime");
        rule.Waveform = "subtle_collision";
        Check(!editor.Dirty && !editor.SaveCommand.CanExecute(null), "restored values disable Save");
        rule.Ctrl = true; Check(rule.Label.StartsWith("Ctrl + "), "modifier labels");
        rule.Expanded = true; var other = shell.Rules.SelectedProfile.Rules[1]; other.Expanded = true;
        Check(!rule.Expanded && other.Expanded, "only one rule expanded");
        rule.ActionType = "Sequence"; rule.Steps.Add(new() { Waveform = "subtle_collision" }); rule.Steps.Add(new() { DelayMs = 80 }); rule.Steps.Add(new() { Waveform = "damp_collision" });
        Check(rule.ToRule().Action.Sequence!.Count == 3 && rule.Timeline.Length == 3, "sequence editing and timeline");
        shell.Settings.LongPress = "700"; Check(editor.Dirty, "settings share draft dirty state");
        editor.RevertCommand.Execute(null); Check(!editor.Dirty && shell.Settings.LongPress == "500", "Revert restores all pages");
        shell.Waveforms.Search = "NEW_";
        Check(shell.Waveforms.Groups.Single().Name == "기타" && shell.Waveforms.Groups.Single().Items.Single().Id == "new_waveform", "waveform search and fallback grouping");
        shell.Waveforms.Search = "no-match"; Check(shell.Waveforms.Empty, "waveform empty state"); shell.Waveforms.Search = "";
        var first = new EventResult("LeftDown", "subtle_collision", 12, "sent", "Default");
        var ignored = new EventResult("LeftUp", "subtle_collision", null, "disabled", "Default");
        shell.EventLog.Update(new[] { first, ignored }); Check(shell.EventLog.Rows.Length == 1, "default sent filter");
        shell.EventLog.ClearCommand.Execute(null); Check(shell.EventLog.Empty, "log clear hides current records");
        var second = new EventResult("LeftDown", "subtle_collision", 12, "sent", "Default");
        shell.EventLog.Update(new[] { second, first, ignored }); Check(shell.EventLog.Rows.Length == 1, "new identical event survives clear");
        shell.EventLog.Filters.Single(f => f.Name == "disabled").Selected = true;
        shell.EventLog.Update(new[] { second, new EventResult("LeftUp", "subtle_collision", null, "disabled", "Default") }); Check(shell.EventLog.Rows.Length == 2, "result filter chips combine");
        // Load real XAML/resources without showing a native window or changing user config.
        var app = new App(); app.InitializeComponent();
        foreach (Page page in new Page[] { new HomePage { DataContext = shell.Home }, new RulesPage { DataContext = shell.Rules }, new WaveformsPage { DataContext = shell.Waveforms }, new EventLogPage { DataContext = shell.EventLog }, new SettingsPage { DataContext = shell.Settings } })
        { page.Measure(new Size(1000, 800)); page.Arrange(new Rect(0, 0, 1000, 800)); Check(page.IsMeasureValid, page.GetType().Name + " XAML/layout"); }
        Check(((System.Windows.Media.Color)app.FindResource("AccentColor")).ToString() == "#FF5EB8FF", "central accent token");
        Check(JsonSerializer.Serialize(dispatcher.ConfigSnapshot(), AppConfig.Options) == JsonSerializer.Serialize(config, AppConfig.Options), "runtime config unchanged by UI tests");
    }
}
