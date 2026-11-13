using System.Text.Json;
using JwHapticMapper.Agents;
using JwHapticMapper.Config;
using Xunit;
[assembly: CollectionBehavior(DisableTestParallelization = true)]
namespace AgentHooks.Tests;

public class ClassifierTests
{
    private static readonly string[] Endings = { "인가요", "주세요", "할까요" };
    public static string Payload(string ev, string message = "", string tool = "", string notification = "", string session = "s") => JsonSerializer.Serialize(new { hook_event_name = ev, last_assistant_message = message, tool_name = tool, notification_type = notification, session_id = session, cwd = @"C:\projects\한글 project" });
    [Theory]
    [InlineData("claude", "Stop", "Done.", "", "", AgentEventKind.AgentDone)]
    [InlineData("claude", "Stop", "Continue?", "", "", AgentEventKind.AgentQuestion)]
    [InlineData("claude", "Notification", "", "", "permission_prompt", AgentEventKind.AgentApproval)]
    [InlineData("claude", "Notification", "", "", "idle_prompt", AgentEventKind.AgentIdle)]
    [InlineData("claude", "Notification", "", "", "auth_success", AgentEventKind.Unknown)]
    [InlineData("claude", "PreToolUse", "", "AskUserQuestion", "", AgentEventKind.AgentQuestion)]
    [InlineData("claude", "PreToolUse", "", "Bash", "", AgentEventKind.Unknown)]
    [InlineData("claude", "SubagentStop", "", "", "", AgentEventKind.AgentSubagentDone)]
    [InlineData("codex", "PermissionRequest", "", "Bash", "", AgentEventKind.AgentApproval)]
    [InlineData("codex", "Stop", "Finished", "", "", AgentEventKind.AgentDone)]
    [InlineData("codex", "PreToolUse", "", "functions__request_user_input_async", "", AgentEventKind.AgentQuestion)]
    [InlineData("codex", "UserPromptSubmit", "Question?", "", "", AgentEventKind.CancelSignal)]
    [InlineData("codex", "Notification", "", "", "permission_prompt", AgentEventKind.Unknown)]
    public void NormalizesDocumentedInputs(string source, string ev, string message, string tool, string notification, AgentEventKind expected)
    {
        var result = AgentEventClassifier.Classify(source, Payload(ev, message, tool, notification), Endings);
        Assert.Equal(expected, result.Kind); Assert.Equal("한글 project", result.Project); Assert.Equal(ev, result.HookEvent); Assert.Equal(tool, result.ToolName); Assert.Equal(source, result.Source);
    }
    [Theory]
    [InlineData("Question?\n\n", true)] [InlineData("진행할까요", true)] [InlineData("맞는 것인가요", true)] [InlineData("확인해 주세요", true)] [InlineData("Continue？", true)]
    [InlineData("Question?\nFinished.", false)] [InlineData("Done\n```csharp\nQuestion?\n```", false)] [InlineData("Question?\n```\nignored\n```", true)]
    [InlineData("Done\n~~~\nQuestion?\n~~~", false)] [InlineData("Done\n    Question?", false)] [InlineData("```\nQuestion?", false)] [InlineData("", false)]
    public void LastNonCodeLineHeuristic(string text, bool expected) => Assert.Equal(expected, AgentEventClassifier.IsQuestion(text, Endings));
    [Theory]
    [InlineData(CodexQuestionDetection.auto, false, AgentEventKind.AgentQuestion)] [InlineData(CodexQuestionDetection.auto, true, AgentEventKind.AgentDone)]
    [InlineData(CodexQuestionDetection.tool, false, AgentEventKind.AgentDone)] [InlineData(CodexQuestionDetection.heuristic, true, AgentEventKind.AgentQuestion)] [InlineData(CodexQuestionDetection.off, false, AgentEventKind.AgentDone)]
    public void CodexDetectionModes(CodexQuestionDetection mode, bool observed, AgentEventKind expected) => Assert.Equal(expected, AgentEventClassifier.Classify("codex", Payload("Stop", "Continue?"), Endings, codexMode: mode, codexToolObserved: observed).Kind);
    [Theory] [InlineData("request_user_input", true)] [InlineData("request_user_input_async", true)] [InlineData("mcp__x__request_user_input", true)] [InlineData("functions__request_user_input_async", true)] [InlineData("not_request_user_input", false)] [InlineData("request_user_input_extra", false)]
    public void CodexToolMatcher(string tool, bool matches) => Assert.Equal(matches, AgentEventClassifier.IsCodexQuestionTool(tool));
    [Fact] public void MalformedPayloadThrowsPurely() { Assert.ThrowsAny<JsonException>(() => AgentEventClassifier.Classify("codex", "{", Endings)); Assert.ThrowsAny<JsonException>(() => AgentEventClassifier.Classify("codex", "[]", Endings)); }
    [Fact] public void TranscriptIsFallbackOnlyForClaude()
    {
        Assert.Equal(AgentEventKind.AgentQuestion, AgentEventClassifier.Classify("claude", Payload("Stop"), Endings, "Continue?").Kind);
        Assert.Equal(AgentEventKind.AgentDone, AgentEventClassifier.Classify("codex", Payload("Stop"), Endings, "Continue?").Kind);
        Assert.Equal(AgentEventKind.AgentDone, AgentEventClassifier.Classify("claude", Payload("Stop", "Done"), Endings, "Continue?").Kind);
        string transcript = "[]\n{bad\n{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Continue?\"},{\"type\":\"tool_use\",\"name\":\"Bash\"}]}}\n{\"type\":\"user\",\"message\":{\"content\":\"ignore\"}}";
        Assert.Equal("Continue?", AgentTranscriptReader.LastAssistantFromJsonl(transcript));
    }
    [Theory] [InlineData("claude", 1400, true)] [InlineData("claude", 1600, false)] [InlineData("codex", 2900, true)] [InlineData("codex", 3100, false)]
    public void SessionAttentionSuppression(string source, int delayMs, bool expected)
    {
        var filter = new AgentDuplicateFilter(); var time = DateTimeOffset.UtcNow;
        var question = AgentEventClassifier.Classify(source, Payload("Stop", "Continue?"), Endings, receivedAt: time);
        Assert.False(filter.ShouldDrop(question));
        var done = question with { Kind = AgentEventKind.AgentDone, ReceivedAt = time.AddMilliseconds(delayMs) };
        Assert.Equal(expected, filter.ShouldDrop(done)); Assert.False(filter.ShouldDrop(done with { SessionId = "other" })); Assert.False(filter.ShouldDrop(done with { Source = "other" }));
    }
    [Fact] public void ApprovalUsesOnePointFiveSecondsAndDoesNotEraseCodexQuestion()
    {
        var f = new AgentDuplicateFilter(); var at = DateTimeOffset.UtcNow;
        var q = new AgentEvent(AgentEventKind.AgentQuestion, "codex", "s", "", "", "PreToolUse", at);
        f.ShouldDrop(q); f.ShouldDrop(q with { Kind = AgentEventKind.AgentApproval, ReceivedAt = at.AddSeconds(1) });
        Assert.True(f.ShouldDrop(q with { Kind = AgentEventKind.AgentDone, ReceivedAt = at.AddSeconds(2.8) }));
        Assert.False(f.ShouldDrop(q with { Kind = AgentEventKind.AgentDone, ReceivedAt = at.AddSeconds(3.1) }));
        var other = q with { SessionId = "approval", Kind = AgentEventKind.AgentApproval }; f.ShouldDrop(other);
        Assert.True(f.ShouldDrop(other with { Kind = AgentEventKind.AgentDone, ReceivedAt = at.AddSeconds(1.4) })); Assert.False(f.ShouldDrop(other with { Kind = AgentEventKind.AgentDone, ReceivedAt = at.AddSeconds(1.6) }));
    }
}
