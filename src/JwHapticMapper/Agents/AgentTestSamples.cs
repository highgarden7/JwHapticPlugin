using System;
using System.Text.Json;
using JwHapticMapper.Config;
namespace JwHapticMapper.Agents;
public sealed record AgentTestRequest(string Source, string EventKey, string Cwd);
public static class AgentTestSamples
{
    public static string Json(AgentTestRequest request)
    {
        var definition = AgentEventCatalog.Find(request.EventKey);
        if (definition?.Supports(request.Source) != true) throw new ArgumentException("Unsupported test event");
        string hook = definition.IsRaw ? definition.HookName : request.EventKey switch { "approval" => request.Source == "claude" ? "Notification" : "PermissionRequest", "question" => "PreToolUse", "idle" => "Notification", "subagentStop" => "SubagentStop", _ => "Stop" };
        return JsonSerializer.Serialize(new { hook_event_name = hook, session_id = "JwHapticMapper-test-" + Guid.NewGuid(), cwd = request.Cwd, last_assistant_message = "Sample response ended.", tool_name = request.EventKey == "question" ? request.Source == "claude" ? "AskUserQuestion" : "request_user_input" : "", notification_type = request.EventKey == "approval" ? "permission_prompt" : "idle_prompt", jwHapticMapperTest = true });
    }
    public static AgentEvent Event(string source, string key, string cwd) => new(key switch { "approval" => AgentEventKind.AgentApproval, "question" => AgentEventKind.AgentQuestion, "stop" => AgentEventKind.AgentDone, "idle" => AgentEventKind.AgentIdle, "subagentStop" => AgentEventKind.AgentSubagentDone, _ => AgentEventKind.Raw }, source, "preview", cwd, "", key.StartsWith("raw.", StringComparison.Ordinal) ? key[4..] : "Preview", DateTimeOffset.UtcNow);
}
