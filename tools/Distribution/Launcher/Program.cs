using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using JwHapticMapper.Config;

namespace JwHapticDistribution;

internal static class Program
{
    [STAThread] private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--verify-bundle")
        {
            try { BundleSetup.Verify(args[1]); File.WriteAllText(Path.Combine(args[1], "bundle-verified.txt"), "PASS: framework-dependent x64 app, online runtime bootstrap, plugin package and valid v2 preset\r\n"); return 0; }
            catch (Exception ex) { File.WriteAllText(Path.Combine(args[1], "bundle-verify-error.txt"), ex.ToString()); return 1; }
        }
        using var mutex = new Mutex(true, @"Local\JwHapticBundleSetup", out bool owns);
        if (!owns) return 0;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        string root = args.Length == 2 && args[0] == "--bundle-root" ? Path.GetFullPath(args[1]) : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        Application.Run(new StartForm(root)); return 0;
    }
}

internal sealed class StartForm : Form
{
    private readonly Label _status = new() { Dock = DockStyle.Fill, Text = "준비 중…", AutoSize = false, Padding = new Padding(24), Font = new Font("Segoe UI", 11) };
    private readonly Button _retry = new() { Text = "다시 시도", AutoSize = true, Enabled = false, Padding = new Padding(10, 6, 10, 6) };
    private readonly Button _options = new() { Text = "Logi Options+ 다운로드", AutoSize = true, Padding = new Padding(10, 6, 10, 6) };
    private readonly CancellationTokenSource _stop = new();
    private readonly HttpClient _http = new() { BaseAddress = new("http://127.0.0.1:47800/"), Timeout = TimeSpan.FromMilliseconds(800) };
    private readonly string _root;
    private bool _busy;
    public StartForm(string root)
    {
        _root = root;
        Text = "highgardenHaptic 시작"; ClientSize = new Size(610, 280); MinimumSize = Size; StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10); BackColor = Color.FromArgb(24, 24, 27); ForeColor = Color.FromArgb(242, 242, 244);
        var title = new Label { Text = "highgardenHaptic", Dock = DockStyle.Top, Height = 60, Padding = new Padding(24, 16, 0, 0), Font = new Font("Segoe UI", 19, FontStyle.Bold) };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 64, Padding = new Padding(20, 8, 0, 8) };
        buttons.Controls.Add(_retry); buttons.Controls.Add(_options);
        Controls.Add(_status); Controls.Add(buttons); Controls.Add(title);
        _retry.Click += async (_, _) => await RunAsync();
        _options.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("https://www.logitech.com/software/logi-options-plus.html") { UseShellExecute = true }); } catch (Exception ex) { Fail(ex); } };
        Shown += async (_, _) => await RunAsync();
        FormClosing += (_, _) => _stop.Cancel();
    }
    private async Task RunAsync()
    {
        if (_busy) return; _busy = true; _retry.Enabled = false;
        try
        {
            _status.Text = "파일과 프리셋을 확인하고 있습니다…";
            BundleSetup.Verify(_root);
            bool created = BundleSetup.PreparePreset(Path.Combine(_root, "Preset/config.json"), AppConfig.Folder);
            AppLog.Write(created ? "Bundle launcher installed Step 5 preset" : "Bundle launcher preserved existing user config");
            _status.Text = "Logi 햅틱 플러그인을 확인하고 있습니다…";
            if (!await BundleSetup.Healthy(_http, _stop.Token))
            {
                // Use Logi's registered package installer. Do not copy a developer .link or bundled proprietary SDK tools.
                using var association = Registry.ClassesRoot.OpenSubKey(@".lplug4");
                if (association?.GetValue(null) is not string className || string.IsNullOrWhiteSpace(className))
                    throw new InvalidOperationException("Logi Options+ / Plugin Service 6.4 이상이 필요합니다.\n아래 다운로드 버튼으로 설치한 뒤 다시 시도해 주세요.\nMX Master 4를 연결하고 Logi Options+를 실행해 주세요.");
                using var open = Registry.ClassesRoot.OpenSubKey(className + @"\shell\open\command");
                if (open?.GetValue(null) is not string command || string.IsNullOrWhiteSpace(command))
                    throw new InvalidOperationException("Logi 플러그인 설치 연결이 없습니다. Logi Options+를 설치/복구해 주세요.");
                _status.Text = "Logi 플러그인 설치창을 열었습니다. 설치를 완료해 주세요.\n설치가 끝나면 자동으로 Mapper를 실행합니다.\n응답이 없으면 Logi Options+를 실행하고 다시 시도해 주세요.";
                Process.Start(new ProcessStartInfo(Path.Combine(_root, "Plugin/JwHaptic_1_0.lplug4")) { UseShellExecute = true, WorkingDirectory = _root })?.Dispose();
                bool ready = false;
                for (int i = 0; i < 90; i++)
                {
                    await Task.Delay(1000, _stop.Token);
                    if (await BundleSetup.Healthy(_http, _stop.Token)) { ready = true; break; }
                }
                if (!ready) throw new InvalidOperationException("플러그인 설치/실행을 확인하지 못했습니다.\nLogi Options+와 MX Master 4 연결을 확인하고 다시 시도해 주세요.\n필요하면 Plugin 폴더의 .lplug4 파일을 직접 설치할 수 있습니다.");
            }
            _status.Text = "Mapper를 실행합니다…";
            Process.Start(new ProcessStartInfo(Path.Combine(_root, "App/JwHapticMapper.exe")) { UseShellExecute = true, WorkingDirectory = Path.Combine(_root, "App") })?.Dispose();
            Close();
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) { Fail(ex); }
        finally { _busy = false; if (!IsDisposed) _retry.Enabled = true; }
    }
    private void Fail(Exception ex) { AppLog.Write("Bundle startup failed", ex); _status.Text = ex.Message; }
    protected override void Dispose(bool disposing) { if (disposing) { _stop.Cancel(); _http.Dispose(); } base.Dispose(disposing); }
}
