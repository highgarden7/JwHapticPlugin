using System;
using System.Text.Json;
using System.Threading.Tasks;
using JwHapticMapper.Config;
using JwHapticMapper.Haptics;
namespace JwHapticMapper.Agents;

public sealed class AgentPipeline
{
    private readonly HapticDispatcher _dispatcher;
    private readonly AgentDuplicateFilter _duplicates = new();
    private readonly string _observationPath;
    private int _codexToolObserved;
    public bool CodexToolObserved => System.Threading.Volatile.Read(ref _codexToolObserved) == 1;
    public AgentPipeline(HapticDispatcher dispatcher, string? observationFolder = null)
    {
        _dispatcher = dispatcher; _observationPath = System.IO.Path.Combine(observationFolder ?? AppConfig.Folder, "agent-observations.json");
        try { if (System.IO.File.Exists(_observationPath)) { using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(_observationPath)); _codexToolObserved = doc.RootElement.GetProperty("codexQuestionToolObserved").GetBoolean() ? 1 : 0; } }
        catch (Exception ex) { AppLog.Write("Agent observation state load failed", ex); }
    }
    public AgentEvent Process(AgentPayload payload)
    {
        string fallback = "";
        using (var document = JsonDocument.Parse(payload.Json))
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Hook payload must be an object");
            bool synthetic = root.TryGetProperty("jwHapticMapperTest", out var test) && test.ValueKind == JsonValueKind.True;
            if (!synthetic && payload.Source == "codex" && AgentEventClassifier.Text(root, "hook_event_name") == "PreToolUse" && AgentEventClassifier.IsCodexQuestionTool(AgentEventClassifier.Text(root, "tool_name")) && !CodexToolObserved)
            {
                System.Threading.Volatile.Write(ref _codexToolObserved, 1);
                try { System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_observationPath)!); System.IO.File.WriteAllText(_observationPath + ".tmp", "{\"codexQuestionToolObserved\":true}"); System.IO.File.Move(_observationPath + ".tmp", _observationPath, true); }
                catch (Exception ex) { AppLog.Write("Agent observation state save failed", ex); }
            }
            if (payload.Source == "claude" && AgentEventClassifier.Text(root, "hook_event_name") == "Stop" && AgentEventClassifier.Text(root, "last_assistant_message").Length == 0)
                fallback = AgentTranscriptReader.ReadLastAssistant(AgentEventClassifier.Text(root, "transcript_path"));
        }
        var config = _dispatcher.ConfigSnapshot(); var settings = config.Agents;
        var input = AgentEventClassifier.Classify(payload.Source, payload.Json, settings.QuestionEndings, fallback, payload.ReceivedAt, settings.CodexQuestionDetection, CodexToolObserved);
        AppLog.Write($"Agent source={input.Source} event={input.Kind} hook={JsonSerializer.Serialize(input.HookEvent)} tool={JsonSerializer.Serialize(input.ToolName)} project={JsonSerializer.Serialize(input.Project)} cwd={JsonSerializer.Serialize(input.Cwd)}");
        if (input.Kind == AgentEventKind.CancelSignal) { _dispatcher.CancelAgent(input); return input; }
        if (input.Kind != AgentEventKind.Unknown)
        {
            if (_duplicates.ShouldDrop(input, config.AgentMappings.Options.Dedupe)) { _dispatcher.ObserveAgent(input); _dispatcher.AgentSuppressed(input); AppLog.Write("AgentDone suppressed after attention event"); }
            else if (!_dispatcher.SubmitAgent(input)) { _dispatcher.AgentSuppressed(input); AppLog.Write("Agent dispatcher queue full"); }
        }
        else { _dispatcher.ObserveAgent(input); _dispatcher.AgentIgnored(input); }
        return input;
    }
}
