using JwHapticMapper.Config;
namespace JwHapticMapper.Agents;

public sealed record AgentMappingResolution(string EventKey, HapticAction? Action, string Origin, int MinIntervalMs = 300, bool SuppressWhenForeground = false)
{
    public bool Enabled => Action != null;
}
public static class AgentMappingResolver
{
    public static string Key(AgentEvent input) => input.Kind switch
    {
        AgentEventKind.AgentApproval => "approval", AgentEventKind.AgentQuestion => "question", AgentEventKind.AgentDone => "stop",
        AgentEventKind.AgentIdle => "idle", AgentEventKind.AgentSubagentDone => "subagentStop", AgentEventKind.Raw => "raw." + input.HookEvent, _ => ""
    };
    public static AgentMappingResolution Resolve(AgentMappings mappings, AgentEvent input)
    {
        string key = Key(input); var definition = AgentEventCatalog.Find(key);
        if (input.Source is not ("claude" or "codex") || definition?.Supports(input.Source) != true) return new(key, null, "지원 안 함");
        mappings.For(input.Source).TryGetValue(key, out var entry);
        var mode = entry?.Mode ?? (definition.IsRaw ? AgentMappingMode.off : AgentMappingMode.inherit);
        string scope = mode == AgentMappingMode.inherit ? "common" : input.Source;
        mappings.Options.RuleOptions.TryGetValue(scope + ":" + key, out var legacy);
        if (legacy == null) mappings.Options.RuleOptions.TryGetValue("common:" + key, out legacy);
        bool suppress = mappings.Options.SuppressWhenForeground.Enabled || legacy?.SuppressWhenForeground == true;
        int interval = legacy?.MinIntervalMs ?? 300;
        if (mode == AgentMappingMode.off) return new(key, null, "끄기", interval, suppress);
        if (entry != null)
            foreach (var condition in entry.Conditions)
                if (input.Cwd.Contains(condition.CwdContains, System.StringComparison.OrdinalIgnoreCase)) return new(key, condition.Action, "조건: " + condition.CwdContains, interval, suppress);
        if (mode == AgentMappingMode.custom) return new(key, entry?.Action, "직접", interval, suppress);
        mappings.Common.TryGetValue(key, out var common);
        return new(key, common, "공통", interval, suppress);
    }
}
