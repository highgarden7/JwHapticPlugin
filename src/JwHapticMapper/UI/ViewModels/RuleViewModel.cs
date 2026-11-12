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
        TriggerType.DoubleClick => "더블클릭", TriggerType.LongPress => "길게 누르기", TriggerType.DragStart => "드래그 시작", _ => "드래그 끝"
    };
    public static string Name(string type) => Enum.TryParse<TriggerType>(type, out var parsed) ? Name(parsed) : type == "WheelStop" ? "스크롤 멈춤" : type == "Preview" ? "미리느끼기" : type;
    public static SymbolRegular Icon(TriggerType type) => type switch { TriggerType.WheelUp => SymbolRegular.ArrowUp24, TriggerType.WheelDown => SymbolRegular.ArrowDown24, _ => SymbolRegular.Cursor24 };
}
public sealed class RuleViewModel : ObservableObject
{
    private readonly EditorWorkspace _owner;
    private TriggerType _type; private bool _ctrl, _shift, _alt, _enabled, _expanded;
    private string _actionType = "Waveform", _waveform = "subtle_collision", _interval = "30";
    public ObservableCollection<SequenceStep> Steps { get; } = new();
    public ObservableCollection<string> Waveforms => _owner.Waveforms;
    public TriggerType[] TriggerTypes { get; } = Enum.GetValues<TriggerType>();
    public ActionOption[] ActionTypes { get; } = { new("Waveform", "웨이브폼"), new("Sequence", "시퀀스") };
    public TriggerType Type { get => _type; set { if (Set(ref _type, value)) Changed(true); } }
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
    public string Summary => IsSequence ? $"시퀀스 · {Steps.Count}단계" : $"최소 간격 {Interval} ms";
    public string ActionSummary => IsSequence ? string.Join(" → ", Steps.Select(s => s.Waveform ?? $"{s.DelayMs}ms")) : Waveform;
    public bool IsWheel => Type is TriggerType.WheelUp or TriggerType.WheelDown;
    public string WheelSummary => $"느림 → {Waveform}   ·   멈춤 → {_owner.Settings.EndWaveformSummary}";
    public string Group => IsWheel ? "휠" : Type >= TriggerType.DoubleClick ? "제스처" : "클릭";
    public SymbolRegular Icon => InputLabels.Icon(Type);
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
        _owner.MarkDirty(); Raise(nameof(Label)); Raise(nameof(Summary)); Raise(nameof(ActionSummary)); Raise(nameof(Icon)); Raise(nameof(IsWheel)); Raise(nameof(WheelSummary));
        if (regroup) _owner.Rules.Regroup();
    }
    public Rule ToRule()
    {
        if (!int.TryParse(Interval, out int interval)) throw new ArgumentException("최소 간격은 정수로 입력하세요.");
        var mods = new System.Collections.Generic.List<Modifier>(); if (Ctrl) mods.Add(Modifier.Ctrl); if (Shift) mods.Add(Modifier.Shift); if (Alt) mods.Add(Modifier.Alt);
        return new() { Trigger = new() { Type = Type, Modifiers = mods }, Action = IsSequence ? new() { Sequence = Steps.Select(AppConfig.Clone).ToList() } : new() { Waveform = Waveform }, Enabled = Enabled, MinIntervalMs = interval };
    }
}
public sealed record ActionOption(string Code, string Name);
