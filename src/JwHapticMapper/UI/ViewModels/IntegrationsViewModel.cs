using System;
using System.Threading.Tasks;
using JwHapticMapper.Agents;
namespace JwHapticMapper.UI.ViewModels;

public sealed class IntegrationsViewModel : ObservableObject
{
    private readonly AgentHttpServer? _server;
    private readonly Func<bool> _observed;
    public IntegrationSourceViewModel[] Sources { get; }
    public string ServerState => _server?.State ?? "수신 서버 없음";
    public IntegrationsViewModel(AgentHttpServer? server, Func<HookChangePlan, bool> confirm, Func<string, Task> sendTest)
    {
        _server = server; _observed = () => server?.CodexToolObserved == true;
        var installer = new HookInstaller();
        Sources = new[] { new IntegrationSourceViewModel("claude", installer, confirm, sendTest), new IntegrationSourceViewModel("codex", installer, confirm, sendTest) };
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
    public string Detection { get; private set; } = "질문 감지: 미확인(휴리스틱 사용 중)";
    public RelayCommand InstallCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public AsyncCommand TestCommand { get; }
    public IntegrationSourceViewModel(string source, HookInstaller installer, Func<HookChangePlan, bool> confirm, Func<string, Task> sendTest)
    {
        Source = source; ConfigPath = installer.ConfigPath(source); Registration = installer.IsInstalled(source) ? "hook 등록됨" : "hook 미등록";
        void Change(bool install)
        {
            try
            {
                var plan = installer.Plan(Source, install);
                if (!confirm(plan)) return;
                installer.Apply(plan); Registration = installer.IsInstalled(Source) ? "hook 등록됨" : "hook 미등록";
                Message = install ? "등록했습니다. 새 세션에서 확인하세요. Codex는 /hooks 검토·신뢰가 필요합니다." : "JwHapticMapper 항목만 제거했습니다.";
                Raise(nameof(Message)); Raise(nameof(Registration));
            }
            catch (Exception ex) { Fail(ex); }
        }
        InstallCommand = new(() => Change(true)); RemoveCommand = new(() => Change(false));
        TestCommand = new(async _ => { await sendTest(Source); Message = "Stop 샘플을 전송했습니다. 이벤트 로그의 응답 종료를 확인하세요. 질문 도구 확인 상태는 바꾸지 않습니다."; Raise(nameof(Message)); }, Fail);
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
