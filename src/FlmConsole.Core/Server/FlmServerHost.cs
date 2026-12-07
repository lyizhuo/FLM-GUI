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

    public FlmServerOptions ToServerOptions() => new() { Host = Host, Port = Port };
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

    private readonly SemaphoreSlim _gate = new(1, 1);
    private IFlmProcess? _process;
    private ServerState _state = ServerState.Stopped;

    public ServerState State => _state;

    public IReadOnlyList<string> Arguments { get; private set; } = [];

    public ServeSettings? CurrentSettings { get; private set; }

    public event EventHandler<ServerState>? StateChanged;

    public event EventHandler<FlmOutputLine>? LogReceived;

    public async Task<bool> StartAsync(ServeSettings settings, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_state is ServerState.Running)
            {
                await StopCoreAsync().ConfigureAwait(false);
            }

            if (!await IsPortFreeAsync(settings.Host, settings.Port, cancellationToken).ConfigureAwait(false))
            {
                logger.LogError("Port {Port} is already in use", settings.Port);
                LogReceived?.Invoke(this, new FlmOutputLine(
                    $"端口 {settings.Port} 已被占用，请换一个端口或先停止占用它的程序。", false));
                SetState(ServerState.Failed);
                return false;
            }

            var args = settings.ToArguments();
            Arguments = args;
            CurrentSettings = settings;

            try
            {
                // A fresh server on a possibly different port: point the HTTP client first.
                client.Reconfigure(settings.ToServerOptions());
                _process = cli.Start(args);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to start flm serve");
                LogReceived?.Invoke(this, new FlmOutputLine($"无法启动服务：{ex.Message}", false));
                SetState(ServerState.Failed);
                return false;
            }

            SetState(ServerState.Starting);

            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            _process.Output += (_, line) =>
            {
                LogReceived?.Invoke(this, line);
                if (line.Text.Contains(ReadyMarker, StringComparison.Ordinal))
                {
                    ready.TrySetResult(true);
                }
            };

            _process.Exited += (_, code) =>
            {
                if (_state is ServerState.Starting)
                {
                    ready.TrySetResult(false);
                }

                if (_state is not ServerState.Stopping)
                {
                    LogReceived?.Invoke(this, new FlmOutputLine($"服务进程已退出（代码 {code}）。", false));
                    SetState(code == 0 ? ServerState.Stopped : ServerState.Failed);
                }
            };

            // Two independent readiness signals: the banner and /v1/version.
            // Whichever comes first wins, so a slow banner does not block a
            // working server.
            var bannerTask = ready.Task;
            var healthTask = WaitForHealthAsync(settings, cancellationToken);

            var completed = await Task.WhenAny(bannerTask, healthTask).ConfigureAwait(false);
            var healthy = completed == bannerTask
                ? await bannerTask.ConfigureAwait(false)
                : await healthTask.ConfigureAwait(false);

            if (!healthy && _process is { HasExited: true })
            {
                SetState(ServerState.Failed);
                return false;
            }

            SetState(ServerState.Running);
            logger.LogInformation("FLM server is up on {Host}:{Port}", settings.Host, settings.Port);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> WaitForHealthAsync(ServeSettings settings, CancellationToken cancellationToken)
    {
        var deadline = Stopwatch.StartNew();
        var timeout = TimeSpan.FromSeconds(120);

        while (deadline.Elapsed < timeout && !cancellationToken.IsCancellationRequested)
        {
            if (_process is { HasExited: true })
            {
                return false;
            }

            var health = await client.GetHealthAsync(cancellationToken).ConfigureAwait(false);
            if (health is not null)
            {
                return true;
            }

            try
            {
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return false;
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task StopCoreAsync()
    {
        if (_process is null)
        {
            SetState(ServerState.Stopped);
            return;
        }

        SetState(ServerState.Stopping);
        try
        {
            await _process.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Error while stopping the server process");
        }
        finally
        {
            _process = null;
            SetState(ServerState.Stopped);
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

    private static async Task<bool> IsPortFreeAsync(string host, int port, CancellationToken cancellationToken)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromMilliseconds(400));

            var connectHost = host is "0.0.0.0" or "*" ? "127.0.0.1" : host;
            await tcp.ConnectAsync(connectHost, port, cts.Token).ConfigureAwait(false);
            return false; // Something accepted the connection.
        }
        catch (OperationCanceledException)
        {
            return true; // Timed out: nothing listening.
        }
        catch (SocketException)
        {
            return true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }
}
