using System.Diagnostics;
using System.Net.Sockets;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Http;
using Microsoft.Extensions.Logging;

namespace FlmConsole.Core.Server;

/// <summary>
/// The parameters of a <c>flm serve</c> invocation, rendered to arguments.
/// </summary>
public sealed record ServeSettings
{
    public string? ChatModel { get; init; }

    public string? AsrModel { get; init; }

    public string? EmbeddingModel { get; init; }

    public int Port { get; init; } = 52625;

    public string Host { get; init; } = "127.0.0.1";

    /// <summary>Context length; null lets each model use its catalog default.</summary>
    public int? ContextLength { get; init; }

    public string PowerMode { get; init; } = "performance";

    public int QueueLength { get; init; } = 10;

    public int MaxSockets { get; init; } = 10;

    public bool Cors { get; init; } = true;

    public string? CorsOrigins { get; init; }

    public int? PrefixCacheMb { get; init; }

    public int? PrefixSlots { get; init; }

    public bool Quiet { get; init; }

    public bool AutoModel { get; init; }

    public string? AutoModels { get; init; }

    public string? DecisionModel { get; init; }

    /// <summary>Builds the argument list for <c>flm serve</c>.</summary>
    public IReadOnlyList<string> ToArguments()
    {
        var args = new List<string> { "serve" };

        if (!string.IsNullOrWhiteSpace(ChatModel))
        {
            args.Add(ChatModel);
        }

        if (!string.IsNullOrWhiteSpace(AsrModel))
        {
            args.Add("-a");
            args.Add(AsrModel);
        }

        if (!string.IsNullOrWhiteSpace(EmbeddingModel))
        {
            args.Add("-e");
            args.Add(EmbeddingModel);
        }

        if (!string.IsNullOrWhiteSpace(DecisionModel))
        {
            args.Add("--decision");
            args.Add(DecisionModel);
        }

        if (Port != 52625)
        {
            args.Add("-p");
            args.Add(Port.ToString());
        }

        if (!string.Equals(Host, "127.0.0.1", StringComparison.Ordinal))
        {
            args.Add("--host");
            args.Add(Host);
        }

        if (ContextLength is { } ctx)
        {
            args.Add("-c");
            args.Add(ctx.ToString());
        }

        if (!string.Equals(PowerMode, "performance", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("--pmode");
            args.Add(PowerMode);
        }

        if (QueueLength != 10)
        {
            args.Add("-q");
            args.Add(QueueLength.ToString());
        }

        if (MaxSockets != 10)
        {
            args.Add("-s");
            args.Add(MaxSockets.ToString());
        }

        if (!Cors)
        {
            args.Add("--cors");
            args.Add("0");
        }
        else if (!string.IsNullOrWhiteSpace(CorsOrigins))
        {
            args.Add("--cors-origins");
            args.Add(CorsOrigins);
        }

        if (PrefixCacheMb is { } cacheMb)
        {
            args.Add("--prefix-cache-mb");
            args.Add(cacheMb.ToString());
        }

        if (PrefixSlots is { } slots)
        {
            args.Add("--prefix-slots");
            args.Add(slots.ToString());
        }

        if (Quiet)
        {
            args.Add("--quiet");
        }

        if (AutoModel)
        {
            args.Add("--auto-model");
            if (!string.IsNullOrWhiteSpace(AutoModels))
            {
                args.Add("--auto-models");
                args.Add(AutoModels);
            }
        }

        return args;
    }

    /// <summary>
    /// A copy of these settings as a command line, for display.
    /// </summary>
    public string ToCommandLine()
    {
        var parts = new List<string> { "flm" };
        foreach (var arg in ToArguments())
        {
            parts.Add(arg.Contains(' ') ? $"\"{arg}\"" : arg);
        }

        return string.Join(' ', parts);
    }

    /// <summary>
    /// Client options for reaching this server. The CLI keeps the original bind
    /// host; the client always gets a connectable one (wildcards become loopback).
    /// </summary>
    public FlmServerOptions ToServerOptions() => new()
    {
        Host = FlmServerOptions.NormalizeHost(Host),
        Port = Port,
    };
}

public enum ServerState
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Failed,
}

/// <summary>
/// Owns the lifetime of the <c>flm serve</c> child process.
/// </summary>
public interface IFlmServerHost : IAsyncDisposable
{
    ServerState State { get; }

    IReadOnlyList<string> Arguments { get; }

    ServeSettings? CurrentSettings { get; }

    event EventHandler<ServerState>? StateChanged;

    /// <summary>Raised for each log line the server writes.</summary>
    event EventHandler<Cli.FlmOutputLine>? LogReceived;

    /// <summary>
    /// Starts the server and waits until it answers <c>/v1/version</c> or fails.
    /// </summary>
    Task<bool> StartAsync(ServeSettings settings, CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Starts <c>flm serve</c>, waits for the documented ready banner, and keeps the
/// process tree clean on shutdown.
/// </summary>
public sealed class FlmServerHost(
    IFlmCli cli,
    IFlmServerClient client,
    ILogger<FlmServerHost> logger) : IFlmServerHost
{
    /// <summary>Printed by the server once it is listening (server.cpp:736).</summary>
    private const string ReadyMarker = "WebServer started on port";

    private static readonly TimeSpan ReadinessTimeout = TimeSpan.FromSeconds(120);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile IFlmProcess? _process;
    private CancellationTokenSource? _readyCts;
    private volatile ServerState _state = ServerState.Stopped;
    private int _disposed;

    public ServerState State => _state;

    public IReadOnlyList<string> Arguments { get; private set; } = [];

    public ServeSettings? CurrentSettings { get; private set; }

    public event EventHandler<ServerState>? StateChanged;

    public event EventHandler<FlmOutputLine>? LogReceived;

    public async Task<bool> StartAsync(ServeSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();

        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        // 只在“启动/替换/清理”时持锁；就绪等待（最长 120s）放到锁外，
        // 这样 StopAsync/DisposeAsync 才能打断正在等待的启动。
        if (!await TryEnterGateAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        IFlmProcess? process = null;
        CancellationTokenSource? readyCts = null;
        TaskCompletionSource<bool>? banner = null;
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            // 先清理上一次的进程（仍在运行的服务，或已退出但句柄还留着的失败进程）。
            // 任何失败路径都不能覆盖或遗留旧的 _process。
            await StopCoreAsync().ConfigureAwait(false);

            if (settings.Port is < 1 or > 65535)
            {
                logger.LogError("Invalid port {Port}", settings.Port);
                LogReceived?.Invoke(this, new FlmOutputLine(
                    $"端口 {settings.Port} 无效，必须在 1–65535 之间。", false));
                SetState(ServerState.Failed);
                return false;
            }

            FlmServerOptions serverOptions;
            try
            {
                serverOptions = settings.ToServerOptions();
                _ = serverOptions.BaseUri;
            }
            catch (UriFormatException ex)
            {
                logger.LogError(ex, "Invalid host {Host}", settings.Host);
                LogReceived?.Invoke(this, new FlmOutputLine($"主机名 {settings.Host} 无效。", false));
                SetState(ServerState.Failed);
                return false;
            }

            if (!await IsPortFreeAsync(settings.Host, settings.Port, cancellationToken).ConfigureAwait(false))
            {
                logger.LogError("Port {Port} is already in use", settings.Port);
                LogReceived?.Invoke(this, new FlmOutputLine(
                    $"端口 {settings.Port} 已被占用，请换一个端口或先停止占用它的程序。", false));
                SetState(ServerState.Failed);
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();

            var args = settings.ToArguments();
            Arguments = args;
            CurrentSettings = settings;

            IFlmProcess started;
            try
            {
                // A fresh server on a possibly different port: point the HTTP client first.
                client.Reconfigure(serverOptions);
                started = cli.Start(args);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to start flm serve");
                LogReceived?.Invoke(this, new FlmOutputLine($"无法启动服务：{ex.Message}", false));
                SetState(ServerState.Failed);
                return false;
            }

            var startBanner = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            banner = startBanner;
            started.Output += (_, line) =>
            {
                LogReceived?.Invoke(this, line);
                if (line.Text.Contains(ReadyMarker, StringComparison.Ordinal))
                {
                    startBanner.TrySetResult(true);
                }
            };
            started.Exited += (_, code) => OnProcessExited(started, startBanner, code);

            readyCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _process = started;
            _readyCts = readyCts;
            process = started;
            SetState(ServerState.Starting);
        }
        finally
        {
            ReleaseGate();
        }

        if (process is null || readyCts is null || banner is null)
        {
            return false;
        }

        bool ready;
        try
        {
            var bannerTask = banner.Task;
            var healthTask = WaitForHealthAsync(process, readyCts.Token);
            try
            {
                var completed = await Task.WhenAny(bannerTask, healthTask).ConfigureAwait(false);
                ready = completed == bannerTask
                    ? await bannerTask.ConfigureAwait(false)
                    : await healthTask.ConfigureAwait(false);
            }
            finally
            {
                // 另一条等待路径不再需要了：取消并观察，避免留下游离任务。
                try
                {
                    readyCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // 已被 StopAsync 清理。
                }

                await ObserveAsync(healthTask, "health wait").ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            var cancelledByCaller = cancellationToken.IsCancellationRequested;
            await CleanupFailedStartAsync(process, readyCts, ServerState.Failed).ConfigureAwait(false);
            if (cancelledByCaller)
            {
                throw;
            }

            // 被 StopAsync 打断：进程与状态已由 StopAsync 清理。
            return false;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while waiting for the FLM server to become ready");
            LogReceived?.Invoke(this, new FlmOutputLine($"等待服务就绪失败：{ex.Message}", false));
            await CleanupFailedStartAsync(process, readyCts, ServerState.Failed).ConfigureAwait(false);
            return false;
        }

        if (!ready)
        {
            await CleanupFailedStartAsync(process, readyCts, ServerState.Failed).ConfigureAwait(false);
            return false;
        }

        // 只有进程仍是我们起的那个、还活着、状态仍是 Starting，才算启动成功。
        var startedOk = false;
        if (!await TryEnterGateAsync(CancellationToken.None).ConfigureAwait(false))
        {
            // 主机已经 Dispose：按失败收尾（进程已由 Dispose 清理）。
            readyCts.Dispose();
            await CleanupFailedStartAsync(process, readyCts, ServerState.Failed).ConfigureAwait(false);
            return false;
        }

        try
        {
            if (ReferenceEquals(_readyCts, readyCts))
            {
                _readyCts = null;
            }

            readyCts.Dispose();

            if (ReferenceEquals(_process, process) && !process.HasExited && _state is ServerState.Starting)
            {
                SetState(ServerState.Running);

                // 复查一次：进程可能恰好在健康通过后、设置 Running 之前退出，
                // 退出处理器可能已经设置过 Failed。
                if (!process.HasExited && _state is ServerState.Running)
                {
                    logger.LogInformation("FLM server is up on {Host}:{Port}", settings.Host, settings.Port);
                    startedOk = true;
                }
            }
        }
        finally
        {
            ReleaseGate();
        }

        if (!startedOk)
        {
            await CleanupFailedStartAsync(process, readyCts, ServerState.Failed).ConfigureAwait(false);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Waits until <c>/v1/version</c> reports ready (not merely any HTTP answer).
    /// Returns false on timeout/process exit; propagates cancellation.
    /// </summary>
    private async Task<bool> WaitForHealthAsync(IFlmProcess process, CancellationToken cancellationToken)
    {
        var deadline = Stopwatch.StartNew();

        while (deadline.Elapsed < ReadinessTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (process.HasExited)
            {
                return false;
            }

            var health = await client.GetHealthAsync(cancellationToken).ConfigureAwait(false);
            if (health is { IsReady: true })
            {
                return true;
            }

            // 客户端把调用方取消吞成了 null（不可达）；这里立刻显式检查，
            // 不能把取消当成“尚未就绪”继续轮询。
            cancellationToken.ThrowIfCancellationRequested();

            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
        }

        logger.LogWarning("FLM server did not become ready within {Timeout}", ReadinessTimeout);
        return false;
    }

    private void OnProcessExited(IFlmProcess process, TaskCompletionSource<bool> banner, int code)
    {
        // 唤醒可能正在等待就绪的 StartAsync；真正转换由锁内逻辑收口。
        banner.TrySetResult(false);

        if (!ReferenceEquals(_process, process) || _state is ServerState.Stopping)
        {
            return;
        }

        LogReceived?.Invoke(this, new FlmOutputLine($"服务进程已退出（代码 {code}）。", false));
        SetState(code == 0 ? ServerState.Stopped : ServerState.Failed);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (!await TryEnterGateAsync(cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            ReleaseGate();
        }
    }

    private async Task StopCoreAsync()
    {
        // 打断仍在锁外等待就绪的 StartAsync。CTS 由 StartAsync 负责 Dispose，
        // 这里只取消，避免 Cancel 与 Dispose 并发。
        var readyCts = _readyCts;
        _readyCts = null;
        if (readyCts is not null)
        {
            try
            {
                readyCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 已释放。
            }
        }

        var process = _process;
        _process = null;

        if (process is null)
        {
            SetState(ServerState.Stopped);
            return;
        }

        SetState(ServerState.Stopping);
        try
        {
            await process.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Error while stopping the server process");
        }
        finally
        {
            SetState(ServerState.Stopped);
        }
    }

    /// <summary>
    /// Cleans up a start that did not reach Running. Never touches a process or
    /// state that a newer Start/Stop already owns.
    /// </summary>
    private async Task CleanupFailedStartAsync(
        IFlmProcess process,
        CancellationTokenSource readyCts,
        ServerState failureState)
    {
        if (!await TryEnterGateAsync(CancellationToken.None).ConfigureAwait(false))
        {
            readyCts.Dispose();
            return;
        }

        try
        {
            if (ReferenceEquals(_readyCts, readyCts))
            {
                _readyCts = null;
            }

            readyCts.Dispose();

            if (!ReferenceEquals(_process, process))
            {
                // StopAsync 已清理该进程并更新了状态，不能覆盖。
                return;
            }

            _process = null;
            try
            {
                await process.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Error while cleaning up a failed server start");
            }

            SetState(failureState);
        }
        finally
        {
            ReleaseGate();
        }
    }

    /// <summary>
    /// Acquires the gate unless DisposeAsync has already disposed it. A
    /// Stop/Start finishing after DisposeAsync (e.g. a cancelled StartAsync
    /// cleaning up) must not fail with ObjectDisposedException.
    /// </summary>
    private async Task<bool> TryEnterGateAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private void ReleaseGate()
    {
        try
        {
            _gate.Release();
        }
        catch (ObjectDisposedException)
        {
            // 门闩已随主机释放；本次操作即将结束，无需归还计数。
        }
    }

    private void SetState(ServerState state)
    {
        if (_state == state)
        {
            return;
        }

        _state = state;
        StateChanged?.Invoke(this, state);
    }

    private async Task ObserveAsync(Task task, string what)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消另一条等待路径是预期结果。
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Background {What} failed", what);
        }
    }

    private static async Task<bool> IsPortFreeAsync(string host, int port, CancellationToken cancellationToken)
    {
        if (port is < 1 or > 65535)
        {
            // 非法端口由 StartAsync 统一报错；这里不抛 ArgumentOutOfRangeException。
            return true;
        }

        try
        {
            using var tcp = new TcpClient();
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            // 服务端绑定通配地址时不能直接连 0.0.0.0 / * / ::，要换成回环地址。
            var connectHost = FlmServerOptions.NormalizeHost(host);
            await tcp.ConnectAsync(connectHost, port, linked.Token).ConfigureAwait(false);
            return false; // Something accepted the connection.
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // 调用方取消不是“端口空闲”，不能继续启动。
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return true; // 400ms 内没连上：本机回环上视为没有监听。
        }
        catch (SocketException)
        {
            // 取消可能先表现为连接中止的 SocketException。
            cancellationToken.ThrowIfCancellationRequested();
            return true;
        }
        catch (ArgumentException)
        {
            // 主机名含非法字符；交给后续 URL 校验/启动流程报错。
            cancellationToken.ThrowIfCancellationRequested();
            return true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        // App.OnExit 会同步等 main.DisposeAsync()，随后 DI 容器释放单例时还会
        // 再调一次；重复调用必须直接返回，不能再碰可能已释放的门闩。
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            if (!await TryEnterGateAsync(CancellationToken.None).ConfigureAwait(false))
            {
                return;
            }

            try
            {
                await StopCoreAsync().ConfigureAwait(false);
            }
            finally
            {
                ReleaseGate();
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Error while shutting down the server host");
        }
        finally
        {
            _gate.Dispose();
        }
    }
}
