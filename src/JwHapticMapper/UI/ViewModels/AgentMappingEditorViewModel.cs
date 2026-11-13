using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using JwHapticMapper.Agents;
using JwHapticMapper.Config;
using Wpf.Ui.Controls;
namespace JwHapticMapper.UI.ViewModels;

public sealed record MappingModeOption(AgentMappingMode Mode, string Name);
public sealed class AgentMappingEditorViewModel : ObservableObject
{
    public EditorWorkspace Editor { get; }
    public ObservableCollection<AgentMappingRowViewModel> CommonRows { get; } = new();
    public AgentMappingSourceViewModel[] Sources { get; }
    public AgentNotificationOptionsViewModel Options { get; }
    public bool Enabled => true;
    private Dictionary<string, AgentLegacyRuleOptions> _legacy = new();
    private bool _advanced;
    public bool AdvancedExpanded { get => _advanced; set => Set(ref _advanced, value); }
    public RelayCommand ExpandAdvancedCommand { get; }
    public string LegacyNote => _legacy.Values.Any(o => o.SuppressWhenForeground) ? "이전 규칙의 개별 포그라운드 예외를 보존 중입니다. 전체 토글을 변경하면 공통 설정으로 통일합니다." : "";
    public AgentMappingEditorViewModel(EditorWorkspace editor)
    {
        Editor = editor; Sources = new[] { new AgentMappingSourceViewModel("claude", this), new AgentMappingSourceViewModel("codex", this) };
        Options = new(this); ExpandAdvancedCommand = new(() => AdvancedExpanded = !AdvancedExpanded);
    }
    public IEnumerable<AgentMappingRowViewModel> AllRows => CommonRows.Concat(Sources.SelectMany(s => s.Rows.Concat(s.RawRows)));
    public void Load(AgentMappings mappings)
    {
        _legacy = AppConfig.Clone(mappings.Options.RuleOptions); CommonRows.Clear();
        foreach (var definition in AgentEventCatalog.Normalized)
        {
            mappings.Common.TryGetValue(definition.Key, out var action);
            CommonRows.Add(new(this, definition, "common", action, null));
        }
        foreach (var source in Sources)
        {
            source.Rows.Clear(); source.RawRows.Clear();
            foreach (var definition in AgentEventCatalog.Normalized.Concat(AgentEventCatalog.Raw.Where(e => e.Sources.Contains(source.Source) || mappings.For(source.Source).ContainsKey(e.Key))))
            {
                mappings.For(source.Source).TryGetValue(definition.Key, out var entry);
                (definition.IsRaw ? source.RawRows : source.Rows).Add(new(this, definition, source.Source, null, entry));
            }
        }
        Options.Load(mappings.Options); Raise(nameof(LegacyNote));
    }
    public AgentMappings ToMappings() => new()
    {
        Common = CommonRows.ToDictionary(r => r.Key, r => r.Enabled ? r.Pattern.ToAction() : null),
        Claude = Entries(Sources[0]), Codex = Entries(Sources[1]), Options = Options.ToOptions(AppConfig.Clone(_legacy))
    };
    private static Dictionary<string, AgentMappingEntry> Entries(AgentMappingSourceViewModel source) => source.Rows.Concat(source.RawRows).Where(r => r.ShouldPersist).ToDictionary(r => r.Key, r => r.ToEntry());
    public void Changed()
    {
        Editor.MarkDirty(); foreach (var row in AllRows) { row.Raise(nameof(row.Summary)); row.Raise(nameof(row.CanTest)); }
    }
    public void ResetLegacySuppression() { foreach (var option in _legacy.Values) option.SuppressWhenForeground = false; Raise(nameof(LegacyNote)); }
    public void Expand(AgentMappingRowViewModel selected) { foreach (var row in AllRows) if (row != selected) row.Expanded = false; }
}
public sealed class AgentMappingSourceViewModel : ObservableObject
{
    public string Source { get; }
    public string Name => Source == "claude" ? "Claude Code" : "Codex";
    public ObservableCollection<AgentMappingRowViewModel> Rows { get; } = new();
    public ObservableCollection<AgentMappingRowViewModel> RawRows { get; } = new();
    private string _cwd = Environment.CurrentDirectory, _testKey = "stop";
    public string TestCwd { get => _cwd; set => Set(ref _cwd, value); }
    public string TestEventKey { get => _testKey; set => Set(ref _testKey, value); }
    public AgentEventDefinition[] TestEvents => AgentEventCatalog.All.Where(e => e.Supports(Source)).ToArray();
    public AgentMappingSourceViewModel(string source, AgentMappingEditorViewModel owner) { Source = source; }
}
public sealed class AgentMappingRowViewModel : ObservableObject
{
    private readonly AgentMappingEditorViewModel _owner;
    private readonly bool _explicit;
    private bool _hasAction, _enabled, _expanded;
    private AgentMappingMode _mode;
    public AgentEventDefinition Definition { get; }
    public string Source { get; }
    public string Key => Definition.Key;
    public string Name => Definition.Name;
    public bool IsCommon => Source == "common";
    public bool IsRaw => Definition.IsRaw;
    public bool IsAgentNormalized => !IsCommon && !IsRaw;
    public bool Supported => IsCommon || Definition.Supports(Source);
    public string Description => Supported ? Definition.Description : Definition.Restriction.Length > 0 ? Definition.Restriction : Source == "codex" && Key == "subagentStop" ? "정규화 미지원 · 고급 원본 SubagentStop에서 지정" : "이 에이전트는 지원 안 함";
    public ActionEditorViewModel Pattern { get; }
    public ObservableCollection<AgentConditionViewModel> Conditions { get; } = new();
    public bool HasConditions => !IsCommon && Supported;
    public bool Expanded { get => _expanded; set { if (Set(ref _expanded, value) && value) _owner.Expand(this); } }
    public bool Enabled { get => IsCommon ? _enabled : Mode != AgentMappingMode.off; set { if (IsCommon) { if (Set(ref _enabled, value)) Changed(); } else Mode = value ? AgentMappingMode.custom : AgentMappingMode.off; } }
    public AgentMappingMode Mode { get => _mode; set { if (Set(ref _mode, value)) { if (value == AgentMappingMode.custom) _hasAction = true; Changed(); } } }
    public MappingModeOption[] Modes { get; } = { new(AgentMappingMode.inherit, "공통 따르기"), new(AgentMappingMode.custom, "직접 지정"), new(AgentMappingMode.off, "끄기") };
    public bool IsCustom => IsCommon ? Enabled : Mode == AgentMappingMode.custom;
    public bool CanEditAction => Supported && IsCustom;
    public bool ShowToggle => IsCommon || IsRaw;
    public bool ShowInherited => !IsCustom;
    public System.Windows.CornerRadius Corners
    {
        get
        {
            var rows = IsCommon ? _owner.CommonRows : IsRaw ? _owner.Sources.Single(s => s.Source == Source).RawRows : _owner.Sources.Single(s => s.Source == Source).Rows;
            bool top = (IsCommon || IsRaw) && rows.IndexOf(this) == 0, bottom = rows.IndexOf(this) == rows.Count - 1;
            return new(top ? 12 : 0, top ? 12 : 0, bottom ? 12 : 0, bottom ? 12 : 0);
        }
    }
    public bool ShouldPersist => _explicit || _hasAction || Conditions.Count > 0 || Mode != (IsRaw ? AgentMappingMode.off : AgentMappingMode.inherit);
    public string Summary => IsCommon ? Enabled ? Pattern.Summary : "꺼짐" : Mode == AgentMappingMode.off ? "꺼짐" : Mode == AgentMappingMode.custom ? Pattern.Summary : _owner.CommonRows.FirstOrDefault(r => r.Key == Key) is { Enabled: true } common ? "공통 · " + common.Pattern.Summary : "공통 · 꺼짐";
    public bool CanTest => Supported && (IsCommon ? Enabled : Mode == AgentMappingMode.custom || Mode == AgentMappingMode.inherit && (Conditions.Count > 0 || _owner.CommonRows.Any(r => r.Key == Key && r.Enabled)));
    public InputIcon Icon => IsRaw ? new(SymbolRegular.Bot24) : InputLabels.Icon(Key switch { "approval" => TriggerType.AgentApproval, "question" => TriggerType.AgentQuestion, "stop" => TriggerType.AgentDone, "idle" => TriggerType.AgentIdle, _ => TriggerType.AgentSubagentDone });
    public RelayCommand ExpandCommand { get; }
    public AsyncCommand TestCommand { get; }
    public RelayCommand AddConditionCommand { get; }
    public AgentMappingRowViewModel(AgentMappingEditorViewModel owner, AgentEventDefinition definition, string source, HapticAction? common, AgentMappingEntry? entry)
    {
        _owner = owner; Definition = definition; Source = source; _explicit = entry != null; _enabled = common != null; _hasAction = entry?.Action != null; _mode = entry?.Mode ?? (IsRaw ? AgentMappingMode.off : AgentMappingMode.inherit);
        var fallback = common ?? entry?.Action ?? (owner.CommonRows.FirstOrDefault(r => r.Key == Key) is { Enabled: true } shared ? shared.Pattern.ToAction() : new HapticAction { Waveform = Key == "subagentStop" ? "completed" : "knock" });
        Pattern = new(owner.Editor.Waveforms, fallback, () => { if (!IsCommon) _hasAction = true; Changed(); }, owner.Editor.Error);
        foreach (var condition in entry?.Conditions ?? new()) Conditions.Add(new(this, owner.Editor, condition));
        Conditions.CollectionChanged += (_, _) => Changed();
        ExpandCommand = new(() => Expanded = !Expanded);
        AddConditionCommand = new(() => Conditions.Add(new(this, owner.Editor, new() { Action = Pattern.ToAction() })));
        TestCommand = new(async _ =>
        {
            if (!CanTest) return;
            HapticAction? action = IsCommon ? Pattern.ToAction() : AgentMappingResolver.Resolve(owner.ToMappings(), AgentTestSamples.Event(Source, Key, owner.Sources.Single(s => s.Source == Source).TestCwd)).Action;
            if (action == null) { owner.Editor.Message = "적용할 패턴이 없습니다. 공통 패턴과 프로젝트 조건을 확인하세요."; return; }
            await owner.Editor.Preview(action);
        }, owner.Editor.Error);
    }
    public void Changed()
    {
        foreach (string property in new[] { nameof(Enabled), nameof(IsCustom), nameof(ShowInherited), nameof(CanEditAction), nameof(Summary), nameof(CanTest) }) Raise(property);
        _owner.Changed();
    }
    public AgentMappingEntry ToEntry() => new() { Mode = Mode, Action = _hasAction || Mode == AgentMappingMode.custom ? Pattern.ToAction() : null, Conditions = Conditions.Select(c => c.ToCondition()).ToList() };
}
public sealed class AgentConditionViewModel : ObservableObject
{
    private string _cwd;
    private readonly AgentMappingRowViewModel _row;
    public string CwdContains { get => _cwd; set { if (Set(ref _cwd, value)) _row.Changed(); } }
    public ActionEditorViewModel Pattern { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand UpCommand { get; }
    public RelayCommand DownCommand { get; }
    public AsyncCommand TestCommand { get; }
    public AgentConditionViewModel(AgentMappingRowViewModel row, EditorWorkspace owner, AgentCondition source)
    {
        _row = row; _cwd = source.CwdContains; Pattern = new(owner.Waveforms, source.Action, row.Changed, owner.Error);
        DeleteCommand = new(() => row.Conditions.Remove(this)); UpCommand = new(() => Move(-1)); DownCommand = new(() => Move(1));
        TestCommand = new(async _ => await owner.Preview(Pattern.ToAction()), owner.Error);
    }
    private void Move(int delta) { int index = _row.Conditions.IndexOf(this); if (index + delta >= 0 && index + delta < _row.Conditions.Count) _row.Conditions.Move(index, index + delta); }
    public AgentCondition ToCondition() => new() { CwdContains = CwdContains, Action = Pattern.ToAction() };
}
public sealed class AgentNotificationOptionsViewModel : ObservableObject
{
    private readonly AgentMappingEditorViewModel _owner;
    private bool _suppress, _dedupe = true;
    private string _processes = "", _seconds = "10", _attention = "1500", _question = "3000";
    public bool Suppress { get => _suppress; set { if (Set(ref _suppress, value)) { _owner.ResetLegacySuppression(); _owner.Changed(); } } }
    public bool Dedupe { get => _dedupe; set { if (Set(ref _dedupe, value)) _owner.Changed(); } }
    public string Processes { get => _processes; set { if (Set(ref _processes, value)) _owner.Changed(); } }
    public string ActiveSeconds { get => _seconds; set { if (Set(ref _seconds, value)) _owner.Changed(); } }
    public string AttentionMs { get => _attention; set { if (Set(ref _attention, value)) _owner.Changed(); } }
    public string CodexQuestionMs { get => _question; set { if (Set(ref _question, value)) _owner.Changed(); } }
    public AgentNotificationOptionsViewModel(AgentMappingEditorViewModel owner) => _owner = owner;
    public void Load(AgentMappingOptions options)
    {
        _suppress = options.SuppressWhenForeground.Enabled; _processes = string.Join(", ", options.SuppressWhenForeground.ProcessNames); _seconds = options.SuppressWhenForeground.ActiveInputSeconds.ToString();
        _dedupe = options.Dedupe.Enabled; _attention = options.Dedupe.AttentionMs.ToString(); _question = options.Dedupe.CodexQuestionMs.ToString();
        foreach (string name in new[] { nameof(Suppress), nameof(Processes), nameof(ActiveSeconds), nameof(Dedupe), nameof(AttentionMs), nameof(CodexQuestionMs) }) Raise(name);
    }
    public AgentMappingOptions ToOptions(Dictionary<string, AgentLegacyRuleOptions> legacy) => new()
    {
        SuppressWhenForeground = new() { Enabled = Suppress, ProcessNames = Processes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(), ActiveInputSeconds = int.Parse(ActiveSeconds) },
        Dedupe = new() { Enabled = Dedupe, AttentionMs = int.Parse(AttentionMs), CodexQuestionMs = int.Parse(CodexQuestionMs) }, RuleOptions = legacy
    };
}
