using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using JwHapticMapper.Haptics;
using JwHapticMapper.UI.Pages;
using JwHapticMapper.UI.ViewModels;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;
using JwHapticMapper.Agents;
namespace JwHapticMapper.UI;

public partial class StatusWindow : FluentWindow
{
    public ShellViewModel ViewModel { get; }
    public StatusWindow(HapticDispatcher dispatcher, Action<bool> toggle, Func<Task<bool>> reconnect, AgentHttpServer? agentServer = null, Func<AgentTestRequest, Task>? sendAgentTest = null, DiagnosticsBuffer? diagnostics = null, bool persistDiagnosticFilters = true)
    {
        InitializeComponent();
        ViewModel = new(dispatcher, toggle, reconnect, () => Navigation.Navigate(typeof(WaveformsPage)), agentServer, plan => new HookPreviewWindow(plan) { Owner = this }.ShowDialog() == true, sendAgentTest, () => Navigation.Navigate(typeof(EventLogPage)), diagnostics, persistDiagnosticFilters ? System.IO.Path.Combine(Config.AppConfig.Folder, "diagnostics-ui.json") : null);
        ViewModel.EventLog.BackCommand = new(() => { if (!Navigation.GoBack()) Navigation.Navigate(typeof(SettingsPage)); });
        DataContext = ViewModel;
        Navigation.SetPageProviderService(new PageProvider(new Dictionary<Type, object>
        {
            [typeof(HomePage)] = new HomePage { DataContext = ViewModel.Home }, [typeof(RulesPage)] = new RulesPage { DataContext = ViewModel.Rules },
            [typeof(WaveformsPage)] = new WaveformsPage { DataContext = ViewModel.Waveforms }, [typeof(EventLogPage)] = new EventLogPage { DataContext = ViewModel.EventLog }, [typeof(SettingsPage)] = new SettingsPage { DataContext = ViewModel.Settings }, [typeof(IntegrationsPage)] = new IntegrationsPage { DataContext = ViewModel.Integrations }
        }));
        Closing += (_, e) => { e.Cancel = true; Hide(); };
        Loaded += (_, _) => { Navigation.Navigate(typeof(HomePage)); Refresh(); };
    }
    public void Reload() => ViewModel.Reload();
    public void Refresh() { ViewModel.CaptureDiagnostics(); if (IsVisible || !IsLoaded) ViewModel.Refresh(); }
    private sealed class PageProvider : INavigationViewPageProvider
    {
        private readonly Dictionary<Type, object> _pages;
        public PageProvider(Dictionary<Type, object> pages) => _pages = pages;
        public object? GetPage(Type pageType) => _pages.GetValueOrDefault(pageType);
    }
}
