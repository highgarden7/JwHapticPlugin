using System;
using System.Linq;
using System.Collections.ObjectModel;
using JwHapticMapper.Config;
namespace JwHapticMapper.UI.ViewModels;
public sealed class ReminderOptionsViewModel : ObservableObject
{
    private readonly AgentMappingEditorViewModel _owner;
    private bool _enabled = true, _countTicks = true;
    public bool Enabled { get => _enabled; set { if (Set(ref _enabled, value)) _owner.Changed(); } }
    public bool CountTicks { get => _countTicks; set { if (Set(ref _countTicks, value)) _owner.Changed(); } }
    public ObservableCollection<ReminderEventViewModel> Events { get; } = new();
    private string _IdleSec = "20";
    public string IdleSec { get => _IdleSec; set { if (Set(ref _IdleSec, value)) _owner.Changed(); } }
    private string _ActivateMovePx = "15";
    public string ActivateMovePx { get => _ActivateMovePx; set { if (Set(ref _ActivateMovePx, value)) _owner.Changed(); } }
    private string _ActivateDelayMs = "400";
    public string ActivateDelayMs { get => _ActivateDelayMs; set { if (Set(ref _ActivateDelayMs, value)) _owner.Changed(); } }
    private string _ReactionWindowMs = "2000";
    public string ReactionWindowMs { get => _ReactionWindowMs; set { if (Set(ref _ReactionWindowMs, value)) _owner.Changed(); } }
    private string _MaxPendingMin = "30";
    public string MaxPendingMin { get => _MaxPendingMin; set { if (Set(ref _MaxPendingMin, value)) _owner.Changed(); } }
    private string _StopExpireMin = "10";
    public string StopExpireMin { get => _StopExpireMin; set { if (Set(ref _StopExpireMin, value)) _owner.Changed(); } }
    public ReminderOptionsViewModel(AgentMappingEditorViewModel owner) => _owner = owner;
    public void Load(AgentReminderOptions options)
    {
        _enabled = options.Enabled; _countTicks = options.CountTicks;
        _IdleSec = options.IdleSec.ToString(); Raise(nameof(IdleSec));
        _ActivateMovePx = options.ActivateMovePx.ToString(); Raise(nameof(ActivateMovePx));
        _ActivateDelayMs = options.ActivateDelayMs.ToString(); Raise(nameof(ActivateDelayMs));
        _ReactionWindowMs = options.ReactionWindowMs.ToString(); Raise(nameof(ReactionWindowMs));
        _MaxPendingMin = options.MaxPendingMin.ToString(); Raise(nameof(MaxPendingMin));
        _StopExpireMin = options.StopExpireMin.ToString(); Raise(nameof(StopExpireMin));
        Raise(nameof(Enabled)); Raise(nameof(CountTicks)); Events.Clear();
        foreach (var definition in AgentEventCatalog.Normalized) Events.Add(new(definition.Key, definition.Name, options.Events.TryGetValue(definition.Key, out bool enabled) && enabled, _owner.Changed));
    }
    public AgentReminderOptions ToOptions() => new()
    {
        Enabled = Enabled, CountTicks = CountTicks,
        IdleSec = int.Parse(IdleSec),
        ActivateMovePx = int.Parse(ActivateMovePx),
        ActivateDelayMs = int.Parse(ActivateDelayMs),
        ReactionWindowMs = int.Parse(ReactionWindowMs),
        MaxPendingMin = int.Parse(MaxPendingMin),
        StopExpireMin = int.Parse(StopExpireMin),
        Events = Events.ToDictionary(e => e.Key, e => e.Enabled)
    };
}
public sealed class ReminderEventViewModel : ObservableObject
{
    private bool _enabled; private readonly Action _changed;
    public string Key { get; } public string Name { get; }
    public bool Enabled { get => _enabled; set { if (Set(ref _enabled, value)) _changed(); } }
    public ReminderEventViewModel(string key, string name, bool enabled, Action changed) { Key = key; Name = name; _enabled = enabled; _changed = changed; }
}
