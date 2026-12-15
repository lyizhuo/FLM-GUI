using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using FlmConsole.Core.Http;
using FlmConsole.Core.Server;

namespace FlmConsole.Tests.Server;

/// <summary>
/// Lifecycle tests for <see cref="FlmServerHost"/> with a fake process/client:
/// readiness semantics, cancellation, port validation, cleanup and shutdown.
/// </summary>
public class FlmServerHostTests
{
    private static FlmServerHost CreateHost(FakeFlmCli cli, FakeFlmServerClient client) =>
        new(cli, client, NullLogger<FlmServerHost>.Instance);

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static Task<HealthStatus?> ReadyHealth(CancellationToken _) =>
        Task.FromResult<HealthStatus?>(new HealthStatus(true, "1.0.14", 200));

    // ------------------------------------------------------------ readiness

    [Fact]
    public async Task StartAsync_BannerReady_RunsAndReturnsTrue()
    {
        var process = new FakeFlmProcess();
        var cli = new FakeFlmCli { StartFactory = _ => process };
        var client = new FakeFlmServerClient(); // health never answers
        var host = CreateHost(cli, client);
        var settings = new ServeSettings { Port = GetFreePort() };

        var startTask = host.StartAsync(settings);
        await TestWait.UntilAsync(() => cli.StartCount == 1);
        await Task.Delay(50);
        process.EmitOutput("[FLM] WebServer started on port 52625");

        Assert.True(await startTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ServerState.Running, host.State);
        Assert.Equal(["serve", "-p", settings.Port.ToString()], cli.Arguments[0]);
        Assert.Equal(settings.Port, client.LastConfigured!.Port);
        Assert.Equal("127.0.0.1", client.LastConfigured.Host);

        await host.DisposeAsync();
        Assert.True(process.Disposed);
        Assert.Equal(ServerState.Stopped, host.State);
    }

    [Fact]
    public async Task StartAsync_HealthReady_RunsWithoutBanner()
    {
        var process = new FakeFlmProcess();
        var cli = new FakeFlmCli { StartFactory = _ => process };
        var client = new FakeFlmServerClient { HealthHandler = ReadyHealth };
        var host = CreateHost(cli, client);

        Assert.True(await host.StartAsync(new ServeSettings { Port = GetFreePort() })
            .WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ServerState.Running, host.State);
        Assert.True(client.HealthCalls >= 1);
        Assert.False(process.Disposed);

        await host.DisposeAsync();
        Assert.True(process.Disposed);
    }

    [Theory]
    [InlineData(503)]
    [InlineData(404)]
    public async Task StartAsync_NonReadyHealth_IsNotTreatedAsReady(int statusCode)
    {
        var process = new FakeFlmProcess();
        var cli = new FakeFlmCli { StartFactory = _ => process };
        var healthCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new FakeFlmServerClient
        {
            HealthHandler = _ =>
            {
                healthCalled.TrySetResult();
                return Task.FromResult<HealthStatus?>(new HealthStatus(false, null, statusCode));
            },
        };
        var host = CreateHost(cli, client);

        var startTask = host.StartAsync(new ServeSettings { Port = GetFreePort() });
        await healthCalled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(startTask.IsCompleted); // 404/503 不是就绪

        process.Exit(1);

        Assert.False(await startTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.NotEqual(ServerState.Running, host.State);
        Assert.Equal(ServerState.Failed, host.State);
        Assert.True(process.Disposed);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task StartAsync_ProcessExitsBeforeHandlersAttach_ReturnsFalseAndCleansUp()
    {
        var process = new FakeFlmProcess();
        var cli = new FakeFlmCli
        {
            StartFactory = _ =>
            {
                process.Exit(1);
                return process;
            },
        };
        var client = new FakeFlmServerClient();
        var host = CreateHost(cli, client);

        Assert.False(await host.StartAsync(new ServeSettings { Port = GetFreePort() })
            .WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ServerState.Failed, host.State);
        Assert.True(process.Disposed);
        Assert.Equal(0, client.HealthCalls);
        await host.DisposeAsync();
    }

    // ------------------------------------------------------------ cancellation / stop

    [Fact]
    public async Task StartAsync_CallerCancellation_CleansUpAndThrowsOce()
    {
        var process = new FakeFlmProcess();
        var cli = new FakeFlmCli { StartFactory = _ => process };
        var client = new FakeFlmServerClient();
        var host = CreateHost(cli, client);
        using var cts = new CancellationTokenSource();

        var startTask = host.StartAsync(new ServeSettings { Port = GetFreePort() }, cts.Token);
        await TestWait.UntilAsync(() => cli.StartCount == 1);
        await Task.Delay(50);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            startTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ServerState.Failed, host.State);
        Assert.True(process.Disposed);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task StartAsync_AlreadyCancelledToken_ThrowsOceWithoutStartingProcess()
    {
        var cli = new FakeFlmCli();
        var host = CreateHost(cli, new FakeFlmServerClient());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            host.StartAsync(new ServeSettings { Port = GetFreePort() }, cts.Token));
        Assert.Equal(0, cli.StartCount);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task StartAsync_StopInterruptsReadinessWait_ReturnsFalseAndCleansUp()
    {
        var process = new FakeFlmProcess();
        var cli = new FakeFlmCli { StartFactory = _ => process };
        var client = new FakeFlmServerClient(); // health blocks until cancelled
        var host = CreateHost(cli, client);

        var startTask = host.StartAsync(new ServeSettings { Port = GetFreePort() });
        await TestWait.UntilAsync(() => cli.StartCount == 1);
        await Task.Delay(80);

        var sw = Stopwatch.StartNew();
        await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        sw.Stop();

        Assert.False(await startTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ServerState.Stopped, host.State);
        Assert.True(process.Disposed);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), $"StopAsync 花了 {sw.Elapsed}");
        await host.DisposeAsync();
    }

    // ------------------------------------------------------------ port / host validation

    [Fact]
    public async Task StartAsync_PortInUse_FailsWithoutStartingProcess()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var cli = new FakeFlmCli();
            var client = new FakeFlmServerClient();
            var host = CreateHost(cli, client);
            var logs = new List<string>();
            host.LogReceived += (_, line) => logs.Add(line.Text);

            Assert.False(await host.StartAsync(new ServeSettings { Port = port })
                .WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(0, cli.StartCount);
            Assert.Equal(ServerState.Failed, host.State);
            Assert.Contains(logs, l => l.Contains("已被占用"));
            Assert.Equal(0, client.HealthCalls);
            await host.DisposeAsync();
        }
        finally
        {
            listener.Stop();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public async Task StartAsync_InvalidPort_FailsCleanlyWithoutStartingProcess(int port)
    {
        var cli = new FakeFlmCli();
        var host = CreateHost(cli, new FakeFlmServerClient());
        var logs = new List<string>();
        host.LogReceived += (_, line) => logs.Add(line.Text);

        Assert.False(await host.StartAsync(new ServeSettings { Port = port })
            .WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, cli.StartCount);
        Assert.Equal(ServerState.Failed, host.State);
        Assert.Contains(logs, l => l.Contains("无效"));
        await host.DisposeAsync();
    }

    [Theory]
    [InlineData("*", "127.0.0.1")]
    [InlineData("0.0.0.0", "127.0.0.1")]
    [InlineData("::", "::1")]
    public async Task StartAsync_WildcardBindHost_KeepsCliHostButProbesLoopback(string bindHost, string expectedClientHost)
    {
        var process = new FakeFlmProcess();
        var cli = new FakeFlmCli { StartFactory = _ => process };
        var client = new FakeFlmServerClient { HealthHandler = ReadyHealth };
        var host = CreateHost(cli, client);
        var port = GetFreePort();

        Assert.True(await host.StartAsync(new ServeSettings { Host = bindHost, Port = port })
            .WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(expectedClientHost, client.LastConfigured!.Host);
        Assert.Equal(["serve", "-p", port.ToString(), "--host", bindHost], cli.Arguments[0]);
        await host.DisposeAsync();
    }

    // ------------------------------------------------------------ replace / failure cleanup

    [Fact]
    public async Task StartAsync_ReplacingRunningServer_DisposesOldProcess()
    {
        var p1 = new FakeFlmProcess();
        var p2 = new FakeFlmProcess();
        var queue = new Queue<FakeFlmProcess>([p1, p2]);
        var cli = new FakeFlmCli { StartFactory = _ => queue.Dequeue() };
        var client = new FakeFlmServerClient { HealthHandler = ReadyHealth };
        var host = CreateHost(cli, client);

        Assert.True(await host.StartAsync(new ServeSettings { Port = GetFreePort() })
            .WaitAsync(TimeSpan.FromSeconds(5)));
        var port2 = GetFreePort();
        Assert.True(await host.StartAsync(new ServeSettings { Port = port2 })
            .WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.True(p1.Disposed);
        Assert.False(p2.Disposed);
        Assert.Equal(2, cli.StartCount);
        Assert.Equal(ServerState.Running, host.State);
        Assert.Equal(port2, client.LastConfigured!.Port);

        await host.DisposeAsync();
        Assert.True(p2.Disposed);
    }

    [Fact]
    public async Task StartAsync_AfterFailedStart_DisposesOldProcessAndStartsCleanlyNextTime()
    {
        var p1 = new FakeFlmProcess();
        var p2 = new FakeFlmProcess();
        var queue = new Queue<FakeFlmProcess>([p1, p2]);
        var cli = new FakeFlmCli { StartFactory = _ => queue.Dequeue() };
        var calls = 0;
        var client = new FakeFlmServerClient
        {
            HealthHandler = _ => Task.FromResult<HealthStatus?>(
                Interlocked.Increment(ref calls) == 1
                    ? new HealthStatus(false, null, 503)
                    : new HealthStatus(true, "1.0.14", 200)),
        };
        var host = CreateHost(cli, client);

        var first = host.StartAsync(new ServeSettings { Port = GetFreePort() });
        await TestWait.UntilAsync(() => Volatile.Read(ref calls) >= 1);
        p1.Exit(1);

        Assert.False(await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(p1.Disposed);
        Assert.Equal(ServerState.Failed, host.State);

        Assert.True(await host.StartAsync(new ServeSettings { Port = GetFreePort() })
            .WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, cli.StartCount);
        Assert.False(p2.Disposed);
        Assert.Equal(ServerState.Running, host.State);

        await host.DisposeAsync();
        Assert.True(p2.Disposed);
    }

    [Fact]
    public async Task StartAsync_FailureStopsRunningServerInsteadOfLeakingIt()
    {
        var p1 = new FakeFlmProcess();
        var cli = new FakeFlmCli { StartFactory = _ => p1 };
        var client = new FakeFlmServerClient { HealthHandler = ReadyHealth };
        var host = CreateHost(cli, client);
        Assert.True(await host.StartAsync(new ServeSettings { Port = GetFreePort() })
            .WaitAsync(TimeSpan.FromSeconds(5)));

        var logs = new List<string>();
        host.LogReceived += (_, line) => logs.Add(line.Text);

        // Invalid port on the second start must still clean up the old process.
        Assert.False(await host.StartAsync(new ServeSettings { Port = 0 })
            .WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.True(p1.Disposed);
        Assert.Equal(1, cli.StartCount);
        Assert.Contains(logs, l => l.Contains("无效"));
        await host.DisposeAsync();
    }

    // ------------------------------------------------------------ dispose

    [Fact]
    public async Task DisposeAsync_IsIdempotent_AndStopAfterDisposeIsSafe()
    {
        var process = new FakeFlmProcess();
        var cli = new FakeFlmCli { StartFactory = _ => process };
        var client = new FakeFlmServerClient { HealthHandler = ReadyHealth };
        var host = CreateHost(cli, client);
        Assert.True(await host.StartAsync(new ServeSettings { Port = GetFreePort() })
            .WaitAsync(TimeSpan.FromSeconds(5)));

        await host.DisposeAsync();
        await host.DisposeAsync(); // DI 容器释放单例时还会再调一次
        await host.StopAsync();    // 释放后 Stop 直接返回

        Assert.True(process.Disposed);
        Assert.Equal(ServerState.Stopped, host.State);
        Assert.False(await host.StartAsync(new ServeSettings { Port = GetFreePort() }));
    }

    [Fact]
    public async Task StopAsync_WithoutStart_IsSafe()
    {
        var host = CreateHost(new FakeFlmCli(), new FakeFlmServerClient());

        await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ServerState.Stopped, host.State);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task DisposeAsync_WhileStartIsWaiting_ClearsProcessWithoutThrowing()
    {
        var process = new FakeFlmProcess();
        var cli = new FakeFlmCli { StartFactory = _ => process };
        var client = new FakeFlmServerClient(); // health blocks until cancelled
        var host = CreateHost(cli, client);

        var startTask = host.StartAsync(new ServeSettings { Port = GetFreePort() });
        await TestWait.UntilAsync(() => cli.StartCount == 1);
        await Task.Delay(80);

        await host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        await host.DisposeAsync(); // DI 容器再次释放：直接返回

        Assert.False(await startTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(process.Disposed);
        Assert.Equal(ServerState.Stopped, host.State);
    }
}
