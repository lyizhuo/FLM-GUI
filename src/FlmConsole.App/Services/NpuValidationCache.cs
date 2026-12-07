using System.Diagnostics;
using FlmConsole.Core.Cli;
using Microsoft.Extensions.Logging;

namespace FlmConsole.App.Services;

/// <summary>
/// The NPU stack report from <c>flm validate --json</c>.
/// </summary>
public sealed record ValidationReport
{
    public required bool Ready { get; init; }

    /// <summary>NPU generation, e.g. <c>aie2p</c>.</summary>
    public string? Platform { get; init; }

    /// <summary>Host OS as FLM reports it, e.g. <c>windows</c>.</summary>
    public string? HostPlatform { get; init; }

    public bool? NpuDriverOk { get; init; }

    /// <summary>The raw JSON, kept for diagnostics.</summary>
    public string Raw { get; init; } = string.Empty;

    public string Summary =>
        HostPlatform is null && Platform is null
            ? "—"
            : $"{HostPlatform ?? "—"} · {Platform ?? "—"}";
}

/// <summary>
/// Caches the validation report so dashboard and storage do not each spawn a
/// <c>flm validate</c> process on first visit.
/// </summary>
public interface INpuValidationCache
{
    ValidationReport? Last { get; }

    DateTimeOffset? LoadedAt { get; }

    /// <summary>
    /// Returns the report, running <c>flm validate</c> when nothing is cached
    /// or <paramref name="force"/> is set.
    /// </summary>
    Task<ValidationReport?> GetAsync(bool force = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// The reported NPU platform, or null when it is unknown.
    /// </summary>
    string? Platform { get; }
}

public sealed class NpuValidationCache(IFlmCli cli, ILogger<NpuValidationCache> logger) : INpuValidationCache
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ValidationReport? _last;
    private DateTimeOffset? _loadedAt;

    public ValidationReport? Last => _last;

    public DateTimeOffset? LoadedAt => _loadedAt;

    public string? Platform => _last?.Platform;

    public async Task<ValidationReport?> GetAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (_last is not null && !force)
        {
            return _last;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_last is not null && !force)
            {
                return _last;
            }

            var stopwatch = Stopwatch.StartNew();
            var result = await cli.RunAsync(["validate", "--json"], TimeSpan.FromSeconds(60), cancellationToken)
                .ConfigureAwait(false);

            if (!result.Succeeded)
            {
                logger.LogWarning("flm validate failed: {Error}", result.StandardError);
                return _last;
            }

            var report = Parse(result.StandardOutput);
            if (report is null)
            {
                return _last;
            }

            _last = report;
            _loadedAt = DateTimeOffset.Now;
            logger.LogInformation("NPU validation cached in {Ms} ms (ready={Ready}, platform={Platform})",
                stopwatch.ElapsedMilliseconds, report.Ready, report.Platform);

            return report;
        }
        catch (OperationCanceledException)
        {
            return _last;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ValidationReport? Parse(string json)
    {
        var start = json.IndexOf('{');
        if (start < 0)
        {
            return null;
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json[start..]);
            var root = doc.RootElement;

            return new ValidationReport
            {
                Ready = root.TryGetProperty("ready", out var ready) && ready.ValueKind == System.Text.Json.JsonValueKind.True,
                Platform = root.TryGetProperty("npu_platform", out var platform) ? platform.GetString() : null,
                HostPlatform = root.TryGetProperty("platform", out var host) ? host.GetString() : null,
                NpuDriverOk = root.TryGetProperty("npu_driver_ok", out var driver)
                    ? driver.ValueKind == System.Text.Json.JsonValueKind.True
                    : null,
                Raw = json,
            };
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
