using System.Text.Json;
using System.Text.Json.Nodes;
using JwHapticMapper.Agents;
using JwHapticMapper.Config;
using Xunit;
namespace AgentHooks.Tests;

public sealed class TemporaryFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "JwHapticMapper test ' & " + Guid.NewGuid().ToString("N"));
    public TemporaryFolder() => Directory.CreateDirectory(Path);
    public void Dispose() => Directory.Delete(Path, true);
}
public class MigrationAndInstallTests
{
    [Fact] public void V2MigrationBacksUpAndPreservesMouseValues()
    {
        using var temp = new TemporaryFolder(); var original = AppConfig.Defaults(); original.Version = 2; original.Default.Rules.RemoveAll(r => r.Trigger.IsAgent);
        original.Enabled = false; original.Default.Wheel.SlowTicks = 9; original.Default.Rules[0].MinIntervalMs = 47; original.Default.SequenceMaxMs = 50;
        string text = JsonSerializer.Serialize(original, AppConfig.Options); File.WriteAllText(System.IO.Path.Combine(temp.Path, "config.json"), text);
        var config = AppConfig.Read(temp.Path);
        Assert.Equal(6, config.Version); Assert.False(config.Enabled); Assert.Equal(9, config.Default.Wheel.SlowTicks); Assert.Equal(47, config.Default.Rules[0].MinIntervalMs); Assert.Equal(50, config.Default.SequenceMaxMs);
        Assert.Equal(text, File.ReadAllText(System.IO.Path.Combine(temp.Path, "config.v2.bak"))); Assert.DoesNotContain(config.Default.Rules, r => r.Trigger.IsAgent); Assert.Equal(5, config.AgentMappings.Common.Count);
        Assert.Equal("damp_state_change", config.AgentMappings.Common["stop"]!.Waveform);
        Assert.Equal(6, AppConfig.Read(temp.Path).Version); Assert.Single(Directory.GetFiles(temp.Path, "*.bak"));
    }
    [Theory] [InlineData("claude", 6)] [InlineData("codex", 5)]
    public void InstallAndRemoveOnlyOwnedHandlers(string source, int groups)
    {
        using var temp = new TemporaryFolder(); var installer = new HookInstaller(temp.Path, System.IO.Path.Combine(temp.Path, "forward"));
        string path = installer.ConfigPath(source); Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        const string before = "{\"custom\":{\"keep\":42},\"hooks\":{\"Stop\":[{\"matcher\":\"user\",\"hooks\":[{\"type\":\"command\",\"command\":\"echo existing JwHapticMapper unrelated\"}]}]}}";
        File.WriteAllText(path, before);
        var plan = installer.Plan(source, true); Assert.Equal(before, File.ReadAllText(path)); Assert.False(File.Exists(plan.ForwardPath));
        installer.Apply(plan); Assert.True(installer.IsInstalled(source));
        var root = JsonNode.Parse(File.ReadAllText(path))!; Assert.Equal(42, root["custom"]!["keep"]!.GetValue<int>());
        Assert.Contains("existing JwHapticMapper unrelated", File.ReadAllText(path));
        Assert.Equal(before, File.ReadAllText(Directory.GetFiles(System.IO.Path.GetDirectoryName(path)!, "*.bak-*").Single()));
        int owned = ((JsonObject)root["hooks"]!).Sum(p => ((JsonArray)p.Value!).Sum(g => ((JsonArray)g!["hooks"]!).Count(HookInstaller.IsOwned))); Assert.Equal(groups, owned);
        string first = File.ReadAllText(path); installer.Apply(installer.Plan(source, true)); Assert.Equal(first, File.ReadAllText(path));
        if (source == "codex") { Assert.Null(root["hooks"]!["PermissionRequest"]![0]!["matcher"]); Assert.Null(root["hooks"]!["Stop"]![1]!["matcher"]); Assert.Equal(AgentEventClassifier.CodexQuestionMatcher, root["hooks"]!["PreToolUse"]![0]!["matcher"]!.GetValue<string>()); Assert.NotNull(root["hooks"]!["Stop"]![1]!["hooks"]![0]!["commandWindows"]); }
        installer.Apply(installer.Plan(source, false)); Assert.False(installer.IsInstalled(source)); Assert.Contains("existing JwHapticMapper unrelated", File.ReadAllText(path)); Assert.Equal(42, JsonNode.Parse(File.ReadAllText(path))!["custom"]!["keep"]!.GetValue<int>());
    }
    [Fact] public void PreviewConflictAndInvalidJsonNeverOverwrite()
    {
        using var temp = new TemporaryFolder(); var installer = new HookInstaller(temp.Path, System.IO.Path.Combine(temp.Path, "forward"));
        var plan = installer.Plan("claude", true); Directory.CreateDirectory(System.IO.Path.GetDirectoryName(plan.Path)!); File.WriteAllText(plan.Path, "{\"changed\":true}");
        Assert.Throws<IOException>(() => installer.Apply(plan)); Assert.False(File.Exists(plan.ForwardPath));
        File.WriteAllText(plan.Path, "{"); Assert.ThrowsAny<JsonException>(() => installer.Plan("claude", true)); Assert.Equal("{", File.ReadAllText(plan.Path));
    }
}
