using System;
using System.Collections.Generic;
using System.Linq;
using JwHapticMapper.Haptics;
namespace JwHapticMapper.UI.ViewModels;

public sealed class ResultFilter : ObservableObject
{
    private bool _selected;
    public string Name { get; }
    public bool Selected { get => _selected; set { if (Set(ref _selected, value)) Changed?.Invoke(); } }
    public event Action? Changed;
    public ResultFilter(string name) { Name = name; _selected = name == "sent"; }
}
public sealed class EventLogViewModel : ObservableObject
{
    private EventResult[] _snapshot = Array.Empty<EventResult>();
    private readonly HashSet<EventResult> _cleared = new(ReferenceEqualityComparer.Instance);
    public ResultFilter[] Filters { get; } = new[] { "sent", "throttled", "dropped", "disabled", "error", "ducked" }.Select(n => new ResultFilter(n)).ToArray();
    public EventRow[] Rows => _snapshot.Where(r => !_cleared.Contains(r) && Filters.Any(f => f.Name == r.Result && f.Selected)).Select(r => new EventRow(r)).ToArray();
    public bool Empty => Rows.Length == 0;
    public RelayCommand ClearCommand { get; }
    public EventLogViewModel()
    { foreach (var f in Filters) f.Changed += Refresh; ClearCommand = new(() => { foreach (var r in _snapshot) _cleared.Add(r); Refresh(); }); }
    public void Update(EventResult[] rows) { _snapshot = rows; _cleared.RemoveWhere(r => !rows.Contains(r, ReferenceEqualityComparer.Instance)); Refresh(); }
    private void Refresh() { Raise(nameof(Rows)); Raise(nameof(Empty)); }
}
