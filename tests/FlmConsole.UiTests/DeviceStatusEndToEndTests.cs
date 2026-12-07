using System.Net.Http;
using FlmConsole.Core.Http;

namespace FlmConsole.UiTests;

/// <summary>
/// Device readings against a live server. v1.0.14 has no utilization endpoint,
/// but it must still report NPU availability rather than looking offline.
/// </summary>
[Collection("live-server")]
public class DeviceStatusEndToEndTests
{
    private static HttpClient CreateClient() => new()
    {
        BaseAddress = new Uri("http://127.0.0.1:52625"),
        Timeout = TimeSpan.FromMinutes(2),
    };

    private static async Task<bool> ServerIsUpAsync()
    {
        var client = new FlmServerClient(CreateClient());
        return await client.GetHealthAsync().ConfigureAwait(false) is not null;
    }

    [Fact]
    public async Task Devices_ReportNpuAvailabilityWithoutUtilization()
    {
        if (!await ServerIsUpAsync())
        {
            return;
        }

        var client = new FlmServerClient(CreateClient());
        var snapshot = await client.GetDevicesAsync();

        Assert.NotNull(snapshot);

        // Either the newer rich endpoint answered, or the v1.0.14 fallback did.
        Assert.True(
            snapshot!.Npu?.UtilizationPercent is not null || snapshot.NpuAvailable,
            "有服务器在监听，却既没有利用率也没有可用状态。");
    }
}
