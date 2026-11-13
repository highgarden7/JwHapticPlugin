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
    public EventLogViewModel EventLog { get; } = new();
    public IntegrationsViewModel Integrations { get; }
    public ShellViewModel(HapticDispatcher dispatcher, Action<bool> toggle, Func<Task<bool>> reconnect, Action waveforms, AgentHttpServer? server = null, Func<HookChangePlan, bool>? confirm = null, Func<AgentTestRequest, Task>? sendTest = null, Action? eventLog = null)
    {
        _dispatcher = dispatcher; _applied = dispatcher.ConfigSnapshot(); Editor = new(dispatcher, reconnect); Home = new(Editor, toggle, waveforms, eventLog ?? (() => { })); Waveforms = new(Editor);
        Editor.Applied += () => _applied = dispatcher.ConfigSnapshot();
        Integrations = new(Editor, server, confirm ?? (_ => false), sendTest ?? (_ => Task.CompletedTask));
    }
    public void Reload() { _applied = _dispatcher.ConfigSnapshot(); Editor.Reload(); }
    public void Refresh()
    {
        var status = _dispatcher.Snapshot(); Editor.RefreshWaveforms(_dispatcher.Waveforms);
        Rules.Foreground = status.Process;
        Home.Update(status, _dispatcher.Enabled, _applied); EventLog.Update(status.Recent);
        Integrations.Refresh(_applied.Agents.CodexQuestionDetection);
    }
}
