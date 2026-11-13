using System;
using System.Collections.ObjectModel;
using System.Linq;
using JwHapticMapper.Config;
using Wpf.Ui.Controls;
namespace JwHapticMapper.UI.ViewModels;

public static class InputLabels
{
    public static string Name(TriggerType type) => type switch
    {
        TriggerType.LeftDown => "왼쪽 클릭 · 누름", TriggerType.LeftUp => "왼쪽 클릭 · 뗌", TriggerType.RightDown => "오른쪽 클릭 · 누름", TriggerType.RightUp => "오른쪽 클릭 · 뗌",
        TriggerType.MiddleDown => "가운데 클릭", TriggerType.X1Down => "뒤로 버튼", TriggerType.X2Down => "앞으로 버튼", TriggerType.WheelUp => "휠 위로", TriggerType.WheelDown => "휠 아래로",
        TriggerType.DoubleClick => "더블클릭", TriggerType.LongPress => "길게 누르기", TriggerType.DragStart => "드래그 시작", TriggerType.DragEnd => "드래그 끝",
        TriggerType.AgentDone => "응답 종료", TriggerType.AgentQuestion => "질문", TriggerType.AgentApproval => "승인 대기", TriggerType.AgentIdle => "입력 대기", _ => "서브에이전트 완료"
    };
    public static string Name(string type) => Enum.TryParse<TriggerType>(type, out var parsed) ? Name(parsed) : type == "WheelStop" ? "스크롤 멈춤" : type == "Preview" ? "미리느끼기" : type;
    public static InputIcon Icon(TriggerType type) => type switch
    {
        TriggerType.WheelUp => new(SymbolRegular.ArrowUp24), TriggerType.WheelDown => new(SymbolRegular.ArrowDown24),
        TriggerType.DoubleClick => new(SymbolRegular.TapDouble24), TriggerType.LongPress => new(SymbolRegular.Timer24),
        TriggerType.DragStart => new(SymbolRegular.Drag24), TriggerType.DragEnd => new(SymbolRegular.CheckmarkCircle24),
        TriggerType.AgentDone => new(SymbolRegular.Bot24, Badge: SymbolRegular.Checkmark24), TriggerType.AgentQuestion => new(SymbolRegular.Bot24, Badge: SymbolRegular.QuestionCircle24),
        TriggerType.AgentApproval => new(SymbolRegular.Bot24, Badge: SymbolRegular.ShieldCheckmark24), TriggerType.AgentIdle => new(SymbolRegular.Bot24, Badge: SymbolRegular.Timer24), TriggerType.AgentSubagentDone => new(SymbolRegular.Bot24, Badge: SymbolRegular.People24),
        _ => new(SymbolRegular.CursorClick24, "\uE962") // Fluent font Mouse glyph, absent from WPF-UI's SymbolRegular enum.
    };
    public static InputIcon Icon(string type) => Enum.TryParse<TriggerType>(type, out var parsed) ? Icon(parsed) : new(type == "WheelStop" ? SymbolRegular.ArrowSort24 : SymbolRegular.Pulse24);
}
public sealed record InputIcon(SymbolRegular Symbol, string? Glyph = null, SymbolRegular? Badge = null) { public bool IsFontIcon => Glyph != null; public bool HasBadge => Badge.HasValue; public SymbolRegular BadgeSymbol => Badge ?? SymbolRegular.Info24; }
public sealed record SequenceMiniChip(string Text, string Full);
public sealed class RuleViewModel : ObservableObject
{
    private readonly EditorWorkspace _owner;
    private TriggerType _type; private bool _ctrl, _shift, _alt, _enabled, _expanded;
    private AgentSource _source;
    private bool _ignoreForeground;
    private string _actionType = "Waveform", _waveform = "subtle_collision", _interval = "30";
    public ObservableCollection<SequenceStep> Steps { get; } = new();
    public ObservableCollection<string> Waveforms => _owner.Waveforms;
    public TriggerType[] TriggerTypes => Enum.GetValues<TriggerType>().Where(t => _owner.Rules.SelectedProfile?.CanEdit != true || t < TriggerType.AgentDone).ToArray();
    public ActionOption[] ActionTypes { get; } = { new("Waveform", "웨이브폼"), new("Sequence", "시퀀스") };
    public TriggerType Type { get => _type; set { if (Set(ref _type, value)) { if (IsAgent) { Ctrl = Shift = Alt = false; } Changed(true); Raise(nameof(IsAgent)); Raise(nameof(IsMouse)); } } }
    public bool IsAgent => Type >= TriggerType.AgentDone;
    public bool IsMouse => !IsAgent;
    public AgentSource Source { get => _source; set { if (Set(ref _source, value)) Changed(); } }
    public bool IgnoreWhenForeground { get => _ignoreForeground; set { if (Set(ref _ignoreForeground, value)) Changed(); } }
    public SourceOption[] SourceOptions { get; } = { new(AgentSource.any, "Claude · Codex"), new(AgentSource.claude, "Claude만"), new(AgentSource.codex, "Codex만") };
    public string SourceLabel => SourceOptions.Single(o => o.Source == Source).Name;
    public bool Ctrl { get => _ctrl; set { if (Set(ref _ctrl, value)) Changed(); } }
    public bool Shift { get => _shift; set { if (Set(ref _shift, value)) Changed(); } }
    public bool Alt { get => _alt; set { if (Set(ref _alt, value)) Changed(); } }
    public bool Enabled { get => _enabled; set { if (Set(ref _enabled, value)) Changed(); } }
    public string ActionType { get => _actionType; set { if (Set(ref _actionType, value)) { Changed(); Raise(nameof(IsSequence)); } } }
    public bool IsSequence => ActionType == "Sequence";
    public string Waveform { get => _waveform; set { if (value != null && Set(ref _waveform, value)) Changed(); } }
    public string Interval { get => _interval; set { if (Set(ref _interval, value)) { Changed(); Raise(nameof(IntervalMaximum)); } } }
    public double IntervalMaximum => int.TryParse(Interval, out int value) ? Math.Clamp(value, 1000, 60000) : 1000;
    public bool Expanded { get => _expanded; set { if (Set(ref _expanded, value) && value) _owner.Rules.Expand(this); } }
    public string Label => string.Join(" + ", new[] { Ctrl ? "Ctrl" : null, Shift ? "Shift" : null, Alt ? "Alt" : null, InputLabels.Name(Type) }.Where(s => s != null));
    public string Summary => IsAgent ? SourceLabel + (IgnoreWhenForeground ? " · 포그라운드면 무시" : "") : $"최소 간격 {Interval} ms";
    public string ActionSummary => IsSequence ? string.Join(" → ", Steps.Select(s => s.Waveform ?? $"{s.DelayMs}ms")) : Waveform;
    public bool IsWheel => Type is TriggerType.WheelUp or TriggerType.WheelDown;
    public string WheelSummary => $"느림 → {Waveform}   ·   멈춤 → {_owner.Settings.EndWaveformSummary}";
    public string Group => IsAgent ? "에이전트" : IsWheel ? "휠" : Type >= TriggerType.DoubleClick ? "제스처" : "클릭";
    public InputIcon Icon => InputLabels.Icon(Type);
    public SequenceMiniChip[] MiniSteps => Steps.Take(4).Select(s => new SequenceMiniChip(s.Waveform is string waveform ? ShortWaveform(waveform) : $"{s.DelayMs}ms", s.Description)).Concat(Steps.Count > 4 ? new[] { new SequenceMiniChip($"+{Steps.Count - 4}", $"추가 {Steps.Count - 4}단계") } : Array.Empty<SequenceMiniChip>()).ToArray();
    private static string ShortWaveform(string name) { string prefix = name.Split('_')[0]; return prefix.Length > 6 ? prefix[..6] : prefix; }
    public string AddWaveform { get; set; } = "subtle_collision";
    public string AddDelay { get; set; } = "80";
    public SequenceStep? SelectedStep { get; set; }
    public RelayCommand ExpandCommand { get; }
    public AsyncCommand TestCommand { get; }
    public RelayCommand AddWaveCommand { get; }
    public RelayCommand AddDelayCommand { get; }
    public RelayCommand RemoveStepCommand { get; }
    public RelayCommand UpCommand { get; }
    public RelayCommand DownCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RuleViewModel(EditorWorkspace owner, Rule rule)
    {
        _owner = owner; _type = rule.Trigger.Type; _ctrl = rule.Trigger.Modifiers.Contains(Modifier.Ctrl); _shift = rule.Trigger.Modifiers.Contains(Modifier.Shift); _alt = rule.Trigger.Modifiers.Contains(Modifier.Alt);
        _enabled = rule.Enabled; _interval = rule.MinIntervalMs.ToString(); _waveform = rule.Action.Waveform ?? "subtle_collision"; _actionType = rule.Action.Sequence == null ? "Waveform" : "Sequence";
        _source = rule.Trigger.Source; _ignoreForeground = rule.Trigger.IgnoreWhenForeground;
        foreach (var s in rule.Action.Sequence ?? new()) Steps.Add(AppConfig.Clone(s));
        Steps.CollectionChanged += (_, _) => { Changed(); Raise(nameof(Timeline)); };
        ExpandCommand = new(() => Expanded = !Expanded);
        TestCommand = new(async _ => await owner.Preview(ToRule().Action), owner.Error);
        AddWaveCommand = new(() => Steps.Add(new() { Waveform = AddWaveform }));
        AddDelayCommand = new(() => { if (int.TryParse(AddDelay, out int delay) && delay >= 0) Steps.Add(new() { DelayMs = delay }); else owner.Message = "지연은 0 이상의 정수로 입력하세요."; });
        RemoveStepCommand = new(() => { if (SelectedStep != null) Steps.Remove(SelectedStep); });
        UpCommand = new(() => Move(-1)); DownCommand = new(() => Move(1));
        DeleteCommand = new(() => owner.Rules.SelectedProfile?.Rules.Remove(this));
    }
    public double[] Timeline => Steps.Select(s => s.DelayMs is int delay ? Math.Clamp(delay / 10.0, 8, 100) : 24).ToArray();
    private void Move(int delta) { if (SelectedStep == null) return; int i = Steps.IndexOf(SelectedStep); if (i + delta >= 0 && i + delta < Steps.Count) Steps.Move(i, i + delta); }
    private void Changed(bool regroup = false)
    {
        _owner.MarkDirty(); Raise(nameof(Label)); Raise(nameof(Summary)); Raise(nameof(ActionSummary)); Raise(nameof(Icon)); Raise(nameof(IsWheel)); Raise(nameof(WheelSummary)); Raise(nameof(MiniSteps));
        if (regroup) _owner.Rules.Regroup();
    }
    public Rule ToRule()
    {
        if (!int.TryParse(Interval, out int interval)) throw new ArgumentException("최소 간격은 정수로 입력하세요.");
        var mods = new System.Collections.Generic.List<Modifier>(); if (Ctrl) mods.Add(Modifier.Ctrl); if (Shift) mods.Add(Modifier.Shift); if (Alt) mods.Add(Modifier.Alt);
        return new() { Trigger = new() { Type = Type, Modifiers = mods, Source = Source, IgnoreWhenForeground = IgnoreWhenForeground }, Action = IsSequence ? new() { Sequence = Steps.Select(AppConfig.Clone).ToList() } : new() { Waveform = Waveform }, Enabled = Enabled, MinIntervalMs = interval };
    }
}
public sealed record ActionOption(string Code, string Name);
public sealed record SourceOption(AgentSource Source, string Name);
