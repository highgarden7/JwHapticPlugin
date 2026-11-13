using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using JwHapticMapper.Config;
namespace JwHapticMapper.Agents;

public enum AgentEventKind { Unknown, AgentDone, AgentQuestion, AgentApproval, AgentIdle, AgentSubagentDone, Raw, CancelSignal }
public sealed record AgentEvent(AgentEventKind Kind, string Source, string SessionId, string Cwd, string Project, string HookEvent, DateTimeOffset ReceivedAt, string ToolName = "", string? AppliedMapping = null);
public static class AgentEventClassifier
{
    public const string CodexQuestionMatcher = @"(^|__)(request_user_input|request_user_input_async)$";
    public static bool IsCodexQuestionTool(string name) => System.Text.RegularExpressions.Regex.IsMatch(name, CodexQuestionMatcher, System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    public static AgentEvent Classify(string source, string json, IEnumerable<string> questionEndings, string? transcriptText = null, DateTimeOffset? receivedAt = null, CodexQuestionDetection codexMode = CodexQuestionDetection.auto, bool codexToolObserved = false)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Hook payload must be an object");
        string hook = Text(root, "hook_event_name"), session = Text(root, "session_id"), cwd = Text(root, "cwd");
        string message = Text(root, "last_assistant_message");
        AgentEventKind kind = AgentEventKind.Unknown;
        if (source == "claude") kind = hook switch
        {
            "Notification" => Text(root, "notification_type") switch { "permission_prompt" => AgentEventKind.AgentApproval, "idle_prompt" => AgentEventKind.AgentIdle, _ => AgentEventKind.Unknown },
            "PreToolUse" when Text(root, "tool_name") == "AskUserQuestion" => AgentEventKind.AgentQuestion,
            "Stop" => IsQuestion(message.Length == 0 ? transcriptText ?? "" : message, questionEndings) ? AgentEventKind.AgentQuestion : AgentEventKind.AgentDone,
            "SubagentStop" => AgentEventKind.AgentSubagentDone, _ => AgentEventKind.Unknown
        };
        else if (source == "codex") kind = hook switch
        {
            "PermissionRequest" => AgentEventKind.AgentApproval,
            "PreToolUse" when IsCodexQuestionTool(Text(root, "tool_name")) && codexMode is CodexQuestionDetection.auto or CodexQuestionDetection.tool => AgentEventKind.AgentQuestion,
            "Stop" => (codexMode == CodexQuestionDetection.heuristic || codexMode == CodexQuestionDetection.auto && !codexToolObserved) && IsQuestion(message, questionEndings) ? AgentEventKind.AgentQuestion : AgentEventKind.AgentDone,
            _ => AgentEventKind.Unknown
        };
        if (source is "claude" or "codex" && hook is "PostToolUse" or "UserPromptSubmit") kind = AgentEventKind.CancelSignal;
        if (kind == AgentEventKind.Unknown && AgentEventCatalog.Raw.Any(e => e.HookName == hook && e.Sources.Contains(source))) kind = AgentEventKind.Raw;
        string project = cwd.Replace('\\', '/').TrimEnd('/').Split('/').LastOrDefault() ?? "";
        return new(kind, source, session, cwd, project, hook, receivedAt ?? DateTimeOffset.UtcNow, Text(root, "tool_name"));
    }
    public static string Text(JsonElement element, string field) => element.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    public static bool IsQuestion(string message, IEnumerable<string> endings)
    {
        bool fenced = false; char fence = '\0'; int length = 0; string last = "";
        foreach (string line in message.Replace("\r", "").Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))
            {
                char marker = trimmed[0]; int count = trimmed.TakeWhile(c => c == marker).Count();
                if (!fenced) { fenced = true; fence = marker; length = count; }
                else if (marker == fence && count >= length) fenced = false;
                continue;
            }
            if (!fenced && trimmed.Length > 0 && !line.StartsWith("    ") && !line.StartsWith('\t')) last = trimmed;
        }
        return last.EndsWith('?') || last.EndsWith('？') || last.Length > 0 && endings.Any(s => !string.IsNullOrWhiteSpace(s) && last.EndsWith(s, StringComparison.OrdinalIgnoreCase));
    }
}
public sealed class AgentDuplicateFilter
{
    private readonly Dictionary<string, (DateTimeOffset Attention, DateTimeOffset? Question)> _attention = new();
    public bool ShouldDrop(AgentEvent input, AgentDedupeOptions? options = null)
    {
        options ??= new();
        if (!options.Enabled) { _attention.Clear(); return false; }
        foreach (string key in _attention.Where(p => input.ReceivedAt - p.Value.Attention > TimeSpan.FromMilliseconds(Math.Max(options.AttentionMs, options.CodexQuestionMs) + 1000)).Select(p => p.Key).ToArray()) _attention.Remove(key);
        if (input.SessionId.Length == 0) return false;
        string id = input.Source + ":" + input.SessionId;
        if (input.Kind is AgentEventKind.AgentQuestion or AgentEventKind.AgentApproval)
        { if (_attention.Count >= 4096) _attention.Clear(); _attention.TryGetValue(id, out var previous); _attention[id] = (input.ReceivedAt, input.Kind == AgentEventKind.AgentQuestion ? input.ReceivedAt : previous.Question); return false; }
        return input.Kind == AgentEventKind.AgentDone && _attention.TryGetValue(id, out var before) && input.ReceivedAt >= before.Attention && (options.AttentionMs > 0 && input.ReceivedAt - before.Attention <= TimeSpan.FromMilliseconds(options.AttentionMs) || options.CodexQuestionMs > 0 && input.Source == "codex" && before.Question is DateTimeOffset question && input.ReceivedAt >= question && input.ReceivedAt - question <= TimeSpan.FromMilliseconds(options.CodexQuestionMs));
    }
}
