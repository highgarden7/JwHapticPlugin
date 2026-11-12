using System;
using System.Threading.Tasks;
using JwHapticMapper.Config;
using JwHapticMapper.Haptics;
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
    public ShellViewModel(HapticDispatcher dispatcher, Action<bool> toggle, Func<Task<bool>> reconnect, Action waveforms)
    {
        _dispatcher = dispatcher; _applied = dispatcher.ConfigSnapshot(); Editor = new(dispatcher, reconnect); Home = new(Editor, toggle, waveforms); Waveforms = new(Editor);
        Editor.Applied += () => _applied = dispatcher.ConfigSnapshot();
    }
    public void Reload() { _applied = _dispatcher.ConfigSnapshot(); Editor.Reload(); }
    public void Refresh()
    {
        var status = _dispatcher.Snapshot(); Editor.RefreshWaveforms(_dispatcher.Waveforms);
        Rules.Foreground = status.Process;
        Home.Update(status, _dispatcher.Enabled, _applied); EventLog.Update(status.Recent);
    }
}
