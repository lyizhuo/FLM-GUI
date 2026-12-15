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
    /// Returns the report, running <c>flm validate</c> when nothing is cached,
    /// when the cached report is older than its TTL, or when <paramref name="force"/>
    /// is set. A forced call that fails returns null instead of the stale report.
    /// </summary>
    Task<ValidationReport?> GetAsync(bool force = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// The reported NPU platform, or null when it is unknown.
    /// </summary>
    string? Platform { get; }
}

public sealed class NpuValidationCache(IFlmCli cli, ILogger<NpuValidationCache> logger) : INpuValidationCache
{
    /// <summary>How long a successful report is trusted without a forced refresh.</summary>
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);

    /// <summary>How long a failed run suppresses further non-forced attempts.</summary>
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromMinutes(1);

    private sealed record CacheState(
        ValidationReport? Last,
        DateTimeOffset? LoadedAt,
        DateTimeOffset RetryAfter);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private CacheState _state = new(null, null, DateTimeOffset.MinValue);

    public ValidationReport? Last => Volatile.Read(ref _state).Last;

    public DateTimeOffset? LoadedAt => Volatile.Read(ref _state).LoadedAt;

    public string? Platform => Volatile.Read(ref _state).Last?.Platform;

    public async Task<ValidationReport?> GetAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (!force && TryGetCached(out var cached))
        {
            return cached;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!force && TryGetCached(out cached))
            {
                return cached;
            }

            var stopwatch = Stopwatch.StartNew();
            try
            {
                var result = await cli.RunAsync(["validate", "--json"], TimeSpan.FromSeconds(60), cancellationToken)
                    .ConfigureAwait(false);

                if (!result.Succeeded)
                {
                    var detail = Trim(result.StandardError);
                    var reason = detail.Length > 0
                        ? $"flm validate 失败（退出码 {result.ExitCode}）：{detail}"
                        : $"flm validate 失败（退出码 {result.ExitCode}）";
                    return RecordFailure(reason, result.StandardError, stopwatch, force);
                }

                var report = Parse(result.StandardOutput);
                if (report is null)
                {
                    return RecordFailure("flm validate 返回了无法解析的输出", result.StandardOutput, stopwatch, force);
                }

                var state = new CacheState(report, DateTimeOffset.Now, DateTimeOffset.MinValue);
                Volatile.Write(ref _state, state);
                logger.LogInformation("NPU validation cached in {Ms} ms (ready={Ready}, platform={Platform})",
                    stopwatch.ElapsedMilliseconds, report.Ready, report.Platform);

                return report;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The caller cancelled: let its catch (OperationCanceledException)
                // see the cancellation instead of a silent stale report.
                throw;
            }
            catch (TimeoutException ex)
            {
                return RecordFailure($"flm validate 超时：{ex.Message}", ex.ToString(), stopwatch, force);
            }
            catch (OperationCanceledException ex)
            {
                // Internal timeout (FlmCli links the timeout into its token).
                return RecordFailure($"flm validate 超时：{ex.Message}", ex.ToString(), stopwatch, force);
            }
            catch (Exception ex)
            {
                return RecordFailure($"flm validate 出错：{ex.Message}", ex.ToString(), stopwatch, force);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool TryGetCached(out ValidationReport? report)
    {
        var snapshot = Volatile.Read(ref _state);
        var now = DateTimeOffset.UtcNow;

        if (snapshot.Last is not null && snapshot.LoadedAt is { } loaded && now - loaded < Ttl)
        {
            report = snapshot.Last;
            return true;
        }

        if (snapshot.RetryAfter > now)
        {
            // A recent run failed (or timed out): do not spawn a 60-second
            // `flm validate` on every page activation; return whatever we have.
            report = snapshot.Last;
            return true;
        }

        report = null;
        return false;
    }

    private ValidationReport? RecordFailure(
        string reason,
        string? detail,
        Stopwatch stopwatch,
        bool force)
    {
        logger.LogWarning(
            "NPU validation failed after {Ms} ms: {Reason} {Detail}",
            stopwatch.ElapsedMilliseconds, reason, detail);

        var previous = Volatile.Read(ref _state);
        var failed = previous with { RetryAfter = DateTimeOffset.UtcNow + FailureBackoff };
        Volatile.Write(ref _state, failed);

        // A forced check must never masquerade an old report as a fresh result.
        return force ? null : previous.Last;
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
                Platform = root.TryGetProperty("npu_platform", out var platform) && platform.ValueKind == System.Text.Json.JsonValueKind.String
                    ? platform.GetString()
                    : null,
                HostPlatform = root.TryGetProperty("platform", out var host) && host.ValueKind == System.Text.Json.JsonValueKind.String
                    ? host.GetString()
                    : null,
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

    private static string Trim(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var trimmed = text.Trim().ReplaceLineEndings(" ");
        return trimmed.Length <= 200 ? trimmed : trimmed[..200] + "…";
    }
}
