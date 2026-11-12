using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using JwHapticMapper.Input;

namespace JwHapticMapper.Config;

public sealed class Mapping
{
    public MouseEventKind Event { get; set; }
    public string Waveform { get; set; } = "subtle_collision";
    public bool Enabled { get; set; }
    public int MinIntervalMs { get; set; } = 30;
    [JsonIgnore] public bool Available { get; set; } = true;
    [JsonIgnore] public bool Active => Enabled && Available;
}

public sealed class AppConfig
{
    public bool Enabled { get; set; } = true;
    public List<Mapping> Mappings { get; set; } = new();
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JwHapticMapper");
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    public static AppConfig Defaults() => new() { Mappings = Enum.GetValues<MouseEventKind>().Select(e => new Mapping
    {
        Event = e, Waveform = e == MouseEventKind.RightDown ? "damp_collision" : "subtle_collision",
        Enabled = e is MouseEventKind.LeftDown or MouseEventKind.LeftUp or MouseEventKind.RightDown or MouseEventKind.WheelUp or MouseEventKind.WheelDown
    }).ToList() };
    public static AppConfig Load()
    {
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, "config.json");
        if (!File.Exists(path)) { var defaults = Defaults(); defaults.Save(); return defaults; }
        try
        {
            var config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), Options) ?? throw new JsonException("Empty config");
            if (config.Mappings == null || config.Mappings.Any(m => m == null || !Enum.IsDefined(m.Event) || string.IsNullOrWhiteSpace(m.Waveform) || m.MinIntervalMs < 0)
                || config.Mappings.GroupBy(m => m.Event).Any(g => g.Count() > 1)) throw new JsonException("Invalid or duplicate mappings");
            return config;
        }
        catch (Exception ex) { AppLog.Write("Invalid config; using defaults (original retained)", ex); return Defaults(); }
    }
    public void Save()
    {
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, "config.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, Options));
        File.Move(path + ".tmp", path, true);
    }
}
