using System;
using System.Linq;
using System.Windows.Media;
using JwHapticMapper.Haptics;
using JwHapticMapper.Config;
namespace JwHapticMapper.UI.ViewModels;

public sealed record LatencyBar(double Height, double Value, bool IsLatest = false);
public sealed class HomeViewModel : ObservableObject
{
    private readonly Action<bool> _toggle;
    private bool _sync, _enabled;
    public EditorWorkspace Editor { get; }
    public bool Enabled { get => _enabled; set { if (Set(ref _enabled, value) && !_sync) _toggle(value); } }
    public string Connection { get; private set; } = "연결 확인 중";
    public bool HasPending { get; private set; }
    public string PendingStatus { get; private set; } = "";
    public RelayCommand ClearRemindersCommand { get; set; } = new(() => { });
    public string DuckingStatus { get; private set; } = "";
    public bool IsDucking { get; private set; }
    public string Profile { get; private set; } = "Default";
    public string Process { get; private set; } = "외부 앱을 기다리는 중";
    public string Inheritance { get; private set; } = "기본 규칙";
    public string Average { get; private set; } = "0.0";
    public string Details { get; private set; } = "";
    public string Responses { get; private set; } = "최근 응답 0개";
    public string Dropped { get; private set; } = "폐기 0건";
    public bool Connected { get; private set; }
    public EventRow[] Recent { get; private set; } = Array.Empty<EventRow>();
    public LatencyBar[] Bars { get; private set; } = Array.Empty<LatencyBar>();
    public bool Empty => Recent.Length == 0;
    public string[] QuickWaveforms { get; } = { "subtle_collision", "damp_collision", "damp_state_change", "completed" };
    public AsyncCommand PreviewCommand { get; }
    public RelayCommand WaveformsCommand { get; }
    public RelayCommand EventLogCommand { get; }
    public HomeViewModel(EditorWorkspace editor, Action<bool> toggle, Action waveforms, Action eventLog)
    { Editor = editor; _toggle = toggle; PreviewCommand = new(async name => await editor.Preview(new() { Waveform = (string)name! }), editor.Error); WaveformsCommand = new(waveforms); EventLogCommand = new(eventLog); }
    public void Update(StatusSnapshot snapshot, bool enabled, AppConfig config)
    {
        _sync = true; Enabled = enabled; _sync = false;
        Connected = snapshot.Connection == "connected"; Connection = Connected ? "연결됨" : "끊김";
        if (snapshot.Paused) Connection += " · 전체화면 일시 정지";
        HasPending = snapshot.PendingReminders > 0; PendingStatus = $"대기 중인 알림 {snapshot.PendingReminders}개 · 마우스를 움직이면 알려드려요"; Raise(nameof(HasPending)); Raise(nameof(PendingStatus));
        DuckingStatus = snapshot.Ducking ? "알림 재생 중 · 마우스 진동 일시 정지" : "";
        IsDucking = snapshot.Ducking; Raise(nameof(IsDucking)); Raise(nameof(DuckingStatus));
        Profile = snapshot.Profile; Process = string.IsNullOrEmpty(snapshot.Process) ? "외부 앱을 기다리는 중" : snapshot.Process;
        var profile = config.Profiles.FirstOrDefault(p => p.Name == snapshot.Profile);
        Inheritance = profile?.Match == null ? "기본 규칙" : profile.InheritDefault ? "Default 규칙 상속" : "독립 규칙";
        Average = snapshot.Average.ToString("F1"); Details = $"최대 {snapshot.Maximum:F1} ms · 최근 {snapshot.Samples}개"; Responses = $"최근 응답 {snapshot.Samples}개"; Dropped = $"폐기 {snapshot.Dropped}건";
        Recent = snapshot.Recent.Where(r => r.Result == "sent").Take(6).Select(r => new EventRow(r)).ToArray();
        var samples = snapshot.Recent.Where(r => r.LatencyMs.HasValue).Take(20).Reverse().ToArray();
        Bars = samples.Select((r, index) => new LatencyBar(Math.Clamp(r.LatencyMs!.Value / 60.0 * 40, 4, 40), r.LatencyMs.Value, index == samples.Length - 1)).ToArray();
        foreach (string property in new[] { nameof(Connected), nameof(Connection), nameof(Profile), nameof(Process), nameof(Inheritance), nameof(Average), nameof(Details), nameof(Responses), nameof(Dropped), nameof(Recent), nameof(Empty), nameof(Bars) }) Raise(property);
    }
}
public sealed class EventRow
{
    public EventResult Source { get; }
    public EventRow(EventResult source) => Source = source;
    public string Input => InputLabels.Name(Source.Event);
    public string Profile => Source.Profile;
    public string Waveform => Source.Waveform;
    public string Latency => Source.LatencyMs is double ms ? $"{ms:F1} ms" : "—";
    public string Result => Source.Result;
    public string Repeat => Source.Repeat ?? "";
    public string AgentSourceLabel => Source.Source ?? "";
    public string Project => Source.Project ?? "";
    public string Classification => Source.Classification ?? "";
    public string HookEvent => Source.HookEvent ?? "";
    public string ToolName => Source.ToolName ?? "";
    public string AppliedMapping => Source.AppliedMapping ?? "";
    public InputIcon Icon => InputLabels.Icon(Source.Event);
    public string ColorResource => Result switch { "sent" => "ConnectedBrush", "throttled" => "WarningBrush", "error" => "ErrorBrush", "dropped" => "WarningBrush", "ducked" => "SecondaryBrush", _ => "SecondaryBrush" };
}
