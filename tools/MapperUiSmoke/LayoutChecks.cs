using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using JwHapticMapper;
using JwHapticMapper.Config;
using JwHapticMapper.Haptics;
using JwHapticMapper.UI;
using JwHapticMapper.UI.Pages;
using JwHapticMapper.UI.ViewModels;

internal static class LayoutChecks
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); Console.WriteLine("PASS " + message); }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject node)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) { var child = VisualTreeHelper.GetChild(node, i); yield return child; foreach (var item in Descendants(child)) yield return item; }
    }
    private static void Capture(FrameworkElement element, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(path); encoder.Save(file);
    }
    private static void Flush() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static bool Shown(FrameworkElement element, DependencyObject root)
    {
        for (DependencyObject? p = element; p != null && p != root; p = VisualTreeHelper.GetParent(p)) if (p is UIElement ui && ui.Visibility != Visibility.Visible) return false;
        return element.ActualWidth > 0 && element.ActualHeight > 0;
    }
    public static void Run(Application app, HapticDispatcher dispatcher, AppConfig config)
    {
        Wpf.Ui.Appearance.ApplicationThemeManager.Apply(Wpf.Ui.Appearance.ApplicationTheme.Dark, Wpf.Ui.Controls.WindowBackdropType.None);
        Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply((Color)app.FindResource("AccentColor"), Wpf.Ui.Appearance.ApplicationTheme.Dark, false, false);
        string output = Path.GetFullPath("artifacts/UIRefreshLayout"); Directory.CreateDirectory(output);
        var font = (FontFamily)app.FindResource("AppFont");
        foreach (var weight in new[] { FontWeights.Normal, FontWeights.Medium, FontWeights.SemiBold, FontWeights.Bold })
            Check(new Typeface(font, FontStyles.Normal, weight, FontStretches.Normal).TryGetGlyphTypeface(out var glyph) && glyph.FontUri.ToString().Contains("JwHapticMapper", StringComparison.OrdinalIgnoreCase) && glyph.Weight == weight, "embedded Pretendard " + weight);
        var view = new ShellViewModel(dispatcher, _ => { }, () => Task.FromResult(true), () => { });
        view.Editor.RefreshWaveforms(new[] { "subtle_collision", "damp_collision", "sharp_collision", "damp_state_change", "sharp_state_change", "completed", "mad", "firework", "knock", "ringing", "jingle", "happy_alert", "angry_alert", "square", "wave", "a_long_future_waveform_name" });
        var rows = Enumerable.Range(0, 12).Select(i => new EventResult(i % 2 == 0 ? "AgentDone" : "WheelUp", i % 2 == 0 ? "damp_state_change" : "subtle_collision", i + 4.3, "sent", "Default", i % 2 == 0 ? "codex" : null, "ExampleProject", "AgentDone", "Stop", "")).ToArray();
        view.Home.Update(new("connected", rows, 12.3, 35.1, 100, 2, "VS Code", "Code.exe", false), true, config); view.EventLog.Update(rows);
        foreach (int width in new[] { 1600, 1100, 900 })
        {
            // Render actual page controls at the sidebar-adjusted content width without native HWNDs or user state changes.
            foreach (Page page in new Page[] { new HomePage { DataContext = view.Home }, new RulesPage { DataContext = view.Rules }, new WaveformsPage { DataContext = view.Waveforms }, new EventLogPage { DataContext = view.EventLog }, new IntegrationsPage { DataContext = view.Integrations }, new SettingsPage { DataContext = view.Settings } })
            {
                string name = page.GetType().Name;
                page.Resources.MergedDictionaries.Add(app.Resources);
                if (page is EventLogPage)
                {
                    page.Measure(new Size(width - 216, 860)); page.Arrange(new Rect(0, 0, width - 216, 860)); page.UpdateLayout(); Flush();
                    var grid = Descendants(page).OfType<DataGrid>().Single();
                    Check(page.Content is Grid && grid.RowHeight == 40 && grid.EnableRowVirtualization && grid.EnableColumnVirtualization && VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling && VirtualizingPanel.GetScrollUnit(grid) == ScrollUnit.Pixel, $"{width} diagnostic grid owns scroll / recycling / pixel scroll / 40px rows");
                    Capture(page, Path.Combine(output, $"{width}-EventLogPage.png")); continue;
                }
                var scroll = (ScrollViewer)page.Content; var content = (StackPanel)scroll.Content;
                void Layout()
                {
                    page.Measure(new Size(width - 216, 860)); page.Arrange(new Rect(0, 0, width - 216, 860)); page.UpdateLayout();
                    Flush(); page.UpdateLayout();
                    foreach (var panel in Descendants(page).OfType<AdaptiveGrid>()) panel.ReferenceWidth = width;
                    page.Measure(new Size(width - 216, 860)); page.Arrange(new Rect(0, 0, width - 216, 860)); page.UpdateLayout();
                }
                Layout();
                Check(!ScrollViewer.GetCanContentScroll(page) && scroll.VerticalScrollBarVisibility == ScrollBarVisibility.Auto && content.ActualWidth <= 1200.1 && content.ActualWidth > 0, $"{width} {name} single vertical scroll / capped content width");
                foreach (var panel in Descendants(content).OfType<AdaptiveGrid>())
                {
                    int expected = width >= 1100 ? panel.WideColumns : panel.MidColumns;
                    Check(panel.Columns == expected, $"{width} {name} equal {expected}-column grid");
                    var children = panel.Children.Cast<FrameworkElement>().ToArray();
                    Check(children.Length == 0 || children.Max(c => c.ActualWidth) - children.Min(c => c.ActualWidth) < 1, "incomplete grid row retains equal widths");
                }
                foreach (var control in Descendants(content).OfType<FrameworkElement>().Where(c => Shown(c, content) && c is Button or TextBox or ComboBox))
                {
                    bool inTable = false; for (var parent = VisualTreeHelper.GetParent(control); parent != null && parent != content; parent = VisualTreeHelper.GetParent(parent)) if (parent is DataGrid) inTable = true;
                    if (inTable) continue;
                    var origin = control.TranslatePoint(new Point(), content);
                    Check(origin.X >= -1 && origin.X + control.ActualWidth <= content.ActualWidth + 1, $"{width} {name} {control.GetType().Name} inside content");
                }
                scroll.ScrollToTop(); Layout();
                Capture(page, Path.Combine(output, $"{width}-{name}.png"));
                scroll.ScrollToEnd(); Layout();
                Check(Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1, $"{width} {name} bottom reachable");
                if (page is RulesPage)
                {
                    view.Rules.SelectedProfile!.Rules.Single(r => r.Type == TriggerType.LeftDown).Expanded = true; Layout(); scroll.ScrollToEnd(); Layout();
                    Capture(page, Path.Combine(output, $"{width}-RulesExpanded.png")); view.Rules.SelectedProfile.Rules.Single(r => r.Type == TriggerType.LeftDown).Expanded = false;
                }
                if (page is IntegrationsPage)
                {
                    var approval = view.Editor.AgentMappings.CommonRows.Single(r => r.Key == "approval");
                    approval.Expanded = true; approval.Repeat.Enabled = true; Layout();
                    var approvalControl = Descendants(content).OfType<AgentMappingRow>().Single(c => ReferenceEquals(c.DataContext, approval));
                    scroll.ScrollToVerticalOffset(approvalControl.TranslatePoint(new Point(), content).Y); Layout();
                    Check(Descendants(approvalControl).OfType<TextBox>().Count(c => Shown(c, approvalControl) && c.DataContext is RepeatOptionsViewModel) == 2, $"{width} repeat controls visible and bound");
                    Check(approval.Repeat.Enabled && Descendants(approvalControl).OfType<Wpf.Ui.Controls.ToggleSwitch>().Single(c => c.DataContext is RepeatOptionsViewModel).IsChecked == true, $"{width} repeat toggle reflects draft");
                    Capture(page, Path.Combine(output, $"{width}-AgentRepeat.png")); approval.Expanded = false;
                    var duck = Descendants(content).OfType<Wpf.Ui.Controls.CardExpander>().Single(c => c.Name == "DuckingOptionsExpander");
                    duck.IsExpanded = true; Layout(); scroll.ScrollToVerticalOffset(duck.TranslatePoint(new Point(), content).Y); Layout();
                    Capture(page, Path.Combine(output, $"{width}-AgentDucking.png")); duck.IsExpanded = false;
                    var reminder = Descendants(content).OfType<Wpf.Ui.Controls.CardExpander>().Single(c => c.Name == "ReminderOptionsExpander");
                    reminder.IsExpanded = true; Layout(); scroll.ScrollToVerticalOffset(reminder.TranslatePoint(new Point(), content).Y); Layout();
                    Check(Descendants(reminder).OfType<TextBox>().Count(c => Shown(c, reminder)) == 6, $"{width} reminder threshold controls visible");
                    Check(Descendants(reminder).OfType<Wpf.Ui.Controls.ToggleSwitch>().All(c => c.IsChecked == true), $"{width} reminder and count-ticks toggles reflect defaults");
                    Capture(page, Path.Combine(output, $"{width}-AgentReminder.png")); reminder.IsExpanded = false;
                    var row = view.Editor.AgentMappings.Sources[0].Rows.Single(r => r.Key == "question"); row.Mode = AgentMappingMode.custom; row.Expanded = true;
                    row.AddConditionCommand.Execute(null); row.Conditions.Last().CwdContains = "stayg"; Layout();
                    var control = Descendants(content).OfType<AgentMappingRow>().First(c => ReferenceEquals(c.DataContext, row));
                    scroll.ScrollToVerticalOffset(control.TranslatePoint(new Point(), content).Y); Layout();
                    Capture(page, Path.Combine(output, $"{width}-AgentMappingExpanded.png"));
                    row.Conditions.Clear(); row.Expanded = false; row.Mode = AgentMappingMode.inherit;
                    view.Editor.AgentMappings.AdvancedExpanded = true; Layout(); scroll.ScrollToEnd(); Layout();
                    Capture(page, Path.Combine(output, $"{width}-AgentAdvancedBottom.png")); view.Editor.AgentMappings.AdvancedExpanded = false;
                }
                if (page is SettingsPage) Capture(page, Path.Combine(output, $"{width}-SettingsBottom.png"));
            }
        }
        var shell = new StatusWindow(dispatcher, _ => { }, () => Task.FromResult(true), persistDiagnosticFilters: false) { Left = -30000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
        Check(shell.MinWidth == 900 && shell.MinHeight == 640, "minimum window size 900x640");
        shell.Show(); Flush(); shell.UpdateLayout();
        Descendants(shell).OfType<Wpf.Ui.Controls.NavigationViewContentPresenter>().Single().TransitionDuration = 0;
        shell.ViewModel.Editor.RefreshWaveforms(view.Editor.Waveforms.ToArray());
        shell.ViewModel.Home.Update(new("connected", rows, 12.3, 35.1, 100, 2, "Default", "Code.exe", false), true, config);
        shell.ViewModel.EventLog.Update(rows);
        var navigation = (Wpf.Ui.Controls.NavigationView)shell.FindName("Navigation");
        Check(!navigation.MenuItems.OfType<Wpf.Ui.Controls.NavigationViewItem>().Any(i => i.TargetPageType == typeof(EventLogPage)), "diagnostic log removed from sidebar");
        navigation.Navigate(typeof(SettingsPage)); Flush(); shell.ViewModel.Settings.OpenLogCommand.Execute(null); Flush();
        Check(Descendants(shell).OfType<EventLogPage>().Any(), "settings opens independent diagnostics page");
        shell.ViewModel.EventLog.BackCommand.Execute(null); Flush(); Check(Descendants(shell).OfType<SettingsPage>().Any(), "diagnostics back returns to settings");
        shell.ViewModel.Integrations.Sources[1].RecentCommand.Execute(null); Flush();
        Check(shell.ViewModel.EventLog.Sources.Single(f => f.Name == "codex").Selected && shell.ViewModel.EventLog.Sources.Count(f => f.Selected) == 1, "recent source opens filtered diagnostics");
        foreach (int width in new[] { 1600, 1100, 900 })
        {
            shell.Width = width; shell.Height = width == 900 ? 640 : 900; Flush(); shell.UpdateLayout();
            Console.WriteLine($"Native width requested={width}, actual={shell.ActualWidth}");
            foreach (Type type in new[] { typeof(HomePage), typeof(RulesPage), typeof(WaveformsPage), typeof(EventLogPage), typeof(IntegrationsPage), typeof(SettingsPage) })
            {
                navigation.Navigate(type); Flush(); shell.UpdateLayout();
                var frame = Descendants(shell).OfType<Wpf.Ui.Controls.NavigationViewContentPresenter>().Single();
                Check(frame.Content?.GetType() == type && !frame.IsDynamicScrollViewerEnabled && Descendants(frame).OfType<Page>().Any(), $"native {width} {type.Name} renders without outer scroll");
                if (frame.Content is Page nativePage) { nativePage.BeginAnimation(UIElement.OpacityProperty, null); nativePage.Opacity = 1; }
                foreach (var panel in Descendants(frame).OfType<AdaptiveGrid>()) Check(panel.Columns == (width >= 1100 ? panel.WideColumns : panel.MidColumns), $"native {width} {type.Name} correct column breakpoint");
                Capture((FrameworkElement)shell.Content, Path.Combine(output, $"native-{width}-{type.Name}.png"));
            }
        }
        shell.Hide();
        Console.WriteLine("Layout captures: " + output);
    }
}
