using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;

namespace FlmConsole.Tests.Catalog;

public class ModelDownloadServiceTests
{
    private sealed record Harness(
        ModelDownloadService Service,
        FakeFlmCli Cli,
        List<DownloadProgress> Events);

    private static Harness Create(Action<FakeFlmCli>? configure = null)
    {
        var cli = new FakeFlmCli
        {
            StartFactory = _ => new FakeFlmProcess(),
        };
        configure?.Invoke(cli);

        var service = new ModelDownloadService(cli, NullLogger<ModelDownloadService>.Instance);
        var events = new List<DownloadProgress>();
        service.ProgressChanged += (_, progress) =>
        {
            lock (events)
            {
                events.Add(progress);
            }
        };

        return new Harness(service, cli, events);
    }

    private static List<DownloadProgress> Snapshot(Harness harness)
    {
        lock (harness.Events)
        {
            return [.. harness.Events];
        }
    }

    [Fact]
    public async Task Download_Completed_PublishesTerminalAndReturnsCompleted()
    {
        var harness = Create();
        var task = harness.Service.DownloadAsync("qwen3:4b");

        await TestWait.UntilAsync(() => harness.Cli.StartCount == 1);
        var process = harness.Cli.Started[0];
        Assert.Equal(["pull", "qwen3:4b"], harness.Cli.Arguments[0]);

        process.EmitOutput("[FLM]  Downloading: 50.0% (10.0MB / 20.0MB)");
        process.EmitOutput("[FLM]  Checking Hash...");
        process.Exit(0);

        var outcome = await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(DownloadOutcome.Completed, outcome);
        var events = Snapshot(harness);
        Assert.Equal(DownloadState.Completed, events[^1].State);
        Assert.Equal("下载完成", events[^1].Message);
        Assert.Equal(100d, events[^1].Percent.GetValueOrDefault());
        Assert.Contains(events, e => e.State == DownloadState.Downloading && e.Percent == 50);
        Assert.Contains(events, e => e.State == DownloadState.Verifying);
        Assert.Empty(harness.Service.Active);

        // 终态之后的迟到输出不能再发布 Downloading。
        var countAfterTerminal = events.Count;
        process.EmitOutput("[FLM]  Downloading: 99.0% (19.0MB / 20.0MB)");
        Assert.Equal(countAfterTerminal, Snapshot(harness).Count);
        Assert.Empty(harness.Service.Active);
    }

    [Fact]
    public async Task Download_Failed_ReturnsFailedAndPublishesFailure()
    {
        var harness = Create();
        var task = harness.Service.DownloadAsync("qwen3:4b");
        await TestWait.UntilAsync(() => harness.Cli.StartCount == 1);
        harness.Cli.Started[0].Exit(2);

        Assert.Equal(DownloadOutcome.Failed, await task.WaitAsync(TimeSpan.FromSeconds(5)));
        var terminal = Snapshot(harness)[^1];
        Assert.Equal(DownloadState.Failed, terminal.State);
        Assert.Contains("2", terminal.Message);
        Assert.Empty(harness.Service.Active);
    }

    [Fact]
    public async Task Download_Cancel_ReturnsCancelledAndStopsProcess()
    {
        var harness = Create();
        var task = harness.Service.DownloadAsync("qwen3:4b");
        await TestWait.UntilAsync(() => harness.Cli.StartCount == 1);
        var process = harness.Cli.Started[0];

        harness.Service.Cancel("qwen3:4b");

        Assert.Equal(DownloadOutcome.Cancelled, await task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(process.StopCalled);
        var terminal = Snapshot(harness)[^1];
        Assert.Equal(DownloadState.Cancelled, terminal.State);
        Assert.Equal("已取消", terminal.Message);
        Assert.Empty(harness.Service.Active);

        // 取消后迟到的输出同样被忽略。
        var count = Snapshot(harness).Count;
        process.EmitOutput("[FLM]  Downloading: 90.0% (18.0MB / 20.0MB)");
        Assert.Equal(count, Snapshot(harness).Count);
    }

    [Fact]
    public async Task Download_CallerTokenCancelled_ReturnsCancelled()
    {
        var harness = Create();
        using var cts = new CancellationTokenSource();
        var task = harness.Service.DownloadAsync("qwen3:4b", cancellationToken: cts.Token);
        await TestWait.UntilAsync(() => harness.Cli.StartCount == 1);

        cts.Cancel();

        Assert.Equal(DownloadOutcome.Cancelled, await task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(DownloadState.Cancelled, Snapshot(harness)[^1].State);
        Assert.Empty(harness.Service.Active);
    }

    [Fact]
    public async Task Download_SameTagConcurrent_OnlyStartsOneAndSecondFails()
    {
        var harness = Create();
        var first = harness.Service.DownloadAsync("qwen3:4b");
        await TestWait.UntilAsync(() => harness.Cli.StartCount == 1);

        var second = await harness.Service.DownloadAsync("qwen3:4b");

        Assert.Equal(DownloadOutcome.Failed, second);
        Assert.Equal(1, harness.Cli.StartCount);

        harness.Cli.Started[0].Exit(0);
        Assert.Equal(DownloadOutcome.Completed, await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(harness.Service.Active);
    }

    [Fact]
    public async Task Download_DifferentTagsConcurrently_BothRunAndComplete()
    {
        var harness = Create();
        var first = harness.Service.DownloadAsync("a:1b");
        var second = harness.Service.DownloadAsync("b:2b");

        await TestWait.UntilAsync(() => harness.Cli.StartCount == 2);
        Assert.Equal(2, harness.Service.Active.Count);

        var arguments = harness.Cli.Arguments;
        var started = harness.Cli.Started;
        var indexA = FindIndex(arguments, "a:1b");
        var indexB = FindIndex(arguments, "b:2b");
        Assert.NotEqual(indexA, indexB);

        started[indexA].EmitOutput("[FLM]  Downloading: 10.0% (1.0MB / 10.0MB)");
        started[indexA].Exit(0);
        started[indexB].EmitOutput("[FLM]  Downloading: 20.0% (2.0MB / 10.0MB)");
        started[indexB].Exit(0);

        Assert.Equal(DownloadOutcome.Completed, await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(DownloadOutcome.Completed, await second.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(harness.Service.Active);

        var completedTags = Snapshot(harness)
            .Where(e => e.State == DownloadState.Completed)
            .Select(e => e.Tag)
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["a:1b", "b:2b"], completedTags);
    }

    [Fact]
    public async Task Download_StartThrows_ReturnsFailedWithoutLeavingActiveEntry()
    {
        var harness = Create(cli => cli.StartFactory = _ => throw new InvalidOperationException("找不到 flm.exe"));

        var outcome = await harness.Service.DownloadAsync("qwen3:4b").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(DownloadOutcome.Failed, outcome);
        var terminal = Snapshot(harness)[^1];
        Assert.Equal(DownloadState.Failed, terminal.State);
        Assert.Contains("找不到 flm.exe", terminal.Message);
        Assert.Empty(harness.Service.Active);
    }

    [Fact]
    public async Task Active_ReturnsSnapshotCopy()
    {
        var harness = Create();
        var task = harness.Service.DownloadAsync("qwen3:4b");
        await TestWait.UntilAsync(() => harness.Cli.StartCount == 1);

        var snapshot = harness.Service.Active;
        Assert.True(snapshot.ContainsKey("qwen3:4b"));
        Assert.Equal(DownloadState.Preparing, snapshot["qwen3:4b"].State);

        harness.Cli.Started[0].Exit(0);
        await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(harness.Service.Active);
        Assert.True(snapshot.ContainsKey("qwen3:4b"));
    }

    [Fact]
    public async Task RemoveAsync_ReturnsFalseWhenCliReportsFailure()
    {
        var harness = Create(cli => cli.RunHandler = (args, _, _) => Task.FromResult(
            args.Count > 1 && args[1] == "missing:1b"
                ? new FlmProcessResult(1, string.Empty, "model not found")
                : new FlmProcessResult(0, string.Empty, string.Empty)));

        Assert.False(await harness.Service.RemoveAsync("missing:1b"));
        Assert.True(await harness.Service.RemoveAsync("qwen3:4b"));
    }

    [Fact]
    public async Task RemoveAsync_CallerCancellation_PropagatesOce()
    {
        var harness = Create(cli => cli.RunHandler = (_, _, token) =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new FlmProcessResult(1, string.Empty, "cancelled"));
        });
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            harness.Service.RemoveAsync("qwen3:4b", cts.Token));
    }

    private static int FindIndex(IReadOnlyList<IReadOnlyList<string>> arguments, string tag)
    {
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i].Contains(tag))
            {
                return i;
            }
        }

        throw new InvalidOperationException($"no start for {tag}");
    }
}
