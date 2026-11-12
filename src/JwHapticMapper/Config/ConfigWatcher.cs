using System;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace JwHapticMapper.Config;

public sealed class ConfigWatcher : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _timer;
    private readonly object _gate = new();
    private bool _disposed;
    public ConfigWatcher(Action<AppConfig> reload)
    {
        _timer = new Timer(_ =>
        {
            lock (_gate)
            {
                if (_disposed) return;
                try
                {
                    var config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(Path.Combine(AppConfig.Folder, "config.json")), AppConfig.Options) ?? throw new JsonException("Empty configuration");
                    Validate(config);
                    reload(config);
                    AppLog.Write("Configuration reloaded");
                }
                catch (Exception ex) { AppLog.Write("External config rejected; retaining current configuration", ex); }
            }
        }, null, Timeout.Infinite, Timeout.Infinite);
        _watcher = new FileSystemWatcher(AppConfig.Folder, "config.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
        _watcher.Changed += Changed; _watcher.Created += Changed; _watcher.Renamed += Changed;
        _watcher.Error += (_, e) => AppLog.Write("Config watcher failed", e.GetException());
        _watcher.EnableRaisingEvents = true;
    }
    public static void Validate(AppConfig config)
    {
        if (config.Mappings == null) throw new JsonException("Mappings missing");
        var seen = new System.Collections.Generic.HashSet<Input.MouseEventKind>();
        foreach (var m in config.Mappings)
            if (m == null || !Enum.IsDefined(m.Event) || !seen.Add(m.Event) || string.IsNullOrWhiteSpace(m.Waveform) || m.MinIntervalMs < 0)
                throw new JsonException("Invalid or duplicate mapping");
    }
    private void Changed(object sender, FileSystemEventArgs e) { lock (_gate) { if (!_disposed) _timer.Change(300, Timeout.Infinite); } }
    public void Dispose() { lock (_gate) { if (_disposed) return; _disposed = true; _watcher.Dispose(); _timer.Dispose(); } }
}
