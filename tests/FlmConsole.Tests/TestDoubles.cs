using System.Runtime.CompilerServices;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Http;

namespace FlmConsole.Tests;

/// <summary>
/// Points <see cref="FlmCli"/> at a fixed executable (real tests use cmd.exe).
/// </summary>
internal sealed class FixedFlmLocator(string? path) : IFlmLocator
{
    public string? ExecutablePath => path;

    public bool IsAvailable => path is not null;

    public string? Refresh() => path;
}

/// <summary>
/// In-memory <see cref="IFlmProcess"/> whose exit, output and stop calls are
/// driven by the test. Mirrors FlmProcess: WaitForExitAsync completes on exit
/// and StopAsync ends the process.
/// </summary>
internal sealed class FakeFlmProcess : IFlmProcess
{
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;
    private int _exitCode = -1;

    public int Id { get; } = 4242;

    public bool HasExited => _exited.Task.IsCompleted;

    public int ExitCode => HasExited ? _exitCode : -1;

    public bool StopCalled { get; private set; }

    public int? RequestedGraceMs { get; private set; }

    public bool Disposed => Volatile.Read(ref _disposed) != 0;

    public bool ExitOnStop { get; set; } = true;

    public int StopExitCode { get; set; } = 137;

    public event EventHandler<FlmOutputLine>? Output;

    public event EventHandler<int>? Exited;

    public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default) =>
        _exited.Task.WaitAsync(cancellationToken);

    public void EmitOutput(string text) => Output?.Invoke(this, new FlmOutputLine(text, false));

    public void Exit(int code)
    {
        if (_exited.TrySetResult(code))
        {
            _exitCode = code;
            Exited?.Invoke(this, code);
        }
    }

    public Task StopAsync(TimeSpan? gracePeriod = null)
    {
        StopCalled = true;
        if (gracePeriod is { } grace)
        {
            RequestedGraceMs = (int)grace.TotalMilliseconds;
        }

        if (ExitOnStop)
        {
            Exit(StopExitCode);
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        if (!HasExited)
        {
            Exit(StopExitCode);
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Fake <see cref="IFlmCli"/>: Start returns configured processes and records
/// the argument lists; RunAsync delegates to the configured handler.
/// </summary>
internal sealed class FakeFlmCli : IFlmCli
{
    private readonly object _sync = new();
    private readonly List<FakeFlmProcess> _started = [];
    private readonly List<IReadOnlyList<string>> _arguments = [];

    public Func<IReadOnlyList<string>, FakeFlmProcess>? StartFactory { get; set; }

    public Func<IReadOnlyList<string>, TimeSpan?, CancellationToken, Task<FlmProcessResult>>? RunHandler { get; set; }

    public IReadOnlyList<FakeFlmProcess> Started
    {
        get
        {
            lock (_sync)
            {
                return _started.ToArray();
            }
        }
    }

    public IReadOnlyList<IReadOnlyList<string>> Arguments
    {
        get
        {
            lock (_sync)
            {
                return _arguments.ToArray();
            }
        }
    }

    public int StartCount
    {
        get
        {
            lock (_sync)
            {
                return _started.Count;
            }
        }
    }

    public IFlmProcess Start(IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment = null)
    {
        var process = StartFactory?.Invoke(arguments) ?? new FakeFlmProcess();
        lock (_sync)
        {
            _arguments.Add(arguments.ToArray());
            _started.Add(process);
        }

        return process;
    }

    public Task<FlmProcessResult> RunAsync(
        IReadOnlyList<string> arguments,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (RunHandler is not null)
        {
            return RunHandler(arguments, timeout, cancellationToken);
        }

        return Task.FromResult(new FlmProcessResult(0, string.Empty, string.Empty));
    }
}

/// <summary>
/// Fake <see cref="IFlmServerClient"/> for host tests. Health defaults to
/// "never answers" (like a server that has not bound yet) until configured.
/// </summary>
internal sealed class FakeFlmServerClient : IFlmServerClient
{
    private int _healthCalls;

    public FlmServerOptions Options { get; private set; } = new();

    public FlmServerOptions? LastConfigured { get; private set; }

    public Func<CancellationToken, Task<HealthStatus?>> HealthHandler { get; set; } =
        static async cancellationToken =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        };

    public int HealthCalls => Volatile.Read(ref _healthCalls);

    public void Reconfigure(FlmServerOptions options)
    {
        Options = options;
        LastConfigured = options;
    }

    public async Task<HealthStatus?> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _healthCalls);
        return await HealthHandler(cancellationToken);
    }

    public Task<string?> GetVersionAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);

    public Task<IReadOnlyList<ServerModelInfo>> GetModelsAsync(
        bool installedOnly = false,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ServerModelInfo>>([]);

    public Task<DeviceSnapshot?> GetDevicesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<DeviceSnapshot?>(null);

    public Task<IReadOnlyList<LoadedModel>> GetRunningModelsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<LoadedModel>>([]);

    public async IAsyncEnumerable<ChatStreamChunk> StreamChatAsync(
        ChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield break;
    }

    public Task<ChatCompletionResult> CompleteChatAsync(
        ChatRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ChatCompletionResult(false, string.Empty, null, null, null));

    public async IAsyncEnumerable<TranscriptionChunk> TranscribeAsync(
        TranscriptionRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield break;
    }
}

internal static class TestWait
{
    /// <summary>Polls a condition until it holds or the timeout elapses.</summary>
    public static async Task UntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("Condition was not met in time.");
            }

            await Task.Delay(10);
        }
    }
}
