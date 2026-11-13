using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using JwHapticMapper.Config;
namespace JwHapticMapper.Agents;

public static class AgentTranscriptReader
{
    public static string ReadLastAssistant(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || !path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return "";
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int count = (int)Math.Min(file.Length, 2 * 1024 * 1024); bool tail = file.Length > count;
            file.Seek(-count, SeekOrigin.End); var bytes = new byte[count]; int read = 0;
            while (read < count) { int size = file.Read(bytes, read, count - read); if (size == 0) break; read += size; }
            return LastAssistantFromJsonl(Encoding.UTF8.GetString(bytes, 0, read), tail);
        }
        catch (Exception ex) { AppLog.Write("Claude transcript fallback failed; classifying Stop as done", ex); return ""; }
    }
    public static string LastAssistantFromJsonl(string jsonl, bool skipFirst = false)
    {
        string last = ""; bool first = true;
        foreach (string line in jsonl.Split('\n'))
        {
            if (first && skipFirst) { first = false; continue; } first = false;
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                if (AgentEventClassifier.Text(root, "type") != "assistant" || !root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("content", out var content)) continue;
                string text = content.ValueKind == JsonValueKind.String ? content.GetString() ?? "" : content.ValueKind == JsonValueKind.Array ? string.Join("\n", content.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.Object && AgentEventClassifier.Text(b, "type") == "text").Select(b => AgentEventClassifier.Text(b, "text"))) : "";
                if (!string.IsNullOrWhiteSpace(text)) last = text;
            }
            catch (JsonException) { }
        }
        return last;
    }
}
