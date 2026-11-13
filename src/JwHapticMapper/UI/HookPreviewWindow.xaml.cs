using System.Windows;
using JwHapticMapper.Agents;
namespace JwHapticMapper.UI;
public partial class HookPreviewWindow : Wpf.Ui.Controls.FluentWindow
{
    public HookPreviewWindow(HookChangePlan plan) { InitializeComponent(); PreviewText.Text = plan.Preview; ApplyButton.Content = new System.Windows.Controls.TextBlock { Text = plan.Install ? "확인 후 설치" : "확인 후 제거", Foreground = (System.Windows.Media.Brush)FindResource("BackgroundBrush") }; }
    private void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
