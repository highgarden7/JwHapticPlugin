using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
namespace JwHapticMapper.Config;

public enum AgentMappingMode { inherit, custom, off }
public sealed class AgentCondition
{
    public string CwdContains { get; set; } = "";
    public HapticAction Action { get; set; } = new();
}
public sealed class AgentMappingEntry
{
    public AgentMappingMode Mode { get; set; } = AgentMappingMode.inherit;
    public HapticAction? Action { get; set; }
    public List<AgentCondition> Conditions { get; set; } = new();
}
public sealed class AgentSuppressionOptions
{
    public bool Enabled { get; set; }
    public List<string> ProcessNames { get; set; } = new() { "Code.exe", "WindowsTerminal.exe" };
    public int ActiveInputSeconds { get; set; } = 10;
}
public sealed class AgentDedupeOptions
{
    public bool Enabled { get; set; } = true;
    public int AttentionMs { get; set; } = 1500;
    public int CodexQuestionMs { get; set; } = 3000;
}
// Preserve v3 per-rule timing and foreground behavior without keeping agent triggers in mouse rules.
public sealed class AgentLegacyRuleOptions
{
    public int MinIntervalMs { get; set; } = 300;
    public bool SuppressWhenForeground { get; set; }
}
public sealed class AgentDuckingOptions
{
    public bool Enabled { get; set; } = true;
    public int PreGapMs { get; set; } = 150;
    public int TailMs { get; set; } = 600;
    public int WaveformAssumedMs { get; set; } = 250;
}
public sealed class AgentRepeatOptions
{
    public bool Enabled { get; set; }
    public int IntervalSec { get; set; } = 20;
    public int MaxRepeats { get; set; } = 3;
}
public sealed class AgentReminderOptions
{
    public bool Enabled { get; set; } = true;
    public int IdleSec { get; set; } = 20;
    public int ActivateMovePx { get; set; } = 15;
    public int ActivateDelayMs { get; set; } = 400;
    public int ReactionWindowMs { get; set; } = 2000;
    public bool CountTicks { get; set; } = true;
    public int MaxPendingMin { get; set; } = 30;
    public int StopExpireMin { get; set; } = 10;
    public Dictionary<string, bool> Events { get; set; } = new() { ["approval"] = true, ["question"] = true, ["idle"] = true, ["stop"] = false, ["subagentStop"] = false };
}
public sealed class AgentMappingOptions
{
    public AgentSuppressionOptions SuppressWhenForeground { get; set; } = new();
    public AgentDedupeOptions Dedupe { get; set; } = new();
    public AgentDuckingOptions Ducking { get; set; } = new();
    public AgentReminderOptions Reminder { get; set; } = new();
    public Dictionary<string, AgentRepeatOptions> Repeat { get; set; } = new() { ["approval"] = new(), ["question"] = new() };
    public Dictionary<string, AgentLegacyRuleOptions> RuleOptions { get; set; } = new();
}
public sealed class AgentMappings
{
    public Dictionary<string, HapticAction?> Common { get; set; } = DefaultCommon();
    public Dictionary<string, AgentMappingEntry> Claude { get; set; } = new();
    public Dictionary<string, AgentMappingEntry> Codex { get; set; } = new();
    public AgentMappingOptions Options { get; set; } = new();
    public Dictionary<string, AgentMappingEntry> For(string source) => source switch { "claude" => Claude, "codex" => Codex, _ => throw new ArgumentException("Unknown agent source") };
    public static Dictionary<string, HapticAction?> DefaultCommon() => new()
    {
        ["approval"] = new() { Waveform = "ringing" },
        ["question"] = new() { Sequence = new() { new() { Waveform = "knock" }, new() { DelayMs = 120 }, new() { Waveform = "knock" } } },
        ["stop"] = new() { Waveform = "damp_state_change" }, ["idle"] = new() { Waveform = "knock" }, ["subagentStop"] = null
    };
    [System.Text.Json.Serialization.JsonIgnore] public IEnumerable<HapticAction> Actions => Common.Values.Where(a => a != null).Cast<HapticAction>().Concat(Claude.Values.Concat(Codex.Values).SelectMany(e => (e.Action == null ? Enumerable.Empty<HapticAction>() : new[] { e.Action }).Concat(e.Conditions.Select(c => c.Action))));
    public void Validate()
    {
        if (Common == null || Claude == null || Codex == null || Options?.SuppressWhenForeground == null || Options.Dedupe == null || Options.RuleOptions == null) throw new JsonException("Invalid agentMappings");
        if (Common.Keys.Any(k => !AgentEventCatalog.Normalized.Any(e => e.Key == k))) throw new JsonException("Common mappings accept only normalized event keys");
        foreach (string source in new[] { "claude", "codex" })
            foreach (var pair in For(source))
            {
                var entry = pair.Value;
                if (!AgentEventCatalog.All.Any(e => e.Key == pair.Key) || entry == null || !Enum.IsDefined(entry.Mode) || entry.Conditions == null || entry.Conditions.Count > 64 || entry.Mode == AgentMappingMode.custom && entry.Action == null) throw new JsonException("Invalid agent entry or missing custom action");
                if (entry.Conditions.Any(c => c == null || string.IsNullOrWhiteSpace(c.CwdContains) || c.CwdContains.Length > 512)) throw new JsonException("Project conditions require non-empty cwdContains (max 512)");
            }
        foreach (var action in Actions) AppConfig.ValidateAction(action, 10000);
        var reminder = Options.Reminder;
        if (reminder == null || reminder.IdleSec is < 1 or > 3600 || reminder.ActivateMovePx is < 1 or > 1000 || reminder.ActivateDelayMs is < 0 or > 10000 || reminder.ReactionWindowMs is < 0 or > 60000 || reminder.MaxPendingMin is < 1 or > 1440 || reminder.StopExpireMin is < 1 or > 1440 || reminder.Events == null || reminder.Events.Keys.Any(k => !AgentEventCatalog.Normalized.Any(e => e.Key == k))) throw new JsonException("Invalid reminder options");
        var duck = Options.Ducking;
        if (duck == null || duck.PreGapMs is < 0 or > 10000 || duck.TailMs is < 0 or > 60000 || duck.WaveformAssumedMs is < 1 or > 10000 || Options.Repeat == null || Options.Repeat.Any(p => p.Key is not ("approval" or "question") || p.Value == null || p.Value.IntervalSec is < 1 or > 3600 || p.Value.MaxRepeats is < 1 or > 100)) throw new JsonException("Invalid ducking or repeat options");
        var foreground = Options.SuppressWhenForeground; var dedupe = Options.Dedupe;
        if (foreground.ProcessNames == null || foreground.ProcessNames.Any(string.IsNullOrWhiteSpace) || foreground.ActiveInputSeconds is < 0 or > 3600 || dedupe.AttentionMs is < 0 or > 60000 || dedupe.CodexQuestionMs is < 0 or > 60000 || Options.RuleOptions.Count > 512 || Options.RuleOptions.Any(p => p.Value == null || p.Value.MinIntervalMs is < 0 or > 60000 || !ValidRuleKey(p.Key))) throw new JsonException("Invalid notification options");
    }
    private static bool ValidRuleKey(string key) => new[] { "common", "claude", "codex" }.Any(s => key.StartsWith(s + ":", StringComparison.Ordinal) && AgentEventCatalog.All.Any(e => e.Key == key[(s.Length + 1)..]));
    public static AgentMappings FromV3(AppConfig config, JsonElement root)
    {
        var result = new AgentMappings();
        if (root.TryGetProperty("agents", out var settings))
        {
            if (settings.TryGetProperty("foregroundProcesses", out var names)) result.Options.SuppressWhenForeground.ProcessNames = JsonSerializer.Deserialize<List<string>>(names.GetRawText()) ?? new();
            if (settings.TryGetProperty("activeInputSeconds", out var seconds)) result.Options.SuppressWhenForeground.ActiveInputSeconds = seconds.GetInt32();
        }
        foreach (var profile in config.Profiles)
        {
            var keys = new HashSet<string>();
            foreach (var rule in profile.Rules.Where(r => r.Trigger.IsAgent))
            {
                string key = AgentEventCatalog.Key(rule.Trigger.Type) ?? throw new JsonException("Invalid legacy agent trigger");
                if (profile.Match != null || rule.Trigger.Modifiers.Count != 0 || !Enum.IsDefined(rule.Trigger.Source) || !keys.Add(rule.Trigger.Key) || rule.MinIntervalMs is < 0 or > 60000) throw new JsonException("Invalid legacy agent rule");
                AppConfig.ValidateAction(rule.Action, 10000);
                string source = rule.Trigger.Source == AgentSource.any ? "common" : rule.Trigger.Source.ToString();
                if (source == "common") result.Common[key] = rule.Enabled ? AppConfig.Clone(rule.Action) : null;
                else result.For(source)[key] = new() { Mode = rule.Enabled ? AgentMappingMode.custom : AgentMappingMode.off, Action = AppConfig.Clone(rule.Action) };
                result.Options.RuleOptions[source + ":" + key] = new() { MinIntervalMs = rule.MinIntervalMs, SuppressWhenForeground = rule.Trigger.IgnoreWhenForeground };
            }
            profile.Rules.RemoveAll(r => r.Trigger.IsAgent);
        }
        return result;
    }
}
public sealed record AgentEventDefinition(string Key, string Name, string Description, string[] Sources, bool CanInstall = true, string Restriction = "")
{
    public bool IsRaw => Key.StartsWith("raw.", StringComparison.Ordinal);
    public string HookName => IsRaw ? Key[4..] : "";
    public bool Supports(string source) => Sources.Contains(source) && CanInstall;
}
public static class AgentEventCatalog
{
    private static readonly string[] Both = { "claude", "codex" }, ClaudeOnly = { "claude" };
    public static readonly AgentEventDefinition[] Normalized =
    {
        new("approval", "승인 대기", "도구 실행의 승인 요청", Both), new("question", "질문", "사용자 답변이 필요한 질문", Both),
        new("stop", "응답 종료", "응답 종료 알림 · 작업 성공을 뜻하지 않습니다", Both), new("idle", "입력 대기", "유휴 상태에서 입력 기다림", ClaudeOnly),
        new("subagentStop", "서브에이전트 완료", "Claude 서브에이전트 종료", ClaudeOnly)
    };
    // Confirmed against the official hook references, 2026-11-13. Events used by normalization are excluded per source.
    private static readonly string[] ClaudeRaw = { "SessionStart", "Setup", "UserPromptExpansion", "PermissionRequest", "PermissionDenied", "PostToolUseFailure", "PostToolBatch", "MessageDisplay", "SubagentStart", "TaskCreated", "TaskCompleted", "StopFailure", "TeammateIdle", "InstructionsLoaded", "ConfigChange", "CwdChanged", "DirectoryAdded", "FileChanged", "WorktreeCreate", "WorktreeRemove", "PreCompact", "PostCompact", "PreModelSwitch", "PostModelSwitch", "Elicitation", "ElicitationResult", "SessionEnd" };
    private static readonly string[] CodexRaw = { "SessionStart", "SessionEnd", "PreCompact", "PostCompact", "SubagentStart", "SubagentStop", "PreModelRequest", "PostModelRequest", "Interrupt" };
    public static readonly AgentEventDefinition[] Raw = ClaudeRaw.Concat(CodexRaw).Distinct().Select(name =>
    {
        string reason = name switch { "WorktreeCreate" => "등록 시 기본 워크트리 생성을 대체하므로 관찰 전용 등록 불가", "FileChanged" => "감시할 파일 이름 matcher 지정이 필요합니다", _ => "" };
        return new AgentEventDefinition("raw." + name, name, name == "MessageDisplay" ? "화면 표시 배치 · 빈번히 발생할 수 있음" : "원본 hook 이벤트 · 기본 꺼짐", Both.Where(s => (s == "claude" ? ClaudeRaw : CodexRaw).Contains(name)).ToArray(), reason.Length == 0, reason);
    }).ToArray();
    public static IEnumerable<AgentEventDefinition> All => Normalized.Concat(Raw);
    public static AgentEventDefinition? Find(string key) => All.FirstOrDefault(e => e.Key == key);
    public static string? Key(TriggerType type) => type switch { TriggerType.AgentApproval => "approval", TriggerType.AgentQuestion => "question", TriggerType.AgentDone => "stop", TriggerType.AgentIdle => "idle", TriggerType.AgentSubagentDone => "subagentStop", _ => null };
}
