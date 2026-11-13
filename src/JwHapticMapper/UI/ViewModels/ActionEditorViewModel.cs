using System;
using System.Collections.ObjectModel;
using System.Linq;
using JwHapticMapper.Config;
namespace JwHapticMapper.UI.ViewModels;

public sealed class ActionEditorViewModel : ObservableObject
{
    private readonly Action _changed;
    private string _kind, _waveform;
    public ObservableCollection<string> Waveforms { get; }
    public ObservableCollection<SequenceStep> Steps { get; } = new();
    public ActionOption[] ActionTypes { get; } = { new("Waveform", "웨이브폼"), new("Sequence", "시퀀스") };
    public string ActionType { get => _kind; set { if (Set(ref _kind, value)) Changed(); } }
    public string Waveform { get => _waveform; set { if (value != null && Set(ref _waveform, value)) Changed(); } }
    public bool IsSequence => ActionType == "Sequence";
    public bool IsWaveform => !IsSequence;
    public string Summary => IsSequence ? string.Join(" → ", Steps.Select(s => s.Description)) : Waveform;
    public SequenceMiniChip[] MiniSteps => Steps.Take(4).Select(s => new SequenceMiniChip(s.Waveform is string waveform ? Short(waveform) : $"{s.DelayMs}ms", s.Description)).Concat(Steps.Count > 4 ? new[] { new SequenceMiniChip($"+{Steps.Count - 4}", "추가 단계") } : Array.Empty<SequenceMiniChip>()).ToArray();
    private static string Short(string value) { var prefix = value.Split('_')[0]; return prefix.Length > 6 ? prefix[..6] : prefix; }
    public double[] Timeline => Steps.Select(s => s.DelayMs is int delay ? Math.Clamp(delay / 10.0, 8, 100) : 24).ToArray();
    public string AddWaveform { get; set; } = "subtle_collision";
    public string AddDelay { get; set; } = "80";
    public SequenceStep? SelectedStep { get; set; }
    public RelayCommand AddWaveCommand { get; }
    public RelayCommand AddDelayCommand { get; }
    public RelayCommand RemoveStepCommand { get; }
    public RelayCommand UpCommand { get; }
    public RelayCommand DownCommand { get; }
    public ActionEditorViewModel(ObservableCollection<string> waveforms, HapticAction action, Action changed, Action<Exception> error)
    {
        Waveforms = waveforms; _changed = changed; _kind = action.Sequence == null ? "Waveform" : "Sequence"; _waveform = action.Waveform ?? "subtle_collision";
        foreach (var step in action.Sequence ?? new()) Steps.Add(AppConfig.Clone(step));
        Steps.CollectionChanged += (_, _) => Changed();
        AddWaveCommand = new(() => Steps.Add(new() { Waveform = AddWaveform }));
        AddDelayCommand = new(() => { if (int.TryParse(AddDelay, out int delay) && delay >= 0) Steps.Add(new() { DelayMs = delay }); else error(new ArgumentException("지연은 0 이상의 정수로 입력하세요.")); });
        RemoveStepCommand = new(() => { if (SelectedStep != null) Steps.Remove(SelectedStep); });
        UpCommand = new(() => Move(-1)); DownCommand = new(() => Move(1));
    }
    private void Move(int delta) { if (SelectedStep == null) return; int index = Steps.IndexOf(SelectedStep); if (index + delta >= 0 && index + delta < Steps.Count) Steps.Move(index, index + delta); }
    private void Changed() { foreach (string name in new[] { nameof(IsSequence), nameof(IsWaveform), nameof(Summary), nameof(MiniSteps), nameof(Timeline) }) Raise(name); _changed(); }
    public HapticAction ToAction() => IsSequence ? new() { Sequence = Steps.Select(AppConfig.Clone).ToList() } : new() { Waveform = Waveform };
}
