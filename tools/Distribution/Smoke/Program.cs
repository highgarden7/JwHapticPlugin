using System.Net;
using System.Text;
using System.Text.Json;
using JwHapticDistribution;
using JwHapticMapper.Config;

static void Check(bool condition, string label) { if (!condition) throw new Exception(label); Console.WriteLine("PASS " + label); }
string folder = Path.Combine(Path.GetTempPath(), "JwHaptic-bundle-test-" + Guid.NewGuid());
Directory.CreateDirectory(folder);
try
{
    string source = Path.Combine(folder, "preset.json"), target = Path.Combine(folder, "user");
    File.WriteAllText(source, JsonSerializer.Serialize(AppConfig.Defaults(), AppConfig.Options));
    Check(BundleSetup.PreparePreset(source, target), "first run installs preset");
    Check(AppConfig.Read(target).Version == 3, "installed preset validates as v3");
    File.WriteAllText(Path.Combine(target, "config.json"), "existing user configuration");
    Check(!BundleSetup.PreparePreset(source, target) && File.ReadAllText(Path.Combine(target, "config.json")) == "existing user configuration", "existing configuration never overwritten");
    string concurrent = Path.Combine(folder, "concurrent");
    var writes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => BundleSetup.PreparePreset(source, concurrent))));
    Check(writes.Count(w => w) == 1 && AppConfig.Read(concurrent).Version == 3, "atomic first-run copy survives concurrent calls");
    File.WriteAllText(source, "{");
    try { BundleSetup.PreparePreset(source, Path.Combine(folder, "invalid")); throw new Exception("invalid preset accepted"); } catch (JsonException) { Check(!Directory.Exists(Path.Combine(folder, "invalid")), "invalid preset rejected before writing"); }
    using var http = new HttpClient(new FakeHandler()) { BaseAddress = new("http://localhost/") };
    Check(await BundleSetup.Healthy(http, CancellationToken.None), "health and waveform capability check");
    using var failed = new HttpClient(new FakeHandler { Fail = true }) { BaseAddress = new("http://localhost/") };
    Check(!await BundleSetup.Healthy(failed, CancellationToken.None), "offline plugin handled without throwing");
    using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
    try { await BundleSetup.Healthy(http, cancelled.Token); throw new Exception("cancel ignored"); } catch (OperationCanceledException) { Check(true, "startup check cancellation"); }
}
finally { Directory.Delete(folder, true); }
sealed class FakeHandler : HttpMessageHandler
{
    public bool Fail;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Fail) throw new HttpRequestException("simulated offline");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.AbsolutePath == "/health" ? "{\"ok\":true}" : "[\"subtle_collision\"]", Encoding.UTF8, "application/json") });
    }
}
