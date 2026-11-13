using System.Diagnostics;
using System.Net;
using System.Text;
using JwHapticMapper.Agents;
using Xunit;
namespace AgentHooks.Tests;

public class TransportTests
{
    [Fact] public async Task AcknowledgesBeforeConsumptionAndEnforcesSize()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int processed = 0; int port = TestPorts.Free();
        await using var server = new AgentHttpServer(async p => { Interlocked.Increment(ref processed); entered.TrySetResult(); await release.Task; if (p.Json == "{") throw new System.Text.Json.JsonException("test parse failure"); }, port: port);
        server.Start(); Assert.StartsWith("수신 중", server.State);
        using var http = new HttpClient { BaseAddress = new(server.ListenAddress), Timeout = TimeSpan.FromSeconds(2) };
        try
        {
            using var first = await http.PostAsync("agent/claude", new StringContent("{")); Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            using var second = await http.PostAsync("agent/codex", new StringContent(ClassifierTests.Payload("Stop"))); Assert.Equal(HttpStatusCode.Accepted, second.StatusCode); Assert.Equal(1, processed);
            using var health = await http.GetAsync("health"); Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            using var large = await http.PostAsync("agent/codex", new ByteArrayContent(new byte[AgentHttpServer.MaxBodyBytes + 1])); Assert.Equal((HttpStatusCode)413, large.StatusCode);
            using var chunked = await http.PostAsync("agent/codex", new ChunkedContent()); Assert.Equal((HttpStatusCode)413, chunked.StatusCode);
            using var wrong = await http.PostAsync("agent/other", new StringContent("{}")); Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
        }
        finally { release.TrySetResult(); }
        await Task.Delay(50); Assert.Equal(2, processed);
    }
    [Theory] [InlineData("claude", "powershell")] [InlineData("codex", "powershell")] [InlineData("codex", "cmd")]
    public async Task WindowsForwarderPreservesBytesAndIsSilent(string source, string shell)
    {
        using var temp = new TemporaryFolder(); int port = TestPorts.Free(); var installer = new HookInstaller(temp.Path, Path.Combine(temp.Path, "forward path"), port); installer.Apply(installer.Plan(source, true));
        var received = new TaskCompletionSource<AgentPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var server = new AgentHttpServer(p => { received.TrySetResult(p); return Task.CompletedTask; }, port: port))
        {
            server.Start(); Assert.StartsWith("수신 중", server.State);
            string json = ClassifierTests.Payload("Stop", "한글 질문？ \" quotes ' & $ ` \nlast");
            var result = await RunHook(installer.Command(source), shell, json);
            Assert.Equal(0, result.Exit); Assert.Equal("", result.Out); Assert.Equal("", result.Error);
            var payload = await received.Task.WaitAsync(TimeSpan.FromSeconds(3)); Assert.Equal(json, payload.Json); Assert.Equal(source, payload.Source);
        }
        var offline = await RunHook(installer.Command(source), shell, "{}"); Assert.Equal(0, offline.Exit); Assert.Equal("", offline.Out); Assert.Equal("", offline.Error);
    }
    public static async Task<(int Exit, string Out, string Error)> RunHook(string command, string shell, string stdin)
    {
        var start = new ProcessStartInfo(shell == "cmd" ? "cmd.exe" : "powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (shell == "cmd") start.Arguments = "/d /s /c \"" + command + "\"";
        else { start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive"); start.ArgumentList.Add("-EncodedCommand"); start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(command))); }
        using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(stdin)); process.StandardInput.Close();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8)); }
        catch { process.Kill(true); throw; }
        return (process.ExitCode, await output, await error);
    }
    private sealed class ChunkedContent : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(new byte[AgentHttpServer.MaxBodyBytes + 1]).AsTask();
    }
}

internal static class TestPorts
{
    public static int Free()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port;
    }
}
