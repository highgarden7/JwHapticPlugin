using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using JwHapticMapper.Config;
namespace JwHapticMapper.UI;

public sealed class RuleEditor
{
    public TriggerType Type { get; set; }
    public bool Ctrl { get; set; }
    public bool Shift { get; set; }
    public bool Alt { get; set; }
    public string ActionType { get; set; } = "Waveform";
    public string Waveform { get; set; } = "subtle_collision";
    public bool Enabled { get; set; } = true;
    public int MinIntervalMs { get; set; } = 30;
    public ObservableCollection<SequenceStep> Steps { get; } = new();
    public static RuleEditor From(Rule r)
    {
        var editor = new RuleEditor { Type = r.Trigger.Type, Ctrl = r.Trigger.Modifiers.Contains(Modifier.Ctrl), Shift = r.Trigger.Modifiers.Contains(Modifier.Shift), Alt = r.Trigger.Modifiers.Contains(Modifier.Alt), ActionType = r.Action.Sequence == null ? "Waveform" : "Sequence", Waveform = r.Action.Waveform ?? "subtle_collision", Enabled = r.Enabled, MinIntervalMs = r.MinIntervalMs };
        foreach (var step in r.Action.Sequence ?? new()) editor.Steps.Add(AppConfig.Clone(step));
        return editor;
    }
    public Rule ToRule()
    {
        var modifiers = new List<Modifier>(); if (Ctrl) modifiers.Add(Modifier.Ctrl); if (Shift) modifiers.Add(Modifier.Shift); if (Alt) modifiers.Add(Modifier.Alt);
        return new Rule { Trigger = new() { Type = Type, Modifiers = modifiers }, Action = ActionType == "Sequence" ? new() { Waveform = null, Sequence = Steps.Select(AppConfig.Clone).ToList() } : new() { Waveform = Waveform }, Enabled = Enabled, MinIntervalMs = MinIntervalMs };
    }
}
