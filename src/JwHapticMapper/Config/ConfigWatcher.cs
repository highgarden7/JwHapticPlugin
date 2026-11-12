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
                    var config = AppConfig.Read(AppConfig.Folder);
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
        config.Validate();
    }
    private void Changed(object sender, FileSystemEventArgs e) { lock (_gate) { if (!_disposed) _timer.Change(300, Timeout.Infinite); } }
    public void Dispose() { lock (_gate) { if (_disposed) return; _disposed = true; _watcher.Dispose(); _timer.Dispose(); } }
}
