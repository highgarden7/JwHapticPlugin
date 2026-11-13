using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using JwHapticMapper.Agents;
using JwHapticMapper.Haptics;
using JwHapticMapper.UI.Pages;
using JwHapticMapper.UI.ViewModels;

internal static class DiagnosticsChecks
{
    private static void Check(bool value, string label) { if (!value) throw new Exception(label); Console.WriteLine("PASS diagnostics " + label); }
    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var next in Tree(child)) yield return next; } }
    private static EventResult E(int i, string? source = "codex", string result = "sent") => new(i % 2 == 0 ? "WheelUp" : "WheelDown", "pattern_" + i, i % 25, result, "Default", source, "stayg", "AgentDone", "Stop", "", "공통");
    public static void Run(Application app)
    {
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MapperDiagnostics-" + Guid.NewGuid()); System.IO.Directory.CreateDirectory(folder);
        try
        {
            var buffer = new DiagnosticsBuffer(); var vm = new EventLogViewModel(buffer, System.IO.Path.Combine(folder, "filters.json")); int notifications = 0;
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.Rows)) notifications++; };
            var now = DateTimeOffset.Now;
            var gated = new EventLogViewModel(); int batches = 0; gated.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(gated.Rows)) batches++; };
            gated.SetVisible(true); var gateTime = DateTimeOffset.UtcNow; gated.Buffer.Capture(new[] { E(1) });
            gated.Flush(time: gateTime.AddMilliseconds(100)); Check(batches == 1, "no per-event notification inside 250ms batch");
            gated.Flush(time: gateTime.AddMilliseconds(300)); Check(batches == 2, "250ms batch publishes one update");
            for (int i = 0; i < 600; i++) buffer.Capture(new[] { E(i) }, now.AddMilliseconds(i));
            Check(buffer.Snapshot().Length == 500 && buffer.Snapshot()[0].Id == 101, "ring buffer capped at 500");
            vm.Flush(force: true); Check(notifications == 0 && vm.Rows.Length == 0, "hidden page never publishes row notifications");
            vm.SetVisible(true); Check(notifications == 1 && vm.Rows.Length == 500, "return synchronizes one batch");
            vm.Paused = true; var frozen = vm.Rows;
            buffer.Capture(new[] { E(700) }); vm.Flush(force: true);
            Check(ReferenceEquals(frozen, vm.Rows) && vm.NewEvents.Contains("1"), "paused screen freezes while new-event count grows");
            vm.Paused = false; Check(!ReferenceEquals(frozen, vm.Rows) && vm.NewEvents == "", "resume syncs buffer once");
            int before = notifications; vm.SetVisible(false); buffer.Capture(new[] { E(701) }); vm.Flush(force: true); Check(before == notifications, "hidden updates remain suspended");
            vm.ClearCommand.Execute(null); buffer.Capture(new[] { E(701) }); // a genuinely new event object after clear
            Check(buffer.Snapshot().Length == 1, "clear affects display buffer only");
            vm.OpenSource("claude"); vm.Search = "stayg"; vm.MouseProblemsOnly = false; vm.Flush(force: true);
            var reload = new EventLogViewModel(statePath: System.IO.Path.Combine(folder, "filters.json"));
            Check(reload.Sources.Single(s => s.Name == "claude").Selected && !reload.Sources.Single(s => s.Name == "codex").Selected && reload.Search == "stayg" && !reload.MouseProblemsOnly, "filter state persists without touching haptic config");
            var same = E(5); var groups = DiagnosticRow.Group(new[] { new DiagnosticItem(1, now, same, null, ""), new DiagnosticItem(2, now.AddMilliseconds(800), same with { }, null, ""), new DiagnosticItem(3, now.AddSeconds(3), same with { }, null, "") });
            Check(groups.Length == 2 && groups.Last().Count == 2 && groups.Last().Badge == "×2", "consecutive matches group only within one second");
            var hook = new AgentEvent(AgentEventKind.AgentDone, "codex", "1234567890", "C:/stayg", "stayg", "Stop", now);
            string json = "{\"hook_event_name\":\"Stop\",\"session_id\":\"1234567890\"}";
            var metadata = new DiagnosticsBuffer(); metadata.Observe(new("codex", json, now), hook);
            var resultWithHook = new EventResult("AgentDone", "knock", 12, "sent", "Default", "codex", "stayg", "AgentDone", "Stop", "", "조건: stayg");
            metadata.Capture(new[] { resultWithHook }, now.AddMilliseconds(10)); var captured = metadata.Snapshot().Single();
            Check(new DiagnosticRow(captured).Session == "12345678" && metadata.Raw(captured) == json, "unique receipt enriches session prefix and raw JSON");
            metadata.Observe(new("codex", json, now), hook with { SessionId = "other" }); metadata.Capture(new[] { resultWithHook with { } }, now.AddMilliseconds(20));
            Check(metadata.Snapshot().Last().Receipt == null, "ambiguous receipt never guesses session or JSON");
            // Native WPF viewport, synthetic wheel stream, and scrolling. No mouse hook or plugin calls.
            var stress = new EventLogViewModel(); stress.SetVisible(true);
            var page = new EventLogPage { DataContext = stress };
            var frame = new Frame { Content = page, NavigationUIVisibility = System.Windows.Navigation.NavigationUIVisibility.Hidden };
            var window = new Window { Content = frame, Width = 1280, Height = 800, Left = -30000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
            window.Show(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout();
            var grid = Tree(page).OfType<DataGrid>().Single(); var timings = new List<double>();
            stress.Buffer.Capture(Enumerable.Range(0, 500).Select(i => E(i, null, "ducked")).Reverse().ToArray(), now);
            stress.Flush(force: true); window.UpdateLayout();
            grid.ScrollIntoView(stress.Rows[250]); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout();
            int realized = Tree(grid).OfType<DataGridRow>().Count();
            Check(realized < 100 && stress.Rows.Length == 500, $"virtual viewport realizes {realized} of 500 rows");
            var detail = (FrameworkElement)page.FindName("DetailPanel");
            stress.Selected = stress.Rows[0]; window.UpdateLayout();
            Check(detail.Visibility == Visibility.Visible && Grid.GetColumn(detail) == 2 && Math.Abs(detail.ActualWidth - 320) < 1, "selected detail is 320px on the right");
            window.Width = 900; window.UpdateLayout();
            Check(Grid.GetRow(detail) == 2 && Grid.GetColumn(detail) == 0, "narrow detail moves below list");
            stress.Selected = null; window.Width = 1280; window.UpdateLayout();
            Check(detail.Visibility == Visibility.Collapsed, "no selection leaves full viewport for list");
            for (int batch = 0; batch < 120; batch++)
            {
                var watch = Stopwatch.StartNew();
                stress.Buffer.Capture(Enumerable.Range(batch * 128, 128).Select(i => E(i, null, "ducked") with { Event = "WheelDown", Waveform = "subtle_collision" }).Reverse().ToArray(), now.AddMilliseconds(batch * 250));
                stress.Flush(force: true); window.UpdateLayout();
                if (stress.Rows.Length > 0) grid.ScrollIntoView(stress.Rows[(batch * 17) % stress.Rows.Length]);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); timings.Add(watch.Elapsed.TotalMilliseconds);
            }
            Check(grid.Columns.Count == 6 && grid.RowHeight == 40 && VirtualizingPanel.GetIsVirtualizing(grid) && VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling && VirtualizingPanel.GetScrollUnit(grid) == ScrollUnit.Pixel, "six columns / 40px / recycling / pixel scrolling");
            Check(stress.Rows.Length == 1 && stress.Rows[0].Count == 500, "rapid wheel results consolidate without overflowing display buffer");
            timings.Sort(); double p95 = timings[(int)(timings.Count * .95)];
            Console.WriteLine($"DIAGNOSTICS STRESS 15360 wheel results, 120 batched renders+scrolls; p95={p95:F1}ms max={timings.Max():F1}ms realized={realized}");
            Check(p95 < 250, "fast synthetic wheel display remains within 250ms batch budget");
            window.Close();
        }
        finally { System.IO.Directory.Delete(folder, true); }
    }
}
