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
/// How a download ended. Separates a user cancellation from a real failure so
/// the view model can report them differently.
/// </summary>
public enum DownloadOutcome
{
    Completed,
    Failed,
    Cancelled,
}

/// <summary>
/// Starts and tracks model downloads.
/// </summary>
public interface IModelDownloadService
{
    /// <summary>
    /// Snapshot of the downloads in flight, keyed by tag. Safe to read from any
    /// thread; the returned dictionary is a copy.
    /// </summary>
    IReadOnlyDictionary<string, DownloadProgress> Active { get; }

    event EventHandler<DownloadProgress>? ProgressChanged;

    /// <summary>
    /// Downloads a model. Progress arrives through <see cref="ProgressChanged"/>;
    /// the task completes when the pull succeeds, fails, or is cancelled.
    /// Returns <see cref="DownloadOutcome.Failed"/> without starting a second
    /// process when the same tag is already downloading.
    /// </summary>
    Task<DownloadOutcome> DownloadAsync(
        string tag,
        bool useModelScope = false,
        bool force = false,
        CancellationToken cancellationToken = default);

    /// <summary>Removes an installed model. Returns false when flm rejected it.</summary>
    Task<bool> RemoveAsync(string tag, CancellationToken cancellationToken = default);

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
    private readonly object _sync = new();
    private readonly object _publishGate = new();
    private readonly Dictionary<string, DownloadAttempt> _attempts = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, DownloadProgress> Active
    {
        get
        {
            lock (_sync)
            {
                return _attempts.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value.Progress,
                    StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    public event EventHandler<DownloadProgress>? ProgressChanged;

    public async Task<DownloadOutcome> DownloadAsync(
        string tag,
        bool useModelScope = false,
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);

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
        var attempt = new DownloadAttempt(tag, cts);

        // 原子占位：检查与登记在同一把锁里，防止同一 tag 双开 flm pull。
        lock (_sync)
        {
            if (!_attempts.TryAdd(tag, attempt))
            {
                logger.LogDebug("{Tag} is already downloading", tag);
                cts.Dispose();
                return DownloadOutcome.Failed;
            }
        }

        Publish(attempt, new DownloadProgress { Tag = tag, State = DownloadState.Preparing });

        IFlmProcess? process = null;
        try
        {
            var started = cli.Start(args);
            process = started;
            started.Output += (_, line) => HandleLine(attempt, line);

            using var registration = cts.Token.Register(() =>
            {
                // 取消 token 只负责温和停止子进程；终态由下面的等待流程统一发布。
                _ = StopForCancellationAsync(started);
            });

            // WaitForExitAsync 会等输出排空后才完成，因此终态发布时所有进度
            // 回调都已结束，之后也不可能再有 ProgressChanged。
            var exitCode = await started.WaitForExitAsync().ConfigureAwait(false);

            if (cts.IsCancellationRequested)
            {
                Publish(
                    attempt,
                    new DownloadProgress
                    {
                        Tag = tag,
                        State = DownloadState.Cancelled,
                        Message = "已取消",
                    },
                    terminal: true);
                return DownloadOutcome.Cancelled;
            }

            if (exitCode == 0)
            {
                Publish(
                    attempt,
                    new DownloadProgress
                    {
                        Tag = tag,
                        State = DownloadState.Completed,
                        Percent = 100,
                        Message = "下载完成",
                    },
                    terminal: true);
                return DownloadOutcome.Completed;
            }

            Publish(
                attempt,
                new DownloadProgress
                {
                    Tag = tag,
                    State = DownloadState.Failed,
                    Message = $"下载失败（代码 {exitCode}）",
                },
                terminal: true);
            return DownloadOutcome.Failed;
        }
        catch (Exception ex)
        {
            var cancelled = cts.IsCancellationRequested;
            logger.LogError(ex, "Pull failed for {Tag}", tag);
            Publish(
                attempt,
                new DownloadProgress
                {
                    Tag = tag,
                    State = cancelled ? DownloadState.Cancelled : DownloadState.Failed,
                    Message = cancelled ? "已取消" : ex.Message,
                },
                terminal: true);
            return cancelled ? DownloadOutcome.Cancelled : DownloadOutcome.Failed;
        }
        finally
        {
            if (process is not null)
            {
                try
                {
                    await process.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Error while disposing pull process for {Tag}", tag);
                }
            }

            // 只清自己这次占用的条目，绝不能删掉同 tag 的新一轮下载。
            lock (_sync)
            {
                if (_attempts.TryGetValue(tag, out var current) && ReferenceEquals(current, attempt))
                {
                    _attempts.Remove(tag);
                }
            }

            cts.Dispose();
        }
    }

    private async Task StopForCancellationAsync(IFlmProcess process)
    {
        try
        {
            await process.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Error while stopping pull process {Id}", process.Id);
        }
    }

    private void HandleLine(DownloadAttempt attempt, FlmOutputLine line)
    {
        var text = line.Text;

        var match = ProgressPattern().Match(text);
        if (match.Success &&
            double.TryParse(match.Groups["pct"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
        {
            var mbDone = double.TryParse(match.Groups["done"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
            var mbTotal = double.TryParse(match.Groups["total"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : 0;

            Publish(attempt, new DownloadProgress
            {
                Tag = attempt.Tag,
                Percent = Math.Clamp(pct, 0, 100),
                BytesDownloaded = (long)(mbDone * 1024 * 1024),
                BytesTotal = (long)(mbTotal * 1024 * 1024),
                State = DownloadState.Downloading,
            });
            return;
        }

        if (text.Contains("Hash", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Checking", StringComparison.OrdinalIgnoreCase))
        {
            Publish(attempt, new DownloadProgress
            {
                Tag = attempt.Tag,
                State = DownloadState.Verifying,
                Message = "校验哈希…",
            });
            return;
        }

        if (text.Contains("Downloading", StringComparison.OrdinalIgnoreCase))
        {
            Publish(attempt, new DownloadProgress
            {
                Tag = attempt.Tag,
                State = DownloadState.Downloading,
                Message = text,
            });
        }
    }

    /// <summary>
    /// Publishes a progress update in order. All state checks, the terminal flag
    /// and the event invocation are serialized so a late output line can never
    /// be published after (or write into <c>_attempts</c> after) the terminal
    /// state.
    /// </summary>
    private bool Publish(DownloadAttempt attempt, DownloadProgress progress, bool terminal = false)
    {
        lock (_publishGate)
        {
            lock (_sync)
            {
                if (attempt.Terminal)
                {
                    return false;
                }

                if (!_attempts.TryGetValue(attempt.Tag, out var current) || !ReferenceEquals(current, attempt))
                {
                    return false;
                }

                if (terminal)
                {
                    attempt.Terminal = true;
                }

                attempt.Progress = progress;
            }

            try
            {
                ProgressChanged?.Invoke(this, progress);
            }
            catch (Exception ex)
            {
                // 订阅者抛异常不能让终态/清理流程中断。
                logger.LogError(ex, "Download progress handler failed for {Tag}", attempt.Tag);
            }

            return true;
        }
    }

    public async Task<bool> RemoveAsync(string tag, CancellationToken cancellationToken = default)
    {
        var result = await cli.RunAsync(["remove", tag], TimeSpan.FromMinutes(2), cancellationToken)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            logger.LogWarning(
                "flm remove {Tag} failed with {Code}: {Error}",
                tag,
                result.ExitCode,
                result.StandardError);
        }

        return result.Succeeded;
    }

    public async Task<bool> CheckAsync(string tag, CancellationToken cancellationToken = default)
    {
        var result = await cli.RunAsync(["check", tag], TimeSpan.FromMinutes(30), cancellationToken)
            .ConfigureAwait(false);
        return result.Succeeded;
    }

    public void Cancel(string tag)
    {
        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _attempts.TryGetValue(tag, out var attempt) ? attempt.Cancellation : null;
        }

        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 下载刚好结束并释放了 CTS，属于正常竞态。
        }
    }

    [GeneratedRegex(@"Downloading:\s*(?<pct>[\d.]+)%\s*\((?<done>[\d.]+)MB\s*/\s*(?<total>[\d.]+)MB\)")]
    private static partial Regex ProgressPattern();

    private sealed class DownloadAttempt(string tag, CancellationTokenSource cancellation)
    {
        public string Tag { get; } = tag;

        public CancellationTokenSource Cancellation { get; } = cancellation;

        public DownloadProgress Progress { get; set; } = new()
        {
            Tag = tag,
            State = DownloadState.Preparing,
        };

        /// <summary>Set once the terminal progress has been published; guarded by the service lock.</summary>
        public bool Terminal { get; set; }
    }
}
