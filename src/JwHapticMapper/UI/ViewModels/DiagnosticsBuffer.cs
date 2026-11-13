using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Wpf.Ui.Controls;
using JwHapticMapper.Agents;
using JwHapticMapper.Haptics;
namespace JwHapticMapper.UI.ViewModels;

public sealed record DiagnosticReceipt(AgentEvent Event, string Json);
public sealed record DiagnosticItem(long Id, DateTimeOffset Time, EventResult Result, DiagnosticReceipt? Receipt, string TimeBasis);

// Display-only observer. Never called by the mouse hook or the haptic execution path.
public sealed class DiagnosticsBuffer
{
    public const int Capacity = 500;
    private readonly Queue<DiagnosticItem> _items = new();
    private readonly Queue<DiagnosticReceipt> _receipts = new();
    private HashSet<EventResult> _seen = new(ReferenceEqualityComparer.Instance);
    private readonly object _gate = new();
    private int _jsonChars;
    public long Revision { get; private set; }
    public void Observe(AgentPayload payload, AgentEvent input)
    {
        if (input.Kind == AgentEventKind.CancelSignal) return;
        lock (_gate)
        {
            _receipts.Enqueue(new(input, payload.Json)); _jsonChars += payload.Json.Length;
            while (_receipts.Count > Capacity || _jsonChars > 4 * 1024 * 1024) _jsonChars -= _receipts.Dequeue().Json.Length;
        }
    }
    public void Capture(EventResult[] newestFirst, DateTimeOffset? observedAt = null)
    {
        var now = observedAt ?? DateTimeOffset.Now;
        lock (_gate)
        {
            foreach (var result in newestFirst.Reverse().Where(r => !_seen.Contains(r) && r.Classification != "CancelSignal"))
            {
                // The legacy result model has no correlation id. Ambiguous receipts must never show another session's JSON.
                var matches = result.Source == null ? Array.Empty<DiagnosticReceipt>() : _receipts.Where(r =>
                    r.Event.Source == result.Source && r.Event.HookEvent == result.HookEvent && r.Event.ToolName == result.ToolName &&
                    r.Event.Project == result.Project && r.Event.Kind.ToString() == result.Classification &&
                    now - r.Event.ReceivedAt >= TimeSpan.Zero && now - r.Event.ReceivedAt < TimeSpan.FromSeconds(10)).ToArray();
                var receipt = matches.Length == 1 ? matches[0] : null;
                // Keep raw bodies in the bounded receipt cache, not in every display item.
                _items.Enqueue(new(++Revision, receipt?.Event.ReceivedAt.ToLocalTime() ?? now, result, receipt == null ? null : receipt with { Json = "" }, receipt == null ? "표시 계층 수집 시각 · 최대 250ms 간격" : "수신 후보 시각 · 공통 필드 일치로 연결 (상관 ID 없는 추정 연결)"));
                while (_items.Count > Capacity) _items.Dequeue();
            }
            _seen = new(newestFirst, ReferenceEqualityComparer.Instance);
        }
    }
    public DiagnosticItem[] Snapshot() { lock (_gate) return _items.ToArray(); }
    public string Raw(DiagnosticItem item)
    {
        lock (_gate) return item.Receipt == null ? "원본 연결 확인 불가 · 수집 전 이벤트이거나 동일 이벤트가 여러 번 수신되었습니다." : _receipts.FirstOrDefault(r => ReferenceEquals(r.Event, item.Receipt.Event))?.Json ?? "원본 캐시 보관 한도를 지나 JSON을 확인할 수 없습니다.";
    }
    public void Clear() { lock (_gate) { _items.Clear(); _receipts.Clear(); _jsonChars = 0; } }
}

public sealed class DiagnosticRow
{
    public DiagnosticItem Item { get; }
    public int Count { get; }
    public long StableId { get; }
    public DiagnosticRow(DiagnosticItem item, int count = 1, long? stableId = null) { Item = item; Count = count; StableId = stableId ?? item.Id; }
    public EventResult Data => Item.Result;
    public string Time => Item.Time.ToString("HH:mm:ss.fff");
    public string TimeBasis => Item.TimeBasis;
    public string Result => Data.Result;
    public string SourceKey => Data.Source ?? "mouse";
    public string Source => SourceKey switch { "claude" => "Claude", "codex" => "Codex", _ => "마우스" };
    public InputIcon Icon => SourceKey == "mouse" ? InputLabels.Icon("LeftDown") : new(SourceKey == "claude" ? SymbolRegular.Bot24 : SymbolRegular.Code24);
    public string Event => InputLabels.Name(Data.Event);
    public string Pattern => Data.Waveform;
    public string Latency => Data.LatencyMs?.ToString("F1") ?? "—";
    public string Badge => Count > 1 ? $"×{Count}" : "";
    public string Hook => Data.HookEvent ?? "—";
    public string Tool => string.IsNullOrEmpty(Data.ToolName) ? "—" : Data.ToolName;
    public string Session => Item.Receipt is { } receipt && receipt.Event.SessionId.Length > 0 ? receipt.Event.SessionId[..Math.Min(8, receipt.Event.SessionId.Length)] : "확인 불가";
    public string Project => string.IsNullOrEmpty(Data.Project) ? "—" : Data.Project;
    public string Mapping => Data.AppliedMapping ?? "—";
    public string Repeat => Data.Repeat ?? "";
    public string Reason => Data.DetailReason ?? (Data.Result switch
    {
        "ducked" => "에이전트 알림의 앞 공백·재생·뒤 정지 중 Low 요청 억제",
        "throttled" => "최소 간격 또는 휠 속도 정책에 의해 억제 · 원본 결과에 세부 구분 없음",
        "dropped" => "큐/유효 시간/중복 억제/취소에 의한 폐기 · 원본 결과에 세부 구분 없음",
        "disabled" => "비활성/일시 정지/매핑 없음/지원 불가 · 원본 결과에 세부 구분 없음",
        "error" => "전송·연결·파형 오류 · 파일 로그에서 상세 확인",
        _ => "전송됨"
    });
    public string ClassificationReason
    {
        get
        {
            if (Data.Source == null) return "마우스 이벤트";
            if (Data.Classification == "AgentQuestion" && Hook == "PreToolUse") return "질문 도구: " + Tool;
            if (Data.Classification == "AgentQuestion" && Hook == "Stop")
            {
                if (Item.Receipt != null)
                {
                    // The display item deliberately doesn't retain raw bodies. The classification itself is authoritative.
                    return "질문 휴리스틱 · Stop의 마지막 문장/전사 텍스트 판정";
                }
                return "질문 휴리스틱 · 원본 연결 확인 불가";
            }
            return (Data.Classification ?? "미분류") + " ← " + Hook;
        }
    }
    public static DiagnosticRow[] Group(IEnumerable<DiagnosticItem> items)
    {
        var groups = new List<DiagnosticRow>(); DiagnosticItem? previous = null;
        foreach (var item in items)
        {
            bool same = previous != null && item.Time - previous.Time <= TimeSpan.FromSeconds(1) && item.Time >= previous.Time &&
                item.Result.Source == previous.Result.Source && item.Result.Event == previous.Result.Event && item.Result.Waveform == previous.Result.Waveform && item.Result.Result == previous.Result.Result;
            if (same) groups[^1] = new(item, groups[^1].Count + 1, groups[^1].StableId); else groups.Add(new(item)); previous = item;
        }
        groups.Reverse(); return groups.ToArray();
    }
}
