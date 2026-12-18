using System;
using System.Threading.Tasks;
using System.Linq;
using JwHapticMapper.Agents;
namespace JwHapticMapper.UI.ViewModels;

public sealed class IntegrationsViewModel : ObservableObject
{
    private readonly AgentHttpServer? _server;
    private readonly Func<bool> _observed;
    public EditorWorkspace Editor { get; }
    public AgentMappingEditorViewModel Mappings => Editor.AgentMappings;
    public IntegrationSourceViewModel[] Sources { get; }
    public string ServerState => _server?.State ?? "수신 서버 없음";
    public IntegrationsViewModel(EditorWorkspace editor, AgentHttpServer? server, Func<HookChangePlan, bool> confirm, Func<AgentTestRequest, Task> sendTest, Action<string>? openLog = null, Func<double>? mouseIdleSeconds = null)
    {
        Editor = editor;
        _server = server; _observed = () => server?.CodexToolObserved == true;
        var installer = new HookInstaller();
        Sources = new[] { new IntegrationSourceViewModel("claude", installer, editor, confirm, sendTest, openLog, mouseIdleSeconds), new IntegrationSourceViewModel("codex", installer, editor, confirm, sendTest, openLog, mouseIdleSeconds) };
    }
    public void Refresh(Config.CodexQuestionDetection mode = Config.CodexQuestionDetection.auto)
    {
        Raise(nameof(ServerState));
        foreach (var source in Sources) source.Refresh(_server?.Snapshot(source.Source) ?? new(null, "수신 없음", ""), _observed(), mode);
    }
}
public sealed class IntegrationSourceViewModel : ObservableObject
{
    public string Source { get; }
    public string Name => Source == "claude" ? "Claude Code" : "Codex";
    public string ConfigPath { get; }
    public string Message { get; private set; } = "";
    public string LastReceived { get; private set; } = "아직 수신 없음";
    public string Recent { get; private set; } = "—";
    public string Registration { get; private set; }
    public bool IsCodex => Source == "codex";
    public AgentMappingSourceViewModel Mapping { get; }
    public EditorWorkspace Editor { get; }
    public string Detection { get; private set; } = "질문 감지: 미확인(휴리스틱 사용 중)";
    public RelayCommand InstallCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public AsyncCommand TestCommand { get; }
    public AsyncCommand ClickTestCommand { get; }
    public AsyncCommand ReminderTestCommand { get; }
    public RelayCommand RecentCommand { get; }
    public DiagnosticRow[] RecentRows { get; private set; } = Array.Empty<DiagnosticRow>();
    public bool NoRecent => RecentRows.Length == 0;
    private long _recentId = -1;
    public void RefreshRecent(DiagnosticItem[] items)
    {
        var sourceItems = items.Where(i => i.Result.Source == Source).ToArray();
        long id = sourceItems.LastOrDefault()?.Id ?? 0; if (id == _recentId) return; _recentId = id;
        RecentRows = DiagnosticRow.Group(sourceItems).Take(5).ToArray(); Raise(nameof(RecentRows)); Raise(nameof(NoRecent));
    }
    public IntegrationSourceViewModel(string source, HookInstaller installer, EditorWorkspace editor, Func<HookChangePlan, bool> confirm, Func<AgentTestRequest, Task> sendTest, Action<string>? openLog = null, Func<double>? mouseIdleSeconds = null)
    {
        RecentCommand = new(() => openLog?.Invoke(source));
        Editor = editor; Mapping = editor.AgentMappings.Sources[Array.FindIndex(new[] { "claude", "codex" }, s => s == source)];
        Source = source; ConfigPath = installer.ConfigPath(source); Registration = installer.IsInstalled(source) ? "hook 등록됨" : "hook 미등록";
        void Change(bool install)
        {
            try
            {
                if (install && editor.Dirty) { Message = "변경한 매핑을 먼저 저장한 뒤 hook을 설치하세요."; Raise(nameof(Message)); return; }
                var plan = installer.Plan(Source, install, editor.AgentMappings.ToMappings());
                if (!confirm(plan)) return;
                installer.Apply(plan); Registration = installer.IsInstalled(Source) ? "hook 등록됨" : "hook 미등록";
                Message = install ? "등록했습니다. 새 세션에서 확인하세요." + (IsCodex ? " Codex는 /hooks 검토·신뢰가 필요합니다." : "") : "highgardenHaptic 항목만 제거했습니다.";
                Raise(nameof(Message)); Raise(nameof(Registration));
            }
            catch (Exception ex) { Fail(ex); }
        }
        InstallCommand = new(() => Change(true)); RemoveCommand = new(() => Change(false));
        ReminderTestCommand = new(async _ =>
        {
            if (editor.Dirty) { Message = "먼저 리마인드 설정을 저장하세요."; Raise(nameof(Message)); return; }
            var options = editor.AgentMappings.Options.Reminder.ToOptions();
            if (!options.Enabled || !options.Events.TryGetValue("approval", out bool target) || !target) { Message = "리마인드와 승인 대기 대상을 켜고 저장하세요."; Raise(nameof(Message)); return; }
            var deadline = DateTimeOffset.UtcNow.AddSeconds(options.IdleSec + 60);
            while ((mouseIdleSeconds?.Invoke() ?? 0) < options.IdleSec)
            {
                if (DateTimeOffset.UtcNow >= deadline) { Message = "계속 입력되어 테스트를 취소했습니다. 다시 시도하세요."; Raise(nameof(Message)); return; }
                Message = $"마우스에서 손을 떼세요 · 유휴 판정까지 약 {Math.Ceiling(options.IdleSec - (mouseIdleSeconds?.Invoke() ?? 0))}초"; Raise(nameof(Message));
                await Task.Delay(250);
            }
            await sendTest(new(Source, "approval", Mapping.TestCwd));
            Message = "유휴 승인 알림 전송 완료 · 반응 감지 시간이 지난 뒤 마우스를 움직이면 리마인드합니다."; Raise(nameof(Message));
        }, Fail);
        ClickTestCommand = new(async _ =>
        {
            if (editor.Dirty) { Message = "먼저 매핑을 저장하세요."; Raise(nameof(Message)); return; }
            string cwd = Mapping.TestCwd;
            Message = "3초 뒤 승인 대기 알림을 보냅니다. 마우스를 클릭해 덕킹을 확인하세요."; Raise(nameof(Message));
            await Task.Delay(3000);
            await sendTest(new(Source, "approval", cwd));
            Message = "승인 대기 샘플 전송 완료 · ducked 필터로 마우스 억제를 확인하세요."; Raise(nameof(Message));
        }, Fail);
        TestCommand = new(async _ =>
        {
            if (editor.Dirty) { Message = "전체 경로 테스트는 저장된 매핑을 사용합니다. 먼저 저장하세요. 행의 ▶는 초안을 미리 재생합니다."; Raise(nameof(Message)); return; }
            await sendTest(new(Source, Mapping.TestEventKey, Mapping.TestCwd));
            Message = "샘플 전송 완료 · 이벤트 로그에서 분류·적용된 매핑·결과를 확인하세요. 질문 도구 확인 상태는 바꾸지 않습니다."; Raise(nameof(Message));
        }, Fail);
    }
    private void Fail(Exception ex) { Config.AppLog.Write("Hook integration operation failed", ex); Message = ex.Message; Raise(nameof(Message)); }
    public void Refresh(AgentSourceStatus status, bool toolObserved, Config.CodexQuestionDetection mode = Config.CodexQuestionDetection.auto)
    {
        LastReceived = status.LastReceived?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "아직 수신 없음";
        Recent = status.Event + (status.Project.Length == 0 ? "" : " · " + status.Project);
        string observed = toolObserved ? "도구 이벤트 확인됨" : "도구 이벤트 미확인";
        Detection = mode switch
        {
            Config.CodexQuestionDetection.off => "질문 감지: 꺼짐 · " + observed,
            Config.CodexQuestionDetection.tool => "질문 감지: 도구 모드 · " + observed,
            Config.CodexQuestionDetection.heuristic => "질문 감지: 휴리스틱 고정 · " + observed,
            _ => toolObserved ? "질문 감지: 도구 이벤트 확인됨" : "질문 감지: 미확인(휴리스틱 사용 중)"
        };
        Raise(nameof(LastReceived)); Raise(nameof(Recent)); Raise(nameof(Detection));
    }
}
