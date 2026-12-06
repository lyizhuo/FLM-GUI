using System.Globalization;
using System.Text.RegularExpressions;
using FlmConsole.Core.Cli;
using Microsoft.Extensions.Logging;

namespace FlmConsole.Core.Catalog;

/// <summary>
/// Progress of one <c>flm pull</c>.
/// </summary>
public sealed record DownloadProgress
{
    public required string Tag { get; init; }

    /// <summary>0–100, or null while the total size is unknown.</summary>
    public double? Percent { get; init; }

    public long? BytesDownloaded { get; init; }

    public long? BytesTotal { get; init; }

    /// <summary>The file currently being fetched, when the log names one.</summary>
    public string? CurrentFile { get; init; }

    public DownloadState State { get; init; } = DownloadState.Preparing;

    public string? Message { get; init; }
}

public enum DownloadState
{
    Preparing,
    Downloading,
    Verifying,
    Completed,
    Failed,
    Cancelled,
}

/// <summary>
/// Starts and tracks model downloads.
/// </summary>
public interface IModelDownloadService
{
    /// <summary>Downloads in flight, keyed by tag.</summary>
    IReadOnlyDictionary<string, DownloadProgress> Active { get; }

    event EventHandler<DownloadProgress>? ProgressChanged;

    /// <summary>
    /// Downloads a model. Progress arrives through <see cref="ProgressChanged"/>;
    /// the task completes when the pull succeeds or fails.
    /// </summary>
    Task<bool> DownloadAsync(
        string tag,
        bool useModelScope = false,
        bool force = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Estimates what a pull would fetch, via <c>flm pull --dry-run</c>.
    /// Returns the total size in bytes when the server could determine it.
    /// </summary>
    Task<long?> EstimateAsync(string tag, CancellationToken cancellationToken = default);

    Task RemoveAsync(string tag, CancellationToken cancellationToken = default);

    Task<bool> CheckAsync(string tag, CancellationToken cancellationToken = default);

    void Cancel(string tag);
}

/// <summary>
/// Drives <c>flm pull</c> and translates its stdout into
/// <see cref="DownloadProgress"/> updates.
/// </summary>
public sealed partial class ModelDownloadService(
    IFlmCli cli,
    ILogger<ModelDownloadService> logger) : IModelDownloadService
{
    private readonly Dictionary<string, DownloadProgress> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CancellationTokenSource> _cancellations = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, DownloadProgress> Active => _active;

    public event EventHandler<DownloadProgress>? ProgressChanged;

    public async Task<bool> DownloadAsync(
        string tag,
        bool useModelScope = false,
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        if (_active.ContainsKey(tag))
        {
            logger.LogDebug("{Tag} is already downloading", tag);
            return false;
        }

        var args = new List<string> { "pull", tag };
        if (useModelScope)
        {
            args.Add("--modelscope");
        }

        if (force)
        {
            args.Add("--force");
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancellations[tag] = cts;
        Publish(new DownloadProgress { Tag = tag, State = DownloadState.Preparing });

        try
        {
            var process = cli.Start(args);
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            process.Output += (_, line) => HandleLine(tag, line);
            process.Exited += (_, code) =>
            {
                var state = cts.IsCancellationRequested
                    ? DownloadState.Cancelled
                    : code == 0 ? DownloadState.Completed : DownloadState.Failed;

                Publish(new DownloadProgress
                {
                    Tag = tag,
                    State = state,
                    Percent = code == 0 ? 100 : null,
                    Message = code == 0 ? "下载完成" : $"下载失败（代码 {code}）",
                });

                completed.TrySetResult(code == 0);
            };

            await using (process.ConfigureAwait(false))
            using (cts.Token.Register(() =>
                   {
                       // Cancelling the token kills the child; the exit handler
                       // still publishes the terminal state.
                       _ = process.StopAsync();
                   }))
            {
                var success = await completed.Task.ConfigureAwait(false);
                return success && !cts.IsCancellationRequested;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Pull failed for {Tag}", tag);
            Publish(new DownloadProgress
            {
                Tag = tag,
                State = DownloadState.Failed,
                Message = ex.Message,
            });
            return false;
        }
        finally
        {
            _cancellations.Remove(tag);
            _active.Remove(tag);
            cts.Dispose();
        }
    }

    private void HandleLine(string tag, FlmOutputLine line)
    {
        var text = line.Text;

        var match = ProgressPattern().Match(text);
        if (match.Success &&
            double.TryParse(match.Groups["pct"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
        {
            var mbDone = double.TryParse(match.Groups["done"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
            var mbTotal = double.TryParse(match.Groups["total"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : 0;

            var current = _active.TryGetValue(tag, out var existing) ? existing : null;
            Publish(new DownloadProgress
            {
                Tag = tag,
                Percent = Math.Clamp(pct, 0, 100),
                BytesDownloaded = (long)(mbDone * 1024 * 1024),
                BytesTotal = (long)(mbTotal * 1024 * 1024),
                State = DownloadState.Downloading,
                CurrentFile = current?.CurrentFile,
            });
            return;
        }

        if (text.Contains("Hash", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Checking", StringComparison.OrdinalIgnoreCase))
        {
            Publish(new DownloadProgress
            {
                Tag = tag,
                State = DownloadState.Verifying,
                Message = "校验哈希…",
            });
            return;
        }

        if (text.Contains("Downloading", StringComparison.OrdinalIgnoreCase))
        {
            Publish(new DownloadProgress
            {
                Tag = tag,
                State = DownloadState.Downloading,
                Message = text,
            });
        }
    }

    private void Publish(DownloadProgress progress)
    {
        _active[progress.Tag] = progress;
        ProgressChanged?.Invoke(this, progress);
    }

    public async Task<long?> EstimateAsync(string tag, CancellationToken cancellationToken = default)
    {
        var result = await cli.RunAsync(["pull", tag, "--dry-run"], TimeSpan.FromMinutes(10), cancellationToken)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            return null;
        }

        // The preview prints "Total: 3.2 GiB (3435973836 bytes)" style output.
        var match = TotalBytesPattern().Match(result.StandardOutput);
        if (match.Success &&
            long.TryParse(match.Groups["bytes"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes))
        {
            return bytes;
        }

        return null;
    }

    public async Task RemoveAsync(string tag, CancellationToken cancellationToken = default)
    {
        await cli.RunAsync(["remove", tag], TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> CheckAsync(string tag, CancellationToken cancellationToken = default)
    {
        var result = await cli.RunAsync(["check", tag], TimeSpan.FromMinutes(30), cancellationToken).ConfigureAwait(false);
        return result.Succeeded;
    }

    public void Cancel(string tag)
    {
        if (_cancellations.TryGetValue(tag, out var cts))
        {
            cts.Cancel();
        }
    }

    [GeneratedRegex(@"Downloading:\s*(?<pct>[\d.]+)%\s*\((?<done>[\d.]+)MB\s*/\s*(?<total>[\d.]+)MB\)")]
    private static partial Regex ProgressPattern();

    [GeneratedRegex(@"(?<bytes>\d+)\s*bytes", RegexOptions.IgnoreCase)]
    private static partial Regex TotalBytesPattern();
}
