using System;
using System.Threading.Tasks;
using JwHapticMapper.Config;
using JwHapticMapper.Haptics;
using JwHapticMapper.Agents;
namespace JwHapticMapper.UI.ViewModels;

public sealed class ShellViewModel
{
    private readonly HapticDispatcher _dispatcher;
    private AppConfig _applied;
    public EditorWorkspace Editor { get; }
    public HomeViewModel Home { get; }
    public RulesViewModel Rules => Editor.Rules;
    public SettingsViewModel Settings => Editor.Settings;
    public WaveformsViewModel Waveforms { get; }
    public EventLogViewModel EventLog { get; }
    private readonly Action? _openLog;
    public void OpenLog(string? source = null) { if (source != null) EventLog.OpenSource(source); _openLog?.Invoke(); }
    public void CaptureDiagnostics() { EventLog.Buffer.Capture(_dispatcher.Snapshot().Recent); EventLog.Flush(); }
    public IntegrationsViewModel Integrations { get; }
    public ShellViewModel(HapticDispatcher dispatcher, Action<bool> toggle, Func<Task<bool>> reconnect, Action waveforms, AgentHttpServer? server = null, Func<HookChangePlan, bool>? confirm = null, Func<AgentTestRequest, Task>? sendTest = null, Action? eventLog = null, DiagnosticsBuffer? diagnostics = null, string? diagnosticStatePath = null)
    {
        _dispatcher = dispatcher; _openLog = eventLog; EventLog = new(diagnostics, diagnosticStatePath); _applied = dispatcher.ConfigSnapshot(); Editor = new(dispatcher, reconnect); Home = new(Editor, toggle, waveforms, () => OpenLog()); Editor.Settings.OpenLogCommand = new(() => OpenLog()); Waveforms = new(Editor);
        Home.ClearRemindersCommand = new(dispatcher.ClearReminders);
        Editor.Applied += () => _applied = dispatcher.ConfigSnapshot();
        Integrations = new(Editor, server, confirm ?? (_ => false), sendTest ?? (_ => Task.CompletedTask), source => OpenLog(source), () => dispatcher.MouseIdleSeconds);
    }
    public void Reload() { _applied = _dispatcher.ConfigSnapshot(); Editor.Reload(); }
    public void Refresh()
    {
        var status = _dispatcher.Snapshot(); Editor.RefreshWaveforms(_dispatcher.Waveforms);
        Rules.Foreground = status.Process;
        Home.Update(status, _dispatcher.Enabled, _applied);
        Integrations.Refresh(_applied.Agents.CodexQuestionDetection);
        foreach (var source in Integrations.Sources) source.RefreshRecent(EventLog.Buffer.Snapshot());
    }
}
