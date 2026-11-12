using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using JwHapticMapper.Config;
using JwHapticMapper.Input;

namespace JwHapticMapper.Haptics;

public sealed record EventResult(string Event, string Waveform, double? LatencyMs, string Result);
public sealed record StatusSnapshot(string Connection, EventResult[] Recent, double Average, double Maximum, int Samples, long Dropped);

public sealed class HapticDispatcher
{
    private readonly HttpClient _http;
    private AppConfig _config;
    private readonly ChannelReader<MouseEvent> _reader;
    private readonly object _gate = new();
    private readonly Queue<EventResult> _recent = new();
    private readonly Queue<double> _latencies = new();
    private readonly Dictionary<MouseEventKind, long> _last = new();
    private string _connection = "disconnected";
    private long _dropped;
    private string[] _waveforms = Array.Empty<string>();
    public string[] Waveforms { get { lock (_gate) return (string[])_waveforms.Clone(); } }
    public AppConfig ConfigSnapshot() { lock (_gate) return JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(_config, AppConfig.Options), AppConfig.Options)!; }
    public void Apply(AppConfig config) { lock (_gate) { _config = config; foreach (var m in config.Mappings) m.Available = _waveforms.Contains(m.Waveform); } SetEnabled(config.Enabled); }
    public async Task PreviewAsync(string waveform)
    {
        try { if (!Waveforms.Contains(waveform)) throw new ArgumentException("Unknown waveform"); using var response = await _http.PostAsync("haptic/" + Uri.EscapeDataString(waveform), null); response.EnsureSuccessStatusCode(); }
        catch (Exception ex) { AppLog.Write("Preview failed", ex); }
    }
    private int _enabled;
    private long _enabledSince = Stopwatch.GetTimestamp();
    public bool Enabled => Volatile.Read(ref _enabled) != 0;
    public HapticDispatcher(HttpClient http, AppConfig config, ChannelReader<MouseEvent> reader)
    { _http = http; _config = config; _reader = reader; _enabled = config.Enabled ? 1 : 0; }
    public void SetEnabled(bool enabled)
    {
        Interlocked.Exchange(ref _enabledSince, Stopwatch.GetTimestamp());
        Volatile.Write(ref _enabled, enabled ? 1 : 0);
    }
    public void CountDropped() => Interlocked.Increment(ref _dropped);
    private readonly Channel<MouseEvent> _overflow = Channel.CreateBounded<MouseEvent>(new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest, AllowSynchronousContinuations = false });
    public void Dropped(MouseEvent input) { CountDropped(); _overflow.Writer.TryWrite(input); }
    public StatusSnapshot Snapshot()
    {
        lock (_gate) return new(_connection, _recent.Reverse().ToArray(), _latencies.Count == 0 ? 0 : _latencies.Average(),
            _latencies.Count == 0 ? 0 : _latencies.Max(), _latencies.Count, Interlocked.Read(ref _dropped));
    }
    private void Connection(string value) { lock (_gate) _connection = value; }
    private void Record(MouseEvent input, Mapping? mapping, double? latency, string result)
    {
        lock (_gate)
        {
            _recent.Enqueue(new(input.Kind.ToString(), mapping?.Waveform ?? "—", latency, result));
            while (_recent.Count > 200) _recent.Dequeue();
            if (latency.HasValue)
            {
                _latencies.Enqueue(latency.Value);
                while (_latencies.Count > 100) _latencies.Dequeue();
            }
        }
    }
    private async Task<bool> ProbeAsync(CancellationToken token)
    {
        try
        {
            using var health = await _http.GetAsync("health", token);
            health.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await health.Content.ReadAsStringAsync(token));
            if (!json.RootElement.GetProperty("ok").GetBoolean()) throw new HttpRequestException("Health ok=false");
            using var response = await _http.GetAsync("waveforms", token);
            response.EnsureSuccessStatusCode();
            var names = JsonSerializer.Deserialize<string[]>(await response.Content.ReadAsStringAsync(token)) ?? throw new JsonException("Missing waveforms");
            var allowed = new HashSet<string>(names, StringComparer.Ordinal);
            lock (_gate)
            {
                _waveforms = names;
                foreach (var mapping in _config.Mappings)
                {
                    bool available = allowed.Contains(mapping.Waveform);
                    if (!available && mapping.Available) AppLog.Write($"WARNING: unknown waveform '{mapping.Waveform}' for {mapping.Event}; mapping disabled until available");
                    mapping.Available = available;
                }
            }
            Connection("connected");
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { AppLog.Write("Plugin probe failed; disconnected", ex); Connection("disconnected"); return false; }
    }
    public Mapping[] MappingSnapshot()
    {
        lock (_gate) return _config.Mappings.Select(m => new Mapping { Event = m.Event, Waveform = m.Waveform, Enabled = m.Enabled, Available = m.Available, MinIntervalMs = m.MinIntervalMs }).ToArray();
    }
    public async Task RunAsync(CancellationToken token)
    {
        try
        {
            bool connected = false;
            long nextProbe = 0;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(5));
            while (await timer.WaitForNextTickAsync(token))
            {
                while (_overflow.Reader.TryRead(out var dropped)) Record(dropped, null, null, "dropped");
                if (Stopwatch.GetTimestamp() >= nextProbe)
                {
                    connected = await ProbeAsync(token);
                    nextProbe = Stopwatch.GetTimestamp() + 2 * Stopwatch.Frequency;
                }
                // Bound each batch so even continuous wheel input cannot starve probes.
                for (int i = 0; i < 32 && _reader.TryRead(out var input); i++)
                {
                    Mapping? mapping; lock (_gate) mapping = _config.Mappings.Find(m => m.Event == input.Kind);
                    if (input.AgeMs > 150) { CountDropped(); Record(input, mapping, null, "dropped"); continue; }
                    if (!Enabled || input.Timestamp < Interlocked.Read(ref _enabledSince) || mapping?.Active != true)
                    { Record(input, mapping, null, "disabled"); continue; }
                    if (!connected) { Record(input, mapping, null, "error"); continue; }
                    if (_last.TryGetValue(input.Kind, out long last) && Stopwatch.GetElapsedTime(last).TotalMilliseconds < mapping.MinIntervalMs)
                    { Record(input, mapping, null, "throttled"); continue; }
                    _last[input.Kind] = Stopwatch.GetTimestamp();
                    try
                    {
                        using var response = await _http.PostAsync("haptic/" + Uri.EscapeDataString(mapping.Waveform), null, token);
                        double latency = input.AgeMs;
                        if (response.StatusCode == HttpStatusCode.NotFound)
                        {
                            lock (_gate) mapping.Available = false;
                            AppLog.Write($"WARNING: waveform {mapping.Waveform} returned 404; mapping disabled");
                            Record(input, mapping, latency, "error");
                        }
                        else { response.EnsureSuccessStatusCode(); Record(input, mapping, latency, "sent"); }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        AppLog.Write("Haptic request failed; disconnected", ex);
                        connected = false; Connection("disconnected"); Record(input, mapping, null, "error");
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Connection("dispatcher error"); AppLog.Write("Dispatcher failed", ex); }
    }
}
