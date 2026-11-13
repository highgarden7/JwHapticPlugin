using System.Windows;
using System.Windows.Controls;
using System.ComponentModel;
using JwHapticMapper.UI.ViewModels;
namespace JwHapticMapper.UI.Pages;
public partial class EventLogPage : Page
{
    public EventLogPage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is EventLogViewModel old) old.PropertyChanged -= SelectionChanged;
            if (e.NewValue is EventLogViewModel next) next.PropertyChanged += SelectionChanged;
            ConfigureDetails();
        };
        IsVisibleChanged += (_, _) => { if (DataContext is EventLogViewModel vm) vm.SetVisible(IsVisible); };
        Unloaded += (_, _) => { if (DataContext is EventLogViewModel vm) vm.SetVisible(false); };
    }
    private void ResultsLayout_SizeChanged(object sender, SizeChangedEventArgs e)
        => ConfigureDetails();
    private void SelectionChanged(object? sender, PropertyChangedEventArgs e)
    { if (e.PropertyName == nameof(EventLogViewModel.HasSelection)) ConfigureDetails(); }
    private void ConfigureDetails()
    {
        bool below = ResultsLayout.ActualWidth < 1000;
        bool show = DataContext is EventLogViewModel { HasSelection: true };
        DetailPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ResultsLayout.ColumnDefinitions[1].Width = new(!show || below ? 0 : 16);
        ResultsLayout.ColumnDefinitions[2].Width = new(!show || below ? 0 : 320);
        ResultsLayout.RowDefinitions[1].Height = new(show && below ? 12 : 0);
        ResultsLayout.RowDefinitions[2].Height = new(show && below ? 200 : 0);
        Grid.SetColumn(DetailPanel, below ? 0 : 2); Grid.SetRow(DetailPanel, below ? 2 : 0);
    }
}
