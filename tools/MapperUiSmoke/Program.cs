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
        config.AgentMappings.Codex["raw.PermissionDenied"] = new() { Mode = AgentMappingMode.off, Action = new() { Waveform = "ringing" } };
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
        rule.Steps.Add(new() { Waveform = "sharp_collision" }); rule.Steps.Add(new() { DelayMs = 80 }); rule.Steps.Add(new() { Waveform = "completed" });
        Check(rule.MiniSteps.Length == 5 && rule.MiniSteps[0].Text == "subtle" && rule.MiniSteps.Last().Text == "+2", "sequence preview limits to four steps plus remainder");
        Check(InputLabels.Icon(TriggerType.LeftDown).Glyph == "\uE962" && InputLabels.Icon(TriggerType.X1Down).IsFontIcon, "clicks and buttons use Fluent mouse icon");
        Check(new[] { TriggerType.WheelUp, TriggerType.WheelDown, TriggerType.DoubleClick, TriggerType.LongPress, TriggerType.DragStart, TriggerType.DragEnd }.Select(InputLabels.Icon).Distinct().Count() == 6, "wheel and gestures have distinct icons");
        Check(InputLabels.Icon("Preview").Symbol != Wpf.Ui.Controls.SymbolRegular.Play24, "play icon reserved for test buttons");
        Check(new WaveformItem("subtle_collision").Description == "가벼운 접촉, 휠 노치에 적합" && new WaveformItem("new_waveform").Description == "", "waveform descriptions and unknown fallback");
        shell.Settings.LongPress = "700"; Check(editor.Dirty, "settings share draft dirty state");
        editor.RevertCommand.Execute(null); Check(!editor.Dirty && shell.Settings.LongPress == "500", "Revert restores all pages");
        var approval = editor.AgentMappings.CommonRows.Single(r => r.Key == "approval");
        Check(approval.CanRepeat && editor.AgentMappings.CommonRows.Single(r => r.Key == "question").CanRepeat && !editor.AgentMappings.CommonRows.Single(r => r.Key == "stop").CanRepeat, "repeat options only on approval and question");
        approval.Repeat.Enabled = true; approval.Repeat.IntervalSec = "25";
        Check(editor.Dirty && editor.AgentMappings.ToMappings().Options.Repeat["approval"].IntervalSec == 25, "repeat options join shared draft");
        editor.AgentMappings.Options.PreGapMs = "200";
        Check(editor.AgentMappings.ToMappings().Options.Ducking.PreGapMs == 200, "ducking options round-trip");
        editor.RevertCommand.Execute(null);
        Check(!editor.Dirty && editor.AgentMappings.Options.PreGapMs == "150" && !editor.AgentMappings.CommonRows.Single(r => r.Key == "approval").Repeat.Enabled, "Revert restores ducking and repeat defaults");
        var reminder = editor.AgentMappings.Options.Reminder;
        Check(reminder.Enabled && reminder.IdleSec == "20" && reminder.ActivateMovePx == "15" && reminder.Events.Single(e => e.Key == "approval").Enabled && !reminder.Events.Single(e => e.Key == "stop").Enabled, "reminder defaults and event targets");
        reminder.IdleSec = "35"; Check(editor.Dirty && editor.AgentMappings.ToMappings().Options.Reminder.IdleSec == 35, "reminder options share validated draft");
        editor.RevertCommand.Execute(null); Check(!editor.Dirty && editor.AgentMappings.Options.Reminder.IdleSec == "20", "reminder Revert restores thresholds");
        Check(!JwHapticMapper.Config.AgentEventCatalog.All.Any(e => e.Key is "raw.PostToolUse" or "raw.UserPromptSubmit"), "cancel signals stay outside mapping UI");
        Check(shell.EventLog.Filters.Any(f => f.Name == "problems"), "problem filter includes ducked results");
        var agent = shell.Editor.AgentMappings.Sources[0].Rows.Single(r => r.Key == "question");
        agent.Mode = AgentMappingMode.custom; agent.Pattern.Waveform = "damp_collision";
        agent.AddConditionCommand.Execute(null); agent.Conditions[0].CwdContains = "stayg";
        var mappingCopy = shell.Editor.AgentMappings.ToMappings();
        Check(mappingCopy.Claude["question"].Mode == AgentMappingMode.custom && mappingCopy.Claude["question"].Conditions[0].CwdContains == "stayg", "per-agent mode and project condition roundtrip");
        Check(mappingCopy.Codex.ContainsKey("raw.PermissionDenied") && !shell.Editor.AgentMappings.Sources[1].RawRows.Single(r => r.Key == "raw.PermissionDenied").Supported, "explicit unsupported mapping remains read-only and survives editing");
        Check(agent.Pattern.GetType() == rule.Pattern.GetType() && !shell.Rules.Groups.Any(g => g.Name == "에이전트"), "shared action editor and mouse-only rule groups");
        agent.AddConditionCommand.Execute(null); agent.Conditions[1].CwdContains = "stayg-pms"; agent.Conditions[1].UpCommand.Execute(null);
        Check(agent.ToEntry().Conditions[0].CwdContains == "stayg-pms", "project conditions reorder before serialization");
        agent.Conditions[0].DeleteCommand.Execute(null); Check(agent.Conditions.Count == 1, "project condition removal");
        Check(!shell.Editor.AgentMappings.Sources[1].Rows.Single(r => r.Key == "idle").Supported, "unsupported Codex idle row disabled");
        shell.Settings.CodexDetection = CodexQuestionDetection.tool;
        var settingsCopy = AppConfig.Defaults(); shell.Settings.Apply(settingsCopy);
        Check(settingsCopy.Agents.CodexQuestionDetection == CodexQuestionDetection.tool && mappingCopy.Options.SuppressWhenForeground.ActiveInputSeconds == 10, "agent settings roundtrip");
        shell.Integrations.Refresh(CodexQuestionDetection.off);
        Check(shell.Integrations.Sources[1].Detection.Contains("꺼짐") && InputLabels.Name(TriggerType.AgentDone) == "응답 종료", "Codex detection mode and response-end label");
        editor.RevertCommand.Execute(null);
        JwHapticMapper.Agents.AgentTestRequest? captured = null;
        var integration = new IntegrationsViewModel(editor, null, _ => false, request => { captured = request; return Task.CompletedTask; });
        integration.Sources[0].Mapping.TestCwd = "C:/stayg"; integration.Sources[0].Mapping.TestEventKey = "question"; integration.Sources[0].TestCommand.Execute(null);
        Check(captured?.EventKey == "question" && captured.Cwd == "C:/stayg", "group test forwards chosen event and project path");
        captured = null; shell.Editor.AgentMappings.CommonRows.Single(r => r.Key == "idle").Enabled = false; integration.Sources[0].TestCommand.Execute(null);
        Check(captured == null && editor.Dirty, "group test requires saved mapping while row previews use draft"); editor.RevertCommand.Execute(null);
        shell.Waveforms.Search = "NEW_";
        Check(shell.Waveforms.Groups.Single().Name == "기타" && shell.Waveforms.Groups.Single().Items.Single().Id == "new_waveform", "waveform search and fallback grouping");
        shell.Waveforms.Search = "no-match"; Check(shell.Waveforms.Empty, "waveform empty state"); shell.Waveforms.Search = "";
        var first = new EventResult("LeftDown", "subtle_collision", 12, "sent", "Default");
        var ignored = new EventResult("LeftUp", "subtle_collision", null, "disabled", "Default");
        shell.EventLog.SetVisible(true);
        shell.EventLog.Update(new[] { first, ignored }); shell.EventLog.Flush(force: true); Check(shell.EventLog.Rows.Length == 0, "default mouse filter shows problems only");
        shell.EventLog.MouseProblemsOnly = false; shell.EventLog.Flush(force: true); Check(shell.EventLog.Rows.Length == 2, "mouse normal and disabled results can be inspected");
        shell.Home.Update(new StatusSnapshot("connected", new[] { first, new EventResult("WheelUp", "subtle_collision", 0, "sent", "Default") }, 6, 12, 2, 0, "Default", "Code.exe", false), true, config);
        Check(shell.Home.Bars.All(b => b.Height >= 4) && shell.Home.Bars.Count(b => b.IsLatest) == 1 && shell.Home.Bars.Last().IsLatest, "graph minimum height and latest-only accent");
        shell.EventLog.ClearCommand.Execute(null); Check(shell.EventLog.Empty, "log clear hides current records");
        var second = new EventResult("LeftDown", "subtle_collision", 12, "sent", "Default");
        shell.EventLog.Update(new[] { second, first, ignored }); shell.EventLog.Flush(force: true); Check(shell.EventLog.Rows.Length == 1, "new identical event survives clear");
        shell.EventLog.Filters.Single(f => f.Name == "disabled").Selected = true;
        shell.EventLog.Update(new[] { second, new EventResult("LeftUp", "subtle_collision", null, "disabled", "Default") }); shell.EventLog.Flush(force: true); Check(shell.EventLog.Rows.Length == 2, "result filter chips combine");
        // Load real XAML/resources without showing a native window or changing user config.
        var app = new SmokeApplication(); app.InitializeComponent();
        DiagnosticsChecks.Run(app);
        if (Environment.GetCommandLineArgs().Contains("--layout")) { LayoutChecks.Run(app, dispatcher, config); return; }
        foreach (Page page in new Page[] { new HomePage { DataContext = shell.Home }, new RulesPage { DataContext = shell.Rules }, new WaveformsPage { DataContext = shell.Waveforms }, new EventLogPage { DataContext = shell.EventLog }, new SettingsPage { DataContext = shell.Settings }, new IntegrationsPage { DataContext = shell.Integrations } })
        { page.Measure(new Size(1000, 800)); page.Arrange(new Rect(0, 0, 1000, 800)); Check(page.IsMeasureValid, page.GetType().Name + " XAML/layout"); }
        Check(((System.Windows.Media.Color)app.FindResource("AccentColor")).ToString() == "#FF5EB8FF", "central accent token");
        var foreground = ((System.Windows.Media.SolidColorBrush)app.FindResource("SecondaryBrush")).Color;
        var background = ((System.Windows.Media.SolidColorBrush)app.FindResource("DisabledButtonBrush")).Color;
        static double Luminance(System.Windows.Media.Color c) { static double Linear(byte channel) { double s = channel / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); } return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B); }
        double contrast = (Luminance(foreground) + 0.05) / (Luminance(background) + 0.05);
        Check(contrast >= 3, $"disabled Save text contrast {contrast:F2}:1");
        var disabledSave = new Button { Style = (Style)app.FindResource("AccentButton"), IsEnabled = false };
        disabledSave.ApplyTemplate();
        var disabledBody = (Border)disabledSave.Template.FindName("Body", disabledSave);
        Check(((System.Windows.Media.SolidColorBrush)disabledBody.Background).Color == background && ((System.Windows.Media.SolidColorBrush)disabledSave.Foreground).Color == foreground && disabledBody.Opacity == 1, "disabled Save template preserves contrast without fading");
        Check(new Button { Style = (Style)app.FindResource(typeof(Button)) }.MinHeight >= 36 && new CheckBox { Style = (Style)app.FindResource(typeof(CheckBox)) }.MinHeight >= 36 && new Slider { Style = (Style)app.FindResource(typeof(Slider)) }.MinHeight >= 36, "shared click targets are at least 36px");
        Check(JsonSerializer.Serialize(dispatcher.ConfigSnapshot(), AppConfig.Options) == JsonSerializer.Serialize(config, AppConfig.Options), "runtime config unchanged by UI tests");
    }
}

internal sealed class SmokeApplication : Application
{
    // Dispatcher-based rendering must not run the real startup, Mutex, hook or shutdown path.
    protected override void OnStartup(StartupEventArgs e) { }
    public void InitializeComponent()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Dark });
        Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/JwHapticMapper;component/UI/Resources/DesignTokens.xaml") });
    }
}
