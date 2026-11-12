using System;
using System.IO;

namespace JwHapticMapper.Config;

public static class AppLog
{
    private static readonly object Gate = new();
    public static void Write(string message, Exception? exception = null)
    {
        try
        {
            lock (Gate)
            {
                string folder = Path.Combine(AppConfig.Folder, "logs");
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, $"{DateTime.Now:yyyy-MM-dd}.log"), $"{DateTimeOffset.Now:O} {message} {exception}\n");
            }
        }
        catch { /* Logging failure must never affect input or shutdown. */ }
    }
}
