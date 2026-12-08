using FlmConsole.App.Services;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Server;

namespace FlmConsole.UiTests;

/// <summary>
/// A host that never launches <c>flm serve</c>: view-model tests stay fast and
/// cannot touch the NPU. Starting it reports <see cref="ServerState.Running"/>.
/// </summary>
public sealed class StubServerHost : IFlmServerHost
{
    public ServerState State { get; private set; } = ServerState.Stopped;

    public IReadOnlyList<string> Arguments { get; private set; } = [];

    public int StartCount { get; private set; }

    public ServeSettings? CurrentSettings { get; private set; }

    public event EventHandler<ServerState>? StateChanged;

    public event EventHandler<FlmOutputLine>? LogReceived
    {
        add { }
        remove { }
    }

    public Task<bool> StartAsync(ServeSettings settings, CancellationToken cancellationToken = default)
    {
        StartCount++;
        CurrentSettings = settings;
        Arguments = settings.ToArguments();
        SetState(ServerState.Running);
        return Task.FromResult(true);
    }

    /// <summary>Pretends a server is already running with these settings.</summary>
    public void SeedRunning(ServeSettings settings)
    {
        CurrentSettings = settings;
        Arguments = settings.ToArguments();
        SetState(ServerState.Running);
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        SetState(ServerState.Stopped);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private void SetState(ServerState state)
    {
        State = state;
        StateChanged?.Invoke(this, state);
    }
}
/// <summary>Fixed Windows readings for view-model tests.</summary>
public sealed class StubSystemMetricsSampler : ISystemMetricsSampler
{
    public SystemMetrics Sample() => new(
        CpuPercent: 10,
        MemoryUsedPercent: 50,
        MemoryAvailableBytes: 8_000_000_000,
        MemoryTotalBytes: 16_000_000_000,
        GpuName: "test gpu",
        GpuPercent: 5,
        NpuName: "test npu",
        NpuPercent: 2);
}

