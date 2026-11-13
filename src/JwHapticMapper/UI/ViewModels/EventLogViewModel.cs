using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Diagnostics;
using System.Windows;
using JwHapticMapper.Config;
using JwHapticMapper.Haptics;
namespace JwHapticMapper.UI.ViewModels;

public sealed class ResultFilter : ObservableObject
{
    private bool _selected;
    public string Name { get; }
    public string Label { get; }
    public bool Selected { get => _selected; set { if (Set(ref _selected, value)) Changed?.Invoke(); } }
    public event Action? Changed;
    public ResultFilter(string name, string? label = null, bool selected = true) { Name = name; Label = label ?? name; _selected = selected; }
}
public sealed class DiagnosticFilters
{
    public string[] Sources { get; set; } = { "mouse", "claude", "codex" };
    public string[] Results { get; set; } = { "normal", "problems", "disabled" };
    public bool MouseProblemsOnly { get; set; } = true;
    public string Search { get; set; } = "";
}
public sealed class EventLogViewModel : ObservableObject
{
    public DiagnosticsBuffer Buffer { get; }
    private readonly string? _statePath;
    private DiagnosticRow[] _rows = Array.Empty<DiagnosticRow>();
    private bool _visible, _paused, _mouseProblems = true, _filterDirty, _needsSync = true, _rawExpanded;
    private string _search = "";
    private long _displayedRevision;
    private DateTimeOffset _lastFlush = DateTimeOffset.MinValue;
    private DiagnosticRow? _selected;
    public ResultFilter[] Sources { get; } = { new("mouse", "마우스"), new("claude", "Claude"), new("codex", "Codex") };
    public ResultFilter[] Filters { get; } = { new("normal", "정상"), new("problems", "문제"), new("disabled", "비활성") };
    public DiagnosticRow[] Rows => _rows;
    public bool Empty => Rows.Length == 0;
    public bool Visible => _visible;
    public bool Paused { get => _paused; set { if (Set(ref _paused, value)) { Raise(nameof(PauseLabel)); if (!value) _needsSync = true; Flush(force: true); } } }
    public string PauseLabel => Paused ? "재개" : "일시정지";
    public string NewEvents => Buffer.Revision > _displayedRevision ? $"새 이벤트 {Buffer.Revision - _displayedRevision}개" : "";
    public string BufferStatus => $"표시 {Rows.Length}행 · 버퍼 {Buffer.Snapshot().Length}/500";
    public bool MouseProblemsOnly { get => _mouseProblems; set { if (Set(ref _mouseProblems, value)) Changed(); } }
    public string Search { get => _search; set { if (Set(ref _search, value)) Changed(); } }
    public DiagnosticRow? Selected { get => _selected; set { bool different = _selected?.StableId != value?.StableId; if (Set(ref _selected, value)) { if (different) RawExpanded = false; Raise(nameof(HasSelection)); Raise(nameof(RawJson)); Raise(nameof(RawPreview)); Raise(nameof(CanCopy)); Raise(nameof(ClassificationReason)); CopyCommand?.Refresh(); } } }
    public bool HasSelection => Selected != null;
    public bool RawExpanded { get => _rawExpanded; set => Set(ref _rawExpanded, value); }
    public string RawJson => Selected == null ? "행을 선택하세요." : Buffer.Raw(Selected.Item);
    public string RawPreview { get { string json = RawJson; return json.Length <= 32000 ? json : json[..32000] + "\n… 표시 길이 제한 · 복사는 원본 전체를 복사합니다."; } }
    public bool CanCopy => Selected?.Item.Receipt != null && RawJson.TrimStart().StartsWith('{');
    public string ClassificationReason
    {
        get
        {
            if (Selected == null) return "—";
            if (Selected.Data.Classification == "AgentQuestion" && Selected.Hook == "Stop" && CanCopy)
                try
                {
                    using var doc = JsonDocument.Parse(RawJson);
                    string text = Agents.AgentEventClassifier.Text(doc.RootElement, "last_assistant_message").TrimEnd();
                    if (text.EndsWith('?')) return "질문 휴리스틱: '?'로 끝남 · 수신 후보 원문 기준";
                    if (text.EndsWith('？')) return "질문 휴리스틱: '？'로 끝남 · 수신 후보 원문 기준";
                }
                catch (JsonException) { }
            return Selected.ClassificationReason;
        }
    }
    public RelayCommand PauseCommand { get; }
    public RelayCommand ClearCommand { get; }
    public RelayCommand BackCommand { get; set; } = new(() => { });
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand CopyCommand { get; }
    public EventLogViewModel(DiagnosticsBuffer? buffer = null, string? statePath = null)
    {
        Buffer = buffer ?? new(); _statePath = statePath;
        if (statePath != null) Load();
        foreach (var filter in Sources.Concat(Filters)) filter.Changed += Changed;
        PauseCommand = new(() => Paused = !Paused);
        ClearCommand = new(() => { Buffer.Clear(); _displayedRevision = Buffer.Revision; _rows = Array.Empty<DiagnosticRow>(); Selected = null; NotifyRows(); });
        OpenFolderCommand = new(() => { try { string folder = Path.Combine(AppConfig.Folder, "logs"); Directory.CreateDirectory(folder); Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true }); } catch (Exception ex) { AppLog.Write("Diagnostics log folder open failed", ex); } });
        CopyCommand = new(() => { try { if (CanCopy) Clipboard.SetText(RawJson); } catch (Exception ex) { AppLog.Write("Diagnostics copy failed", ex); } }, () => CanCopy);
    }
    private void Changed() { _filterDirty = _needsSync = true; }
    public void SetVisible(bool visible)
    {
        _visible = visible; if (visible) _needsSync = true; Flush(force: true);
    }
    public void OpenSource(string source)
    {
        foreach (var filter in Sources) filter.Selected = filter.Name == source;
        foreach (var filter in Filters) filter.Selected = true;
        Search = ""; _needsSync = true;
    }
    // Compatibility entry point for rendering/smoke fixtures. Runtime uses CaptureDiagnostics on the 250ms shell timer.
    public void Update(EventResult[] results) { Buffer.Capture(results); Flush(); }
    public void Flush(bool force = false, DateTimeOffset? time = null)
    {
        var now = time ?? DateTimeOffset.UtcNow;
        if (!force && now - _lastFlush < TimeSpan.FromMilliseconds(250)) return;
        _lastFlush = now;
        if (_filterDirty) { Save(); _filterDirty = false; }
        if (!_visible) return; // no Rows or row collection notifications for hidden pages
        Raise(nameof(NewEvents));
        if (Paused) return;
        if (!_needsSync && _displayedRevision == Buffer.Revision) return;
        long? selection = Selected?.StableId;
        _rows = DiagnosticRow.Group(Buffer.Snapshot()).Where(Matches).ToArray();
        _displayedRevision = Buffer.Revision; _needsSync = false;
        Selected = selection == null ? null : _rows.FirstOrDefault(r => r.StableId == selection);
        NotifyRows();
    }
    private void NotifyRows() { Raise(nameof(Rows)); Raise(nameof(Empty)); Raise(nameof(NewEvents)); Raise(nameof(BufferStatus)); }
    private bool Matches(DiagnosticRow row)
    {
        if (!Sources.Any(f => f.Name == row.SourceKey && f.Selected)) return false;
        bool problem = row.Result is "error" or "dropped" or "ducked" or "throttled";
        if (MouseProblemsOnly && row.SourceKey == "mouse" && !problem) return false;
        string group = row.Result is "sent" or "pending" or "acknowledged" or "cancelled" or "expired" or "reminded" ? "normal" : problem ? "problems" : "disabled";
        if (!Filters.Any(f => f.Name == group && f.Selected)) return false;
        return Search.Length == 0 || (row.Event + " " + row.Data.Event + " " + row.Pattern + " " + row.Project).Contains(Search, StringComparison.OrdinalIgnoreCase);
    }
    private void Load()
    {
        try
        {
            if (!File.Exists(_statePath)) return;
            var state = JsonSerializer.Deserialize<DiagnosticFilters>(File.ReadAllText(_statePath!)) ?? new();
            foreach (var f in Sources) f.Selected = state.Sources?.Contains(f.Name) == true;
            foreach (var f in Filters) f.Selected = state.Results?.Contains(f.Name) == true;
            _mouseProblems = state.MouseProblemsOnly; _search = state.Search ?? "";
        }
        catch (Exception ex) { AppLog.Write("Diagnostics filters load failed", ex); }
    }
    private void Save()
    {
        if (_statePath == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            File.WriteAllText(_statePath + ".tmp", JsonSerializer.Serialize(new DiagnosticFilters { Sources = Sources.Where(f => f.Selected).Select(f => f.Name).ToArray(), Results = Filters.Where(f => f.Selected).Select(f => f.Name).ToArray(), MouseProblemsOnly = MouseProblemsOnly, Search = Search }));
            File.Move(_statePath + ".tmp", _statePath, true);
        }
        catch (Exception ex) { AppLog.Write("Diagnostics filters save failed", ex); }
    }
}
