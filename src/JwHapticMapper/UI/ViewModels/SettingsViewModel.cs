using System;
using System.Linq;
using System.Threading.Tasks;
using JwHapticMapper.Config;
namespace JwHapticMapper.UI.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    public EditorWorkspace Editor { get; }
    private string _window = "200", _ticks = "4", _stop = "150", _long = "500", _max = "1500", _end = "subtle_collision";
    private bool _endEnabled, _fullscreen;
    private string _questionEndings = "", _agentProcesses = "", _agentSeconds = "10";
    private CodexQuestionDetection _codexDetection;
    public string QuestionEndings { get => _questionEndings; set { if (Set(ref _questionEndings, value)) Editor.MarkDirty(); } }
    public string AgentProcesses { get => _agentProcesses; set { if (Set(ref _agentProcesses, value)) Editor.MarkDirty(); } }
    public string AgentActiveSeconds { get => _agentSeconds; set { if (Set(ref _agentSeconds, value)) Editor.MarkDirty(); } }
    public CodexQuestionDetection CodexDetection { get => _codexDetection; set { if (Set(ref _codexDetection, value)) Editor.MarkDirty(); } }
    public CodexQuestionDetection[] CodexModes { get; } = Enum.GetValues<CodexQuestionDetection>();
    public string WheelWindow { get => _window; set { if (Set(ref _window, value)) Editor.MarkDirty(); } }
    public string WheelTicks { get => _ticks; set { if (Set(ref _ticks, value)) Editor.MarkDirty(); } }
    public string WheelStop { get => _stop; set { if (Set(ref _stop, value)) Editor.MarkDirty(); } }
    public string LongPress { get => _long; set { if (Set(ref _long, value)) Editor.MarkDirty(); } }
    public string SequenceMax { get => _max; set { if (Set(ref _max, value)) Editor.MarkDirty(); } }
    public string EndWaveform { get => _end; set { if (value != null && Set(ref _end, value)) { Editor.MarkDirty(); Raise(nameof(EndWaveformSummary)); RefreshWheel(); } } }
    public bool EndEnabled { get => _endEnabled; set { if (Set(ref _endEnabled, value)) { Editor.MarkDirty(); Raise(nameof(EndWaveformSummary)); RefreshWheel(); } } }
    public bool Fullscreen { get => _fullscreen; set { if (Set(ref _fullscreen, value)) Editor.MarkDirty(); } }
    public string EndWaveformSummary => EndEnabled ? EndWaveform : "없음";
    public string Address => "http://127.0.0.1:47800";
    public AsyncCommand ReconnectCommand { get; }
    public SettingsViewModel(EditorWorkspace editor, Func<Task<bool>> reconnect)
    {
        Editor = editor; ReconnectCommand = new(async _ => { editor.Message = "플러그인 연결을 확인하고 있습니다…"; bool ok = await reconnect(); editor.Message = ok ? "플러그인이 응답했습니다. 연결 상태는 자동 갱신됩니다." : "플러그인이 응답하지 않습니다. 자동 재연결을 계속합니다."; }, editor.Error);
    }
    private void RefreshWheel() { foreach (var p in Editor.Rules.Profiles) foreach (var r in p.Rules.Where(r => r.IsWheel)) r.Raise(nameof(r.WheelSummary)); }
    public void Load(AppConfig config)
    { var p = config.Default; WheelWindow = p.Wheel.WindowMs.ToString(); WheelTicks = p.Wheel.SlowTicks.ToString(); WheelStop = p.Wheel.StopMs.ToString(); LongPress = p.LongPressMs.ToString(); SequenceMax = p.SequenceMaxMs.ToString(); EndEnabled = p.Wheel.EndWaveform != null; EndWaveform = p.Wheel.EndWaveform ?? "subtle_collision"; Fullscreen = config.FullscreenAutoDisable; QuestionEndings = string.Join(Environment.NewLine, config.Agents.QuestionEndings); AgentProcesses = string.Join(", ", config.Agents.ForegroundProcesses); AgentActiveSeconds = config.Agents.ActiveInputSeconds.ToString(); CodexDetection = config.Agents.CodexQuestionDetection; }
    public void Apply(AppConfig config)
    { var p = config.Default; p.Wheel.WindowMs = int.Parse(WheelWindow); p.Wheel.SlowTicks = int.Parse(WheelTicks); p.Wheel.StopMs = int.Parse(WheelStop); p.Wheel.EndWaveform = EndEnabled ? EndWaveform : null; p.LongPressMs = int.Parse(LongPress); p.SequenceMaxMs = int.Parse(SequenceMax); config.FullscreenAutoDisable = Fullscreen; config.Agents = new() { QuestionEndings = QuestionEndings.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(), ForegroundProcesses = AgentProcesses.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(), ActiveInputSeconds = int.Parse(AgentActiveSeconds), CodexQuestionDetection = CodexDetection }; }
}
