using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using JwHapticMapper.Config;
using JwHapticMapper.Haptics;
namespace JwHapticMapper.UI.ViewModels;

public sealed class EditorWorkspace : ObservableObject
{
    private readonly HapticDispatcher _dispatcher;
    private bool _dirty, _loading;
    private string _baseline = "";
    public event Action? Applied;
    private string _message = "";
    public ObservableCollection<string> Waveforms { get; } = new();
    public RulesViewModel Rules { get; }
    public SettingsViewModel Settings { get; }
    public AgentMappingEditorViewModel AgentMappings { get; }
    public bool Dirty { get => _dirty; private set { if (Set(ref _dirty, value)) SaveCommand.Refresh(); } }
    public string Message { get => _message; set => Set(ref _message, value); }
    public RelayCommand SaveCommand { get; }
    public RelayCommand RevertCommand { get; }
    public EditorWorkspace(HapticDispatcher dispatcher, Func<Task<bool>> reconnect)
    {
        _dispatcher = dispatcher;
        SaveCommand = new(Save, () => Dirty); RevertCommand = new(Reload);
        Rules = new(this); Settings = new(this, reconnect); AgentMappings = new(this); Reload();
    }
    private AppConfig Compose()
    {
        var config = new AppConfig { Enabled = _dispatcher.Enabled, Profiles = Rules.Profiles.Select(p => p.ToProfile()).ToList(), AgentMappings = AgentMappings.ToMappings() };
        Settings.Apply(config); return config;
    }
    private static string Fingerprint(AppConfig config) { var copy = AppConfig.Clone(config); copy.Enabled = true; return JsonSerializer.Serialize(copy, AppConfig.Options); }
    public void MarkDirty()
    {
        if (_loading) return;
        try { Dirty = Fingerprint(Compose()) != _baseline; } catch { Dirty = true; }
        Message = Dirty ? "저장되지 않은 변경사항" : "";
    }
    public void Error(Exception ex) { AppLog.Write("UI operation rejected", ex); Message = ex.Message; }
    public async Task Preview(HapticAction action)
    {
        AppConfig.ValidateAction(action, int.Parse(Settings.SequenceMax), Waveforms);
        await _dispatcher.PreviewAsync(action); Message = "미리느끼기 요청됨 · 햅틱 off / 전체화면 정지 중에는 재생하지 않습니다.";
    }
    public void Reload()
    {
        _loading = true;
        var config = _dispatcher.ConfigSnapshot(); Rules.Load(config); Settings.Load(config); AgentMappings.Load(config.AgentMappings);
        _baseline = Fingerprint(Compose()); _loading = false; Dirty = false; Message = ""; Applied?.Invoke();
    }
    private void Save()
    {
        try
        {
            var config = Compose(); config.Validate(Waveforms); config.Save(); _dispatcher.Apply(config);
            _baseline = Fingerprint(config); Dirty = false; Message = "변경사항을 저장했습니다."; Applied?.Invoke();
        }
        catch (Exception ex) { Error(ex); }
    }
    public void RefreshWaveforms(string[] names)
    { if (!Waveforms.SequenceEqual(names)) { Waveforms.Clear(); foreach (var n in names) Waveforms.Add(n); } }
}
public sealed class ProfileViewModel : ObservableObject
{
    private readonly EditorWorkspace _owner;
    private readonly Profile _source;
    private string _name, _processes;
    private bool _inherit;
    public ProfileViewModel(EditorWorkspace owner, Profile source)
    {
        _owner = owner; _source = AppConfig.Clone(source); _name = source.Name; _processes = string.Join(", ", source.Match?.ProcessNames ?? new()); _inherit = source.InheritDefault;
        Rules = new(source.Rules.Select(r => new RuleViewModel(owner, r))); Rules.CollectionChanged += (_, _) => { owner.MarkDirty(); owner.Rules.Regroup(); };
    }
    public string Name { get => _name; set { if (Set(ref _name, value)) _owner.MarkDirty(); } }
    public string Processes { get => _processes; set { if (Set(ref _processes, value)) _owner.MarkDirty(); } }
    public bool Inherit { get => _inherit; set { if (Set(ref _inherit, value)) _owner.MarkDirty(); } }
    public bool CanEdit => _source.Match != null;
    public ObservableCollection<RuleViewModel> Rules { get; }
    public Profile ToProfile()
    {
        var profile = AppConfig.Clone(_source); profile.Name = Name.Trim(); profile.InheritDefault = Inherit;
        if (profile.Match != null) profile.Match.ProcessNames = Processes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        profile.Rules = Rules.Select(r => r.ToRule()).ToList(); return profile;
    }
}
