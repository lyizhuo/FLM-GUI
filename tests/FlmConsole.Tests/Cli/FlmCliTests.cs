using System.Diagnostics;
using System.Text;
using FlmConsole.Core.Cli;

namespace FlmConsole.Tests.Cli;

/// <summary>
/// Exercises <see cref="FlmCli"/> and the real <c>Process</c>-backed
/// <see cref="FlmProcess"/> using cmd.exe (flm.exe is not needed).
/// </summary>
public class FlmCliTests
{
    private static string CmdExe => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    private static FlmCli CreateCmdCli() => new(new FixedFlmLocator(CmdExe), NullLogger<FlmCli>.Instance);

    // ------------------------------------------------------------ RunAsync

    [Fact]
    public async Task RunAsync_CapturesOutputAndExitCode()
    {
        var result = await CreateCmdCli().RunAsync(["/c", "echo hello & exit 3"], TimeSpan.FromSeconds(10));

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("hello", result.StandardOutput);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task RunAsync_Timeout_ThrowsTimeoutExceptionAndKillsProcess()
    {
        var sw = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<TimeoutException>(() =>
            CreateCmdCli().RunAsync(["/c", "ping -n 30 127.0.0.1 >nul"], TimeSpan.FromMilliseconds(400)));
        sw.Stop();

        Assert.Contains("超过", ex.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(6), $"超时后进程没有被及时终止：{sw.Elapsed}");
    }

    [Fact]
    public async Task RunAsync_CallerCancellation_ThrowsOperationCanceledAndKillsProcess()
    {
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromMilliseconds(400));
        var sw = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateCmdCli().RunAsync(["/c", "ping -n 30 127.0.0.1 >nul"], TimeSpan.FromSeconds(30), cts.Token));
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(6), $"取消后进程没有被及时终止：{sw.Elapsed}");
    }

    [Fact]
    public async Task RunAsync_PreCancelledToken_DoesNotStartOrThrowTimeout()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateCmdCli().RunAsync(["/c", "ping -n 30 127.0.0.1 >nul"], TimeSpan.FromSeconds(30), cts.Token));
    }

    [Fact]
    public async Task RunAsync_MissingExecutable_ThrowsInvalidOperation()
    {
        var cli = new FlmCli(
            new FixedFlmLocator(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.exe")),
            NullLogger<FlmCli>.Instance);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cli.RunAsync(["version"], TimeSpan.FromSeconds(5)));

        Assert.Contains("无法启动", ex.Message);
    }

    [Fact]
    public async Task RunAsync_NoLocator_ThrowsInvalidOperation()
    {
        var cli = new FlmCli(new FixedFlmLocator(null), NullLogger<FlmCli>.Instance);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cli.RunAsync(["version"], TimeSpan.FromSeconds(5)));

        Assert.Contains("找不到 flm.exe", ex.Message);
    }

    // ------------------------------------------------------------ FlmProcess

    [Fact]
    public async Task Process_OutputCallbacksCompleteBeforeExited()
    {
        var process = new FlmProcess(
            CreateProcessStartInfo("ping -n 2 127.0.0.1 >nul & echo first & echo second & echo third"),
            NullLogger.Instance);

        var events = new List<string>();
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        process.Output += (_, line) =>
        {
            lock (events)
            {
                events.Add($"out:{line.Text}");
            }
        };
        process.Exited += (_, code) =>
        {
            lock (events)
            {
                events.Add($"exit:{code}");
            }

            exited.TrySetResult(code);
        };

        var code = await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await process.DisposeAsync();

        Assert.Equal(0, code);
        List<string> snapshot;
        lock (events)
        {
            snapshot = [.. events];
        }

        var exitIndex = snapshot.IndexOf("exit:0");
        Assert.True(exitIndex >= 0, string.Join('|', snapshot));
        foreach (var expected in new[] { "out:first", "out:second", "out:third" })
        {
            var outputIndex = snapshot.IndexOf(expected);
            Assert.True(outputIndex >= 0, $"缺少 {expected}: {string.Join('|', snapshot)}");
            Assert.True(outputIndex < exitIndex, $"{expected} 应早于 Exited：{string.Join('|', snapshot)}");
        }
    }

    [Fact]
    public async Task Process_DisposeAsync_ClosesStdinSoEofReaderExitsPromptly()
    {
        // `findstr` reads stdin and exits on EOF. Closing stdin must let it stop
        // quickly instead of sitting through the 5s grace + 5s kill timeout.
        var process = new FlmProcess(CreateProcessStartInfo("findstr /n ."), NullLogger.Instance);
        await Task.Delay(300);
        Assert.False(process.HasExited);

        var sw = Stopwatch.StartNew();
        await process.DisposeAsync();
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), $"DisposeAsync 花了 {sw.Elapsed}");
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task Process_StopAsync_KillsProcessThatIgnoresStdinAfterGrace()
    {
        var process = new FlmProcess(CreateProcessStartInfo("ping -n 30 127.0.0.1 >nul"), NullLogger.Instance);

        var sw = Stopwatch.StartNew();
        await process.StopAsync(TimeSpan.FromMilliseconds(300));
        sw.Stop();

        Assert.True(process.HasExited);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"StopAsync 花了 {sw.Elapsed}");
        await process.DisposeAsync();
    }

    [Fact]
    public async Task Process_DisposeAsync_AfterStop_IsIdempotentAndDoesNotThrow()
    {
        var process = new FlmProcess(CreateProcessStartInfo("ping -n 30 127.0.0.1 >nul"), NullLogger.Instance);

        await process.StopAsync(TimeSpan.FromMilliseconds(200));
        await process.DisposeAsync();
        await process.DisposeAsync();
    }

    [Fact]
    public async Task Process_StopAsync_OnExitedProcess_ReturnsImmediately()
    {
        var process = new FlmProcess(CreateProcessStartInfo("exit 0"), NullLogger.Instance);
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var sw = Stopwatch.StartNew();
        await process.StopAsync();
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
        await process.DisposeAsync();
    }

    [Fact]
    public void Start_MissingExecutable_ThrowsFriendlyInvalidOperation()
    {
        var cli = new FlmCli(
            new FixedFlmLocator(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.exe")),
            NullLogger<FlmCli>.Instance);

        var ex = Assert.Throws<InvalidOperationException>(() => cli.Start(["serve"]));

        Assert.Contains("无法启动", ex.Message);
    }

    private static ProcessStartInfo CreateProcessStartInfo(string command)
    {
        var psi = new ProcessStartInfo
        {
            FileName = CmdExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add(command);
        return psi;
    }
}
