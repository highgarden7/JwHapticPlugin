using System;
using System.Collections.ObjectModel;
using System.Linq;
using JwHapticMapper.Config;
namespace JwHapticMapper.UI.ViewModels;

public sealed record RuleGroup(string Name, RuleViewModel[] Rules);
public sealed class RulesViewModel : ObservableObject
{
    public EditorWorkspace Editor { get; }
    public ObservableCollection<ProfileViewModel> Profiles { get; } = new();
    private ProfileViewModel? _selected;
    private bool _menuOpen;
    private string _foreground = "";
    public ProfileViewModel? SelectedProfile { get => _selected; set { if (Set(ref _selected, value)) { MenuOpen = false; Regroup(); } } }
    public bool MenuOpen { get => _menuOpen; set => Set(ref _menuOpen, value); }
    public string Foreground { get => _foreground; set => Set(ref _foreground, value); }
    public RuleGroup[] Groups => SelectedProfile == null ? Array.Empty<RuleGroup>() : new[] { "클릭", "휠", "제스처", "에이전트" }.Select(n => new RuleGroup(n, SelectedProfile.Rules.Where(r => r.Group == n).ToArray())).Where(g => g.Rules.Length > 0).ToArray();
    public RelayCommand SelectProfileCommand { get; }
    public RelayCommand AddProfileCommand { get; }
    public RelayCommand CaptureCommand { get; }
    public RelayCommand DeleteProfileCommand { get; }
    public RelayCommand MenuCommand { get; }
    public RelayCommand AddRuleCommand { get; }
    public RulesViewModel(EditorWorkspace editor)
    {
        Editor = editor; SelectProfileCommand = new(p => SelectedProfile = p as ProfileViewModel);
        AddProfileCommand = new(() => Add("")); CaptureCommand = new(() => { if (Foreground.Length == 0) { editor.Message = "먼저 대상 앱으로 전환하세요."; return; } var p = Profiles.FirstOrDefault(p => p.Processes.Split(',').Any(n => n.Trim().Equals(Foreground, StringComparison.OrdinalIgnoreCase))); if (p != null) SelectedProfile = p; else Add(Foreground); });
        DeleteProfileCommand = new(() => { if (SelectedProfile?.CanEdit != true) { editor.Message = "Default 프로필은 삭제할 수 없습니다."; return; } Profiles.Remove(SelectedProfile); SelectedProfile = Profiles[0]; editor.MarkDirty(); });
        MenuCommand = new(() => MenuOpen = !MenuOpen);
        AddRuleCommand = new(() => { if (SelectedProfile == null) return; var rule = new RuleViewModel(editor, new Rule()); SelectedProfile.Rules.Add(rule); rule.Expanded = true; });
    }
    private void Add(string process)
    {
        string stem = process.Length == 0 ? "새 프로필" : process, name = stem;
        for (int i = 2; Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); i++) name = stem + " " + i;
        var profile = new ProfileViewModel(Editor, new Profile { Name = name, Match = new() { ProcessNames = process.Length == 0 ? new() : new() { process } } });
        Profiles.Add(profile); SelectedProfile = profile; MenuOpen = true; Editor.MarkDirty();
    }
    public void Load(AppConfig config) { Profiles.Clear(); foreach (var p in config.Profiles) Profiles.Add(new(Editor, p)); SelectedProfile = Profiles.First(p => !p.CanEdit); Regroup(); }
    public void Regroup() => Raise(nameof(Groups));
    public void Expand(RuleViewModel selected) { foreach (var p in Profiles) foreach (var r in p.Rules) if (r != selected) r.Expanded = false; }
}
