using System.Threading;
using FlmConsole.App.Services;

namespace FlmConsole.UiTests;

/// <summary>
/// The Windows sampler is the fallback that keeps load visible when FLM has no
/// telemetry endpoint. It must report real values or null, never a made-up 0.
/// </summary>
public class SystemMetricsSamplerTests
{
    [Fact]
    public void Sample_ReportsRealWindowsMetrics()
    {
        using var sampler = new SystemMetricsSampler();

        var first = sampler.Sample();
        Assert.NotNull(first.MemoryTotalBytes);
        Assert.True(first.MemoryTotalBytes > 0, "总内存应大于 0");

        // PDH and CPU need a second sample to have a baseline.
        Thread.Sleep(1200);
        var second = sampler.Sample();

        Assert.NotNull(second.MemoryUsedPercent);
        Assert.InRange(second.MemoryUsedPercent!.Value, 0, 100);

        Assert.NotNull(second.CpuPercent);
        Assert.InRange(second.CpuPercent!.Value, 0, 100);

        if (second.NpuPresent)
        {
            Assert.False(string.IsNullOrWhiteSpace(second.NpuName));
        }

        if (second.GpuPresent)
        {
            Assert.False(string.IsNullOrWhiteSpace(second.GpuName));
        }
    }

    [Fact]
    public void Sample_AfterDispose_ReturnsEmptyAndDoesNotReopenHandles()
    {
        var sampler = new SystemMetricsSampler();

        _ = sampler.Sample();
        sampler.Dispose();

        var after = sampler.Sample();
        Assert.Equal(SystemMetrics.Empty, after);

        // Dispose is idempotent and a second call must not throw.
        sampler.Dispose();
    }
}
