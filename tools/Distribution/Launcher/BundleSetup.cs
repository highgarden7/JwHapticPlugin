using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Net.Http;
using JwHapticMapper.Config;

namespace JwHapticDistribution;

internal static class BundleSetup
{
    public static void Verify(string root)
    {
        foreach (string path in new[] { "App/JwHapticMapper.exe", "App/JwHapticMapper.runtimeconfig.json", "Setup/Start-JwHaptic.exe", "Bootstrap.ps1", "START-JwHaptic.cmd", "Plugin/JwHaptic_1_0.lplug4", "Preset/config.json" })
            if (!File.Exists(Path.Combine(root, path))) throw new FileNotFoundException("ZIP 파일을 먼저 모두 압축 해제해 주세요.", path);
        var preset = AppConfig.Parse(File.ReadAllText(Path.Combine(root, "Preset/config.json")), out bool migrated);
        if (migrated || preset.Version != 2) throw new InvalidDataException("v2 프리셋이 필요합니다.");
        using var runtime = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "App/JwHapticMapper.runtimeconfig.json")));
        var options = runtime.RootElement.GetProperty("runtimeOptions");
        if (options.TryGetProperty("includedFrameworks", out _) || !options.GetProperty("frameworks").EnumerateArray().Any(f => f.GetProperty("name").GetString() == "Microsoft.WindowsDesktop.App")) throw new InvalidDataException(".NET Desktop Runtime 외부 설치형 빌드가 아닙니다.");
        if (File.Exists(Path.Combine(root, "App/coreclr.dll"))) throw new InvalidDataException("런타임이 잘못 포함되었습니다.");
    }
    public static bool PreparePreset(string source, string folder)
    {
        AppConfig.Parse(File.ReadAllText(source), out _);
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, "config.json");
        if (File.Exists(target)) return false;
        string temporary = Path.Combine(folder, "config.setup." + Guid.NewGuid().ToString("N") + ".tmp");
        File.Copy(source, temporary);
        try
        {
            try { File.Move(temporary, target, false); return true; }
            catch (IOException) when (File.Exists(target)) { return false; }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public static async Task<bool> Healthy(HttpClient http, CancellationToken token)
    {
        try
        {
            using var response = await http.GetAsync("health", token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            if (!json.RootElement.GetProperty("ok").GetBoolean()) return false;
            using var namesResponse = await http.GetAsync("waveforms", token);
            namesResponse.EnsureSuccessStatusCode();
            var names = JsonSerializer.Deserialize<string[]>(await namesResponse.Content.ReadAsStringAsync(token));
            return names?.Contains("subtle_collision", StringComparer.Ordinal) == true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { return false; }
    }
}
