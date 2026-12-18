using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using JwHapticMapper.Config;
using JwHapticMapper.Haptics;
using JwHapticMapper.Input;
using JwHapticMapper.UI;
using JwHapticMapper.UI.ViewModels;
using JwHapticMapper.Agents;
using Forms = System.Windows.Forms;

namespace JwHapticMapper;

public partial class App : Application
{
    private Mutex? _mutex;
    private bool _ownsMutex;
    private readonly CancellationTokenSource _stop = new();
    private readonly HttpClient _http = new() { BaseAddress = new Uri("http://127.0.0.1:47800/"), Timeout = TimeSpan.FromMilliseconds(500) };
    private MouseHook? _hook;
    private HapticDispatcher? _dispatcher;
    private AppConfig? _config;
    private Task? _worker;
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _toggle;
    private StatusWindow? _window;
    private DispatcherTimer? _timer;
    private bool _exiting;
    private ConfigWatcher? _watcher;
    private ForegroundMonitor? _foreground;
    private TrayIcons? _icons;
    private string _trayState = "";
    private AgentHttpServer? _agentServer;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _mutex = new Mutex(true, @"Local\JwHapticMapper", out _ownsMutex);
        if (!_ownsMutex) { Shutdown(); return; }
        DispatcherUnhandledException += (_, args) => { AppLog.Write("UI exception", args.Exception); args.Handled = true; _ = ExitAsync(); };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => AppLog.Write("Unhandled exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => { AppLog.Write("Unobserved task exception", args.Exception); args.SetObserved(); };
        try
        {
            Wpf.Ui.Appearance.ApplicationThemeManager.Apply(Wpf.Ui.Appearance.ApplicationTheme.Dark, Wpf.Ui.Controls.WindowBackdropType.Mica);
            Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply((System.Windows.Media.Color)FindResource("AccentColor"), Wpf.Ui.Appearance.ApplicationTheme.Dark, false, false);
            _config = AppConfig.Load();
            var channel = Channel.CreateBounded<MouseEvent>(new BoundedChannelOptions(32)
            { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest, AllowSynchronousContinuations = false }, _ => _dispatcher?.Dropped(_));
            _foreground = new ForegroundMonitor();
            var mouseActivity = new MouseActivityTracker();
            _dispatcher = new HapticDispatcher(_http, _config, channel.Reader, () => _foreground.Current, ForegroundMonitor.CreateGestures(), mouseActivity: mouseActivity);
            _hook = new MouseHook(channel.Writer, mouseActivity);
            await _hook.StartAsync();
            _worker = Task.Run(() => _dispatcher.RunAsync(_stop.Token));
            var diagnosticDisplay = new DiagnosticsBuffer();
            var agentPipeline = new AgentPipeline(_dispatcher);
            _agentServer = new AgentHttpServer(payload => { var input = agentPipeline.Process(payload); _agentServer?.Classified(input);
                try { diagnosticDisplay.Observe(payload, input); } catch (Exception ex) { AppLog.Write("Diagnostics display observation failed", ex); } return Task.CompletedTask; }, () => agentPipeline.CodexToolObserved);
            _agentServer.Start();
            _window = new StatusWindow(_dispatcher, SetEnabled, CheckConnectionAsync, _agentServer, async request =>
            {
                using var body = new StringContent(AgentTestSamples.Json(request), System.Text.Encoding.UTF8, "application/json");
                using var response = await _http.PostAsync(AgentHttpServer.Address + "agent/" + request.Source, body, _stop.Token); response.EnsureSuccessStatusCode();
            }, diagnosticDisplay);
            _watcher = new ConfigWatcher(config => Dispatcher.InvokeAsync(() =>
            {
                if (_exiting) return;
                if (JsonSerializer.Serialize(_dispatcher.ConfigSnapshot(), AppConfig.Options) == JsonSerializer.Serialize(config, AppConfig.Options) && _dispatcher.Enabled == config.Enabled) return;
                _config = config; _dispatcher.Apply(config); _window.Reload(); if (_toggle != null) _toggle.Checked = config.Enabled;
            }));
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("상태 창 열기", null, (_, _) => OpenWindow());
            _toggle = new Forms.ToolStripMenuItem("햅틱 켜기·끄기") { Checked = _dispatcher.Enabled };
            _toggle.Click += (_, _) => SetEnabled(!_dispatcher.Enabled);
            menu.Items.Add(_toggle);
            menu.Items.Add("종료", null, async (_, _) => await ExitAsync());
            _icons = new TrayIcons();
            _tray = new Forms.NotifyIcon { Icon = _icons.Disconnected, Text = "highgardenHaptic", ContextMenuStrip = menu, Visible = true };
            _tray.DoubleClick += (_, _) => OpenWindow();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _timer.Tick += (_, _) =>
            {
                _window.Refresh();
                var state = !_dispatcher.Enabled ? "꺼짐" : _dispatcher.Snapshot().Connection == "connected" ? "연결됨" : "끊김";
                bool pending = _dispatcher.Snapshot().PendingReminders > 0;
                string trayState = state + (pending ? "/pending" : "");
                if (_trayState != trayState) { _trayState = trayState; _tray.Icon = state == "꺼짐" ? _icons.Disabled : state == "연결됨" ? pending ? _icons.ConnectedPending : _icons.Connected : pending ? _icons.DisconnectedPending : _icons.Disconnected; _tray.Text = "highgardenHaptic · " + state + (pending ? " · 대기 알림" : ""); }
                int errors = _hook.TakeCallbackErrors();
                if (errors > 0) AppLog.Write($"Mouse callback exceptions: {errors}");
            };
            _timer.Start();
            OpenWindow();
            AppLog.Write("Application started; mouse hook installed");
        }
        catch (Exception ex) { AppLog.Write("Startup failed", ex); MessageBox.Show(ex.Message, "highgardenHaptic 시작 실패"); await ExitAsync(); }
    }
    private void OpenWindow() { _window?.Show(); if (_window != null) { _window.WindowState = WindowState.Normal; _window.Activate(); } }
    private async Task<bool> CheckConnectionAsync()
    {
        try { using var response = await _http.GetAsync("health", _stop.Token); response.EnsureSuccessStatusCode(); using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(_stop.Token)); return json.RootElement.GetProperty("ok").GetBoolean(); }
        catch (Exception ex) { AppLog.Write("Manual connection check failed", ex); return false; }
    }
    private void SetEnabled(bool enabled)
    {
        if (_dispatcher == null || _config == null) return;
        _dispatcher.SetEnabled(enabled);
        _config = _dispatcher.ConfigSnapshot();
        _config.Enabled = enabled;
        _dispatcher.Apply(_config);
        if (_toggle != null) _toggle.Checked = enabled;
        try { _config.Save(); } catch (Exception ex) { AppLog.Write("Config save failed", ex); }
        _window?.Refresh();
    }
    private async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        _timer?.Stop();
        _watcher?.Dispose();
        _hook?.Dispose();
        if (_agentServer != null) { await _agentServer.DisposeAsync(); _agentServer = null; }
        _stop.Cancel();
        if (_worker != null) await _worker;
        _foreground?.Dispose();
        _foreground = null;
        Shutdown();
    }
    protected override void OnExit(ExitEventArgs e)
    {
        _timer?.Stop();
        _watcher?.Dispose();
        _foreground?.Dispose();
        _hook?.Dispose();
        _agentServer?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _stop.Cancel();
        _tray?.Dispose();
        _icons?.Dispose();
        _tray?.ContextMenuStrip?.Dispose();
        _http.Dispose();
        _stop.Dispose();
        if (_ownsMutex) { AppLog.Write("Application stopped; mouse hook released"); _mutex?.ReleaseMutex(); }
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
