using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace JwHapticMapper.Agents;

public sealed record HookChangePlan(string Source, string Path, string? Before, string After, string ForwardPath, string? ForwardBefore, bool Install, string ForwardAfter = HookInstaller.ForwardScript)
{
    public string Preview => $"{Path}\n수정 전 타임스탬프 백업을 만듭니다. 다른 설정/hook은 보존합니다.\n\n변경 전 JSON:\n{Before ?? "(파일 없음)"}\n\n변경 후 JSON:\n{After}\n\n전달 스크립트: {ForwardPath}\n" + (Install ? ForwardAfter : "설정의 JwHapticMapper 항목만 제거합니다. 공용 전달 스크립트는 보존합니다.");
}
public sealed class HookInstaller
{
    public const string Marker = "JwHapticMapper:agent-hooks:v1";
    private readonly string _home, _forward;
    private readonly string _forwardScript;
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    public HookInstaller(string? home = null, string? forwardFolder = null, int port = 47801)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        _forwardScript = ForwardScript.Replace("http://127.0.0.1:47801", "http://127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _home = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _forward = System.IO.Path.Combine(forwardFolder ?? System.IO.Path.Combine(Config.AppConfig.Folder, "Hooks"), "JwHapticMapper-forward.ps1");
    }
    public string ConfigPath(string source) => System.IO.Path.Combine(_home, source == "claude" ? ".claude" : source == "codex" ? ".codex" : throw new ArgumentException("Unknown source"), source == "claude" ? "settings.json" : "hooks.json");
    public bool IsInstalled(string source)
    {
        try { return File.Exists(ConfigPath(source)) && (JsonNode.Parse(File.ReadAllText(ConfigPath(source))) as JsonObject)?["hooks"] is JsonObject hooks && hooks.Any(e => e.Value is JsonArray groups && groups.Any(g => g is JsonObject obj && obj["hooks"] is JsonArray handlers && handlers.Any(IsOwned))); }
        catch { return false; }
    }
    public static bool IsOwned(JsonNode? handler) => handler is JsonObject obj && obj["type"]?.ToString() == "command" && (obj["command"]?.ToString().Contains("& rem " + Marker, StringComparison.Ordinal) == true || obj["commandWindows"]?.ToString().Contains("& rem " + Marker, StringComparison.Ordinal) == true);
    public string Command(string source)
    {
        ConfigPath(source); // Validate the source before constructing a fixed local URL/script invocation.
        string call = "try { & '" + _forward.Replace("'", "''") + "' -Source '" + source + "' } catch {} ; exit 0";
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(call));
        return "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand " + encoded + " >nul 2>&1 & rem " + Marker + "\"";
    }
    public HookChangePlan Plan(string source, bool install, Config.AgentMappings? mappings = null)
    {
        string path = ConfigPath(source); string? before = File.Exists(path) ? File.ReadAllText(path) : null;
        var root = before == null ? new JsonObject() : JsonNode.Parse(before) as JsonObject ?? throw new JsonException("Hook settings must be a JSON object");
        var original = root.DeepClone();
        if (root["hooks"] != null && root["hooks"] is not JsonObject) throw new JsonException("hooks must be an object; refusing to replace it");
        var hooks = root["hooks"] as JsonObject ?? new JsonObject();
        if (root["hooks"] == null && install) root["hooks"] = hooks;
        foreach (var pair in hooks.ToArray())
        {
            if (pair.Value is not JsonArray groups) throw new JsonException($"hooks.{pair.Key} must be an array; refusing to rewrite it");
            foreach (var group in groups.ToArray())
            {
                if (group is not JsonObject obj || obj["hooks"] is not JsonArray handlers) continue;
                bool removed = false;
                foreach (var handler in handlers.ToArray()) if (IsOwned(handler)) { handlers.Remove(handler); removed = true; }
                if (removed && handlers.Count == 0 && obj.All(p => p.Key is "matcher" or "hooks")) groups.Remove(group);
            }
        }
        if (install)
        {
            var events = (source == "claude" ? new[] { "Stop", "Notification", "PreToolUse", "SubagentStop", "PostToolUse", "UserPromptSubmit" } : new[] { "Stop", "PermissionRequest", "PreToolUse", "PostToolUse", "UserPromptSubmit" }).Concat(Config.AgentEventCatalog.Raw.Where(e => e.Supports(source) && mappings?.For(source).TryGetValue(e.Key, out var entry) == true && entry.Mode != Config.AgentMappingMode.off && (entry.Mode == Config.AgentMappingMode.custom && entry.Action != null || entry.Conditions.Count > 0)).Select(e => e.HookName)).Distinct();
            foreach (string ev in events)
            {
                var handler = new JsonObject { ["type"] = "command", ["command"] = Command(source), ["timeout"] = 3 };
                if (source == "claude") handler["shell"] = "powershell";
                else handler["commandWindows"] = Command(source);
                var group = new JsonObject { ["hooks"] = new JsonArray(handler) };
                if (ev == "PreToolUse") group["matcher"] = source == "claude" ? "AskUserQuestion" : AgentEventClassifier.CodexQuestionMatcher;
                var groups = hooks[ev] as JsonArray ?? new JsonArray(); if (hooks[ev] == null) hooks[ev] = groups;
                groups.Add(group);
            }
        }
        string after = JsonNode.DeepEquals(original, root) && before != null ? before : root.ToJsonString(Pretty);
        return new(source, path, before, after, _forward, File.Exists(_forward) ? File.ReadAllText(_forward) : null, install, _forwardScript);
    }
    public void Apply(HookChangePlan plan)
    {
        if (plan.Path != ConfigPath(plan.Source) || plan.ForwardPath != _forward || plan.ForwardAfter != _forwardScript) throw new InvalidOperationException("Unexpected hook plan paths/script");
        string? current = File.Exists(plan.Path) ? File.ReadAllText(plan.Path) : null;
        if (current != plan.Before || (File.Exists(_forward) ? File.ReadAllText(_forward) : null) != plan.ForwardBefore) throw new IOException("미리보기 이후 파일이 변경되었습니다. 다시 미리보기를 열어주세요.");
        if (plan.Install && plan.ForwardBefore != _forwardScript) WriteBackedUp(_forward, _forwardScript);
        if (plan.Before != plan.After) WriteBackedUp(plan.Path, plan.After);
    }
    private static void WriteBackedUp(string path, string text)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Copy(path, path + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..6]);
        string temporary = path + ".JwHapticMapper-" + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, text, new UTF8Encoding(false)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public const string ForwardScript = """
param([ValidateSet('claude','codex')][string]$Source)
$ErrorActionPreference = 'SilentlyContinue'
$process = $null
try {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = Join-Path $env:SystemRoot 'System32\curl.exe'
    $info.Arguments = '-s -m 1 -X POST http://127.0.0.1:47801/agent/' + $Source + ' -H "Content-Type: application/json" --data-binary @-'
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $info
    [void]$process.Start()
    $out = $process.StandardOutput.ReadToEndAsync()
    $err = $process.StandardError.ReadToEndAsync()
    [Console]::OpenStandardInput().CopyTo($process.StandardInput.BaseStream)
    $process.StandardInput.Close()
    if (-not $process.WaitForExit(1300)) { try { $process.Kill() } catch {} }
} catch {} finally { if ($process) { $process.Dispose() } }
exit 0
""";
}
