using System.Text.Json;
using System.Text.Json.Nodes;
using JwHapticMapper.Agents;
using JwHapticMapper.Config;
using Xunit;
namespace AgentHooks.Tests;

public class MappingResolverTests
{
    private static HapticAction Wave(string name) => new() { Waveform = name };
    private static AgentEvent Input(string source = "claude", string key = "stop", string cwd = @"C:\projects\stayg-pms") => AgentTestSamples.Event(source, key, cwd);
    [Theory]
    [InlineData(AgentMappingMode.inherit, "damp_state_change", "공통")]
    [InlineData(AgentMappingMode.custom, "knock", "직접")]
    [InlineData(AgentMappingMode.off, null, "끄기")]
    public void ModeAndSourceResolution(AgentMappingMode mode, string? waveform, string origin)
    {
        var mappings = new AgentMappings(); mappings.Claude["stop"] = new() { Mode = mode, Action = Wave("knock") };
        var result = AgentMappingResolver.Resolve(mappings, Input()); Assert.Equal(waveform, result.Action?.Waveform); Assert.Equal(origin, result.Origin);
        Assert.Equal("damp_state_change", AgentMappingResolver.Resolve(mappings, Input("codex")).Action?.Waveform);
    }
    [Fact] public void ConditionsWinInOrderEvenOverInheritedNullButOffWinsEverything()
    {
        var mappings = new AgentMappings(); mappings.Common["stop"] = null;
        var entry = new AgentMappingEntry { Mode = AgentMappingMode.inherit, Conditions = new() { new() { CwdContains = "STAYG", Action = Wave("knock") }, new() { CwdContains = "stayg-pms", Action = Wave("ringing") } } };
        mappings.Claude["stop"] = entry;
        var first = AgentMappingResolver.Resolve(mappings, Input()); Assert.Equal("knock", first.Action?.Waveform); Assert.Equal("조건: STAYG", first.Origin);
        Assert.Null(AgentMappingResolver.Resolve(mappings, Input(cwd: "other")).Action);
        entry.Conditions.Reverse(); Assert.Equal("ringing", AgentMappingResolver.Resolve(mappings, Input()).Action?.Waveform);
        entry.Mode = AgentMappingMode.off; Assert.Null(AgentMappingResolver.Resolve(mappings, Input()).Action);
    }
    [Fact] public void UnsupportedAndUnsafeEventsNeverResolve()
    {
        var mappings = new AgentMappings();
        foreach (string key in new[] { "idle", "subagentStop", "raw.FileChanged", "raw.WorktreeCreate" })
        {
            string source = key.StartsWith("raw.") ? "claude" : "codex";
            mappings.For(source)[key] = new() { Mode = AgentMappingMode.custom, Action = Wave("ringing"), Conditions = new() { new() { CwdContains = "stayg", Action = Wave("knock") } } };
            var result = AgentMappingResolver.Resolve(mappings, Input(source, key)); Assert.False(result.Enabled); Assert.Equal("지원 안 함", result.Origin);
        }
    }
    [Fact] public void RawIsOptInAndCodexSubagentStopUsesRawPath()
    {
        var mappings = new AgentMappings(); var input = Input("codex", "raw.SubagentStop");
        Assert.False(AgentMappingResolver.Resolve(mappings, input).Enabled);
        mappings.Codex["raw.SubagentStop"] = new() { Mode = AgentMappingMode.custom, Action = Wave("completed") };
        Assert.Equal("completed", AgentMappingResolver.Resolve(mappings, input).Action?.Waveform);
        var classified = AgentEventClassifier.Classify("codex", ClassifierTests.Payload("SubagentStop"), Array.Empty<string>()); Assert.Equal(AgentEventKind.Raw, classified.Kind);
    }
    [Fact] public void NewCustomPatternRetainsMigratedCommonTimingUntilAStoredSourceOverrideExists()
    {
        var mappings = new AgentMappings(); mappings.Options.RuleOptions["common:stop"] = new() { MinIntervalMs = 81, SuppressWhenForeground = true };
        mappings.Claude["stop"] = new() { Mode = AgentMappingMode.custom, Action = Wave("knock") };
        var result = AgentMappingResolver.Resolve(mappings, Input()); Assert.Equal(81, result.MinIntervalMs); Assert.True(result.SuppressWhenForeground);
        mappings.Options.RuleOptions["claude:stop"] = new() { MinIntervalMs = 99, SuppressWhenForeground = false };
        result = AgentMappingResolver.Resolve(mappings, Input()); Assert.Equal(99, result.MinIntervalMs); Assert.False(result.SuppressWhenForeground);
    }
    [Fact] public void ValidationAndSerializationKeepCommonNullAndRejectInvalidCustomOrConditions()
    {
        var config = AppConfig.Defaults(); Assert.DoesNotContain(config.Default.Rules, r => r.Trigger.IsAgent);
        Assert.Contains("\"subagentStop\": null", JsonSerializer.Serialize(config, AppConfig.Options));
        config.AgentMappings.Claude["stop"] = new() { Mode = AgentMappingMode.custom }; Assert.Throws<JsonException>(() => config.Validate());
        config.AgentMappings.Claude["stop"].Action = Wave("knock"); config.AgentMappings.Claude["stop"].Conditions.Add(new() { CwdContains = " ", Action = Wave("ringing") }); Assert.Throws<JsonException>(() => config.Validate());
        config.AgentMappings.Claude["stop"].Conditions[0].CwdContains = "stayg"; config.Validate();
        config.AgentMappings.Common["raw.SessionStart"] = Wave("knock"); Assert.Throws<JsonException>(() => config.Validate());
    }
    [Fact] public void V3MigrationPreservesMouseRulesOverridesIntervalsForegroundAndBackup()
    {
        using var temp = new TemporaryFolder(); var legacy = AppConfig.Defaults(); legacy.Version = 3; legacy.Default.Wheel.SlowTicks = 8;
        legacy.Default.Rules.AddRange(AppConfig.AgentDefaults());
        var shared = legacy.Default.Rules.Single(r => r.Trigger.Type == TriggerType.AgentDone); shared.Action = Wave("completed"); shared.MinIntervalMs = 71; shared.Trigger.IgnoreWhenForeground = true;
        legacy.Default.Rules.Add(new() { Trigger = new() { Type = TriggerType.AgentDone, Source = AgentSource.claude }, Action = Wave("knock"), MinIntervalMs = 99 });
        legacy.Default.Rules.Add(new() { Trigger = new() { Type = TriggerType.AgentQuestion, Source = AgentSource.codex }, Enabled = false, Action = Wave("ringing") });
        string mouse = JsonSerializer.Serialize(legacy.Default.Rules.Where(r => !r.Trigger.IsAgent), AppConfig.Options);
        var node = JsonNode.Parse(JsonSerializer.Serialize(legacy, AppConfig.Options))!; node.AsObject().Remove("agentMappings"); node["agents"]!["foregroundProcesses"] = new JsonArray("Code.exe", "custom.exe"); node["agents"]!["activeInputSeconds"] = 17;
        string text = node.ToJsonString(); File.WriteAllText(Path.Combine(temp.Path, "config.json"), text);
        var current = AppConfig.Read(temp.Path); Assert.Equal(4, current.Version); Assert.Equal(8, current.Default.Wheel.SlowTicks);
        Assert.Equal(mouse, JsonSerializer.Serialize(current.Default.Rules, AppConfig.Options)); Assert.Equal(text, File.ReadAllText(Path.Combine(temp.Path, "config.v3.bak")));
        var claude = AgentMappingResolver.Resolve(current.AgentMappings, Input()); Assert.Equal("knock", claude.Action?.Waveform); Assert.Equal(99, claude.MinIntervalMs); Assert.False(claude.SuppressWhenForeground);
        var codex = AgentMappingResolver.Resolve(current.AgentMappings, Input("codex")); Assert.Equal("completed", codex.Action?.Waveform); Assert.Equal(71, codex.MinIntervalMs); Assert.True(codex.SuppressWhenForeground);
        Assert.Equal(AgentMappingMode.off, current.AgentMappings.Codex["question"].Mode); Assert.Equal(17, current.AgentMappings.Options.SuppressWhenForeground.ActiveInputSeconds); Assert.Contains("custom.exe", current.AgentMappings.Options.SuppressWhenForeground.ProcessNames);
        Assert.Equal(4, AppConfig.Read(temp.Path).Version); Assert.Single(Directory.GetFiles(temp.Path, "config.v3.bak*"));
        File.WriteAllText(Path.Combine(temp.Path, "config.json"), text); AppConfig.Read(temp.Path); Assert.Equal(2, Directory.GetFiles(temp.Path, "config.v3.bak*").Length);
    }
    [Theory] [InlineData("claude")] [InlineData("codex")]
    public void InstallerRegistersOnlyEnabledSafeRawAndKeepsNormalizedHooks(string source)
    {
        using var temp = new TemporaryFolder(); var installer = new HookInstaller(temp.Path, Path.Combine(temp.Path, "forward")); var mappings = new AgentMappings();
        mappings.For(source)["raw.SessionStart"] = new() { Mode = AgentMappingMode.custom, Action = Wave("knock") };
        mappings.For(source)["raw.PreCompact"] = new() { Mode = AgentMappingMode.off, Action = Wave("ringing") };
        mappings.For(source)["raw.WorktreeCreate"] = new() { Mode = AgentMappingMode.custom, Action = Wave("knock") };
        var plan = installer.Plan(source, true, mappings); var hooks = JsonNode.Parse(plan.After)!["hooks"]!;
        Assert.NotNull(hooks["SessionStart"]); Assert.Null(hooks["PreCompact"]); Assert.Null(hooks["WorktreeCreate"]); Assert.NotNull(hooks["Stop"]);
        installer.Apply(plan); mappings.For(source)["raw.SessionStart"].Mode = AgentMappingMode.off; var next = JsonNode.Parse(installer.Plan(source, true, mappings).After)!["hooks"]!;
        Assert.Empty(next["SessionStart"]!.AsArray()); Assert.NotNull(next["Stop"]);
    }
    [Theory] [InlineData("claude")] [InlineData("codex")]
    public void AllSupportedSamplesClassifyToTheirCatalogKey(string source)
    {
        foreach (var definition in AgentEventCatalog.All.Where(e => e.Supports(source)))
        {
            var sample = AgentTestSamples.Json(new(source, definition.Key, @"C:\stayg"));
            var classified = AgentEventClassifier.Classify(source, sample, Array.Empty<string>());
            Assert.Equal(definition.Key, AgentMappingResolver.Key(classified));
        }
    }
    [Fact] public void MessageDisplayObserverRegistersWithoutDecisionOrReplacementOutput()
    {
        using var temp = new TemporaryFolder(); var installer = new HookInstaller(temp.Path, Path.Combine(temp.Path, "forward"));
        var mappings = new AgentMappings(); mappings.Claude["raw.MessageDisplay"] = new() { Mode = AgentMappingMode.custom, Action = Wave("knock") };
        var plan = installer.Plan("claude", true, mappings); Assert.NotNull(JsonNode.Parse(plan.After)!["hooks"]!["MessageDisplay"]);
        Assert.DoesNotContain("displayContent", plan.ForwardAfter); Assert.DoesNotContain("hookSpecificOutput", plan.ForwardAfter);
    }
    [Fact] public void SyntheticCodexQuestionDoesNotConfirmRealToolDetection()
    {
        using var temp = new TemporaryFolder(); using var http = new HttpClient { BaseAddress = new("http://localhost/") };
        var dispatcher = new JwHapticMapper.Haptics.HapticDispatcher(http, AppConfig.Defaults(), System.Threading.Channels.Channel.CreateBounded<JwHapticMapper.Input.MouseEvent>(32).Reader);
        var pipeline = new AgentPipeline(dispatcher, temp.Path);
        Assert.Equal(AgentEventKind.AgentQuestion, pipeline.Process(new("codex", AgentTestSamples.Json(new("codex", "question", "stayg")), DateTimeOffset.UtcNow)).Kind);
        Assert.False(pipeline.CodexToolObserved); Assert.False(File.Exists(Path.Combine(temp.Path, "agent-observations.json")));
    }
    [Fact] public void DedupeWindowsAreConfigurableAndCanBeDisabled()
    {
        var filter = new AgentDuplicateFilter(); var q = Input("codex", "question"); var options = new AgentDedupeOptions { AttentionMs = 10, CodexQuestionMs = 50 };
        filter.ShouldDrop(q, options); Assert.True(filter.ShouldDrop(q with { Kind = AgentEventKind.AgentDone, ReceivedAt = q.ReceivedAt.AddMilliseconds(40) }, options));
        Assert.False(filter.ShouldDrop(q with { Kind = AgentEventKind.AgentDone, ReceivedAt = q.ReceivedAt.AddMilliseconds(60) }, options));
        options.Enabled = false; Assert.False(filter.ShouldDrop(q with { Kind = AgentEventKind.AgentDone }, options));
        options = new() { AttentionMs = 0, CodexQuestionMs = 0 }; filter.ShouldDrop(q, options); Assert.False(filter.ShouldDrop(q with { Kind = AgentEventKind.AgentDone }, options));
    }
}
