using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
namespace JwHapticMapper.UI.ViewModels;

public sealed record WaveformItem(string Id)
{
    public string Name => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Id.Replace('_', ' '));
    public string Group => Id switch
    {
        "subtle_collision" or "damp_collision" or "sharp_collision" or "damp_state_change" => "정밀 보조",
        "sharp_state_change" or "completed" or "mad" or "firework" => "진행 표시",
        "knock" or "ringing" or "jingle" => "알림", _ => "기타"
    };
}
public sealed record WaveformGroup(string Name, WaveformItem[] Items);
public sealed class WaveformsViewModel : ObservableObject
{
    public EditorWorkspace Editor { get; }
    private string _search = "";
    public string Search { get => _search; set { if (Set(ref _search, value)) { Raise(nameof(Groups)); Raise(nameof(Empty)); } } }
    public WaveformGroup[] Groups => new[] { "정밀 보조", "진행 표시", "알림", "기타" }.Select(g => new WaveformGroup(g, Editor.Waveforms.Select(n => new WaveformItem(n)).Where(w => w.Group == g && (w.Id.Contains(Search, StringComparison.OrdinalIgnoreCase) || w.Name.Contains(Search, StringComparison.OrdinalIgnoreCase))).ToArray())).Where(g => g.Items.Length > 0).ToArray();
    public bool Empty => Groups.Length == 0;
    public AsyncCommand PreviewCommand { get; }
    public WaveformsViewModel(EditorWorkspace editor)
    { Editor = editor; editor.Waveforms.CollectionChanged += (_, _) => { Raise(nameof(Groups)); Raise(nameof(Empty)); }; PreviewCommand = new(async id => await editor.Preview(new() { Waveform = (string)id! }), editor.Error); }
}
