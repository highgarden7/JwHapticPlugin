using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using JwHapticMapper.Input;
namespace JwHapticMapper.Config;

public enum TriggerType { LeftDown, LeftUp, RightDown, RightUp, MiddleDown, WheelUp, WheelDown, X1Down, X2Down, DoubleClick, LongPress, DragStart, DragEnd }
public enum Modifier { Ctrl, Shift, Alt }
public sealed class Trigger
{
    public TriggerType Type { get; set; }
    public List<Modifier> Modifiers { get; set; } = new();
    [JsonIgnore] public ModifierKeys Keys => Modifiers.Aggregate(ModifierKeys.None, (a, m) => a | (m switch { Modifier.Ctrl => ModifierKeys.Ctrl, Modifier.Shift => ModifierKeys.Shift, _ => ModifierKeys.Alt }));
    [JsonIgnore] public string Key => $"{Type}:{(int)Keys}";
}
public sealed class SequenceStep
{
    public string? Waveform { get; set; }
    public int? DelayMs { get; set; }
    [JsonIgnore] public string Description => Waveform ?? $"wait {DelayMs} ms";
}
public sealed class HapticAction
{
    public string? Waveform { get; set; }
    public List<SequenceStep>? Sequence { get; set; }
    [JsonIgnore] public IEnumerable<string> Waveforms => Sequence == null ? new[] { Waveform! } : Sequence.Where(s => s.Waveform != null).Select(s => s.Waveform!);
}
public sealed class Rule
{
    public Trigger Trigger { get; set; } = new();
    public HapticAction Action { get; set; } = new() { Waveform = "subtle_collision" };
    public bool Enabled { get; set; } = true;
    public int MinIntervalMs { get; set; } = 30;
}
public sealed class ProfileMatch { public List<string> ProcessNames { get; set; } = new(); }
public sealed class WheelSettings
{
    public int WindowMs { get; set; } = 200;
    public int SlowTicks { get; set; } = 4;
    public int StopMs { get; set; } = 150;
    public string? EndWaveform { get; set; }
}
public sealed class Profile
{
    public string Name { get; set; } = "Default";
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public ProfileMatch? Match { get; set; }
    public bool InheritDefault { get; set; } = true;
    public List<Rule> Rules { get; set; } = new();
    public WheelSettings Wheel { get; set; } = new();
    public int LongPressMs { get; set; } = 500;
    public int SequenceMaxMs { get; set; } = 1500;
}
public sealed class AppConfig
{
    public int Version { get; set; } = 2;
    public bool Enabled { get; set; } = true;
    public List<Profile> Profiles { get; set; } = new();
    public bool FullscreenAutoDisable { get; set; } = true;
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JwHapticMapper");
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };
    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Options), Options)!;
    [JsonIgnore] public Profile Default => Profiles.Single(p => p.Match == null);
    public static AppConfig Defaults() => new()
    {
        Profiles = new() { new Profile { Rules = Enum.GetValues<TriggerType>().Select(t => new Rule
        {
            Trigger = new() { Type = t }, Action = new() { Waveform = t == TriggerType.RightDown ? "damp_collision" : "subtle_collision" },
            Enabled = t is TriggerType.LeftDown or TriggerType.LeftUp or TriggerType.RightDown or TriggerType.WheelUp or TriggerType.WheelDown
        }).ToList() } }
    };
    public static AppConfig Parse(string json, out bool migrated)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        migrated = !root.TryGetProperty("version", out var version) || version.GetInt32() == 1;
        AppConfig config;
        if (migrated)
        {
            config = new() { Enabled = !root.TryGetProperty("enabled", out var enabled) || enabled.GetBoolean(), Profiles = new() { new Profile() } };
            foreach (var m in root.GetProperty("mappings").EnumerateArray())
            {
                if (!Enum.TryParse<TriggerType>(m.GetProperty("event").GetString(), out var type)) throw new JsonException("Invalid v1 event");
                config.Default.Rules.Add(new Rule { Trigger = new() { Type = type }, Action = new() { Waveform = m.GetProperty("waveform").GetString() }, Enabled = m.GetProperty("enabled").GetBoolean(), MinIntervalMs = m.GetProperty("minIntervalMs").GetInt32() });
            }
        }
        else config = JsonSerializer.Deserialize<AppConfig>(json, Options) ?? throw new JsonException("Empty config");
        config.Validate(); return config;
    }
    public static AppConfig Read(string folder)
    {
        string path = Path.Combine(folder, "config.json");
        var config = Parse(File.ReadAllText(path), out bool migrated);
        if (migrated)
        {
            string backup = Path.Combine(folder, "config.v1.bak");
            if (!File.Exists(backup)) File.Copy(path, backup);
            config.Save(folder); AppLog.Write("Migrated v1 config to v2; original retained as config.v1.bak");
        }
        return config;
    }
    public static AppConfig Load()
    {
        Directory.CreateDirectory(Folder);
        if (!File.Exists(Path.Combine(Folder, "config.json"))) { var config = Defaults(); config.Save(); return config; }
        try { return Read(Folder); }
        catch (Exception ex) { AppLog.Write("Invalid config; using defaults, original retained", ex); return Defaults(); }
    }
    public void Save(string? folder = null)
    {
        Validate(); folder ??= Folder; Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "config.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, Options)); File.Move(path + ".tmp", path, true);
    }
    public void Validate(IReadOnlyCollection<string>? waveforms = null)
    {
        if (Version != 2 || Profiles == null || Profiles.Count is < 1 or > 64 || Profiles.Any(p => p == null) || Profiles.Count(p => p.Match == null) != 1) throw new JsonException("Exactly one Default profile required (version 2)");
        if (Default.Name != "Default" || Profiles.Any(p => string.IsNullOrWhiteSpace(p.Name)) || Profiles.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)) throw new JsonException("Profile names must be unique; unmatched profile must be named Default");
        var processes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Profiles)
        {
            if (p.Match != null && (p.Match.ProcessNames == null || p.Match.ProcessNames.Count == 0 || p.Match.ProcessNames.Any(n => string.IsNullOrWhiteSpace(n) || Path.GetFileName(n) != n || !processes.Add(n)))) throw new JsonException("Process names must be unique filenames");
            if (p.Rules == null || p.Rules.Count > 256 || p.LongPressMs is < 50 or > 10000 || p.SequenceMaxMs is < 1 or > 10000 || p.Wheel == null || p.Wheel.WindowMs is < 20 or > 5000 || p.Wheel.SlowTicks is < 1 or > 1000 || p.Wheel.StopMs is < 20 or > 5000) throw new JsonException("Invalid profile thresholds");
            if (p.Wheel.EndWaveform != null && (string.IsNullOrWhiteSpace(p.Wheel.EndWaveform) || (waveforms != null && !waveforms.Contains(p.Wheel.EndWaveform)))) throw new JsonException("Unknown wheel end waveform");
            var keys = new HashSet<string>();
            foreach (var r in p.Rules)
            {
                if (r == null || r.Trigger == null || r.Trigger.Modifiers == null || !Enum.IsDefined(r.Trigger.Type) || r.Trigger.Modifiers.Any(m => !Enum.IsDefined(m)) || r.Trigger.Modifiers.Distinct().Count() != r.Trigger.Modifiers.Count || !keys.Add(r.Trigger.Key) || r.MinIntervalMs is < 0 or > 60000) throw new JsonException("Invalid or duplicate trigger/modifiers; interval must be 0–60000");
                ValidateAction(r.Action, Default.SequenceMaxMs, waveforms);
            }
        }
    }
    public static void ValidateAction(HapticAction action, int maxMs, IReadOnlyCollection<string>? waveforms = null)
    {
        if (action == null || (action.Waveform == null) == (action.Sequence == null)) throw new JsonException("Choose exactly one waveform or sequence");
        if (action.Sequence != null && (action.Sequence.Count is < 1 or > 128 || action.Sequence.Any(s => s == null || (s.Waveform == null) == (s.DelayMs == null) || s.DelayMs is < 0) || action.Sequence.Sum(s => (long)(s.DelayMs ?? 0)) > maxMs)) throw new JsonException("Invalid sequence or total delay exceeds limit");
        foreach (string waveform in action.Waveforms) if (string.IsNullOrWhiteSpace(waveform) || (waveforms != null && !waveforms.Contains(waveform))) throw new JsonException($"Unknown waveform: {waveform}");
    }
}
