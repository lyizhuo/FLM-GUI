using System.Diagnostics;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Models;
using Microsoft.Extensions.Logging;

namespace FlmConsole.App.Services;

/// <summary>
/// Loads the model catalogue once and shares it with every page.
/// </summary>
/// <remarks>
/// <c>flm list --json</c> spawns a process and takes seconds. Each page used to
/// run it on first activation, so the first visit to the model library, the ASR
/// page, the server page and the chat page each froze the UI for a few seconds.
/// A single cached result, refreshed on demand, makes navigation instant.
/// </remarks>
public interface IModelCatalog
{
    /// <summary>The current catalogue; empty until the first load.</summary>
    IReadOnlyList<FlmModel> Models { get; }

    /// <summary>Only the packages installed on disk.</summary>
    IReadOnlyList<FlmModel> Installed { get; }

    /// <summary>When the data was last read.</summary>
    DateTimeOffset? LoadedAt { get; }

    /// <summary>
    /// Why the most recent load failed, or null when the catalogue is healthy.
    /// A failed refresh keeps the previous models in <see cref="Models"/>.
    /// </summary>
    string? LastError => null;

    /// <summary>Raised after the catalogue is replaced.</summary>
    event EventHandler? Changed;

    /// <summary>
    /// Returns the catalogue, loading it on first use or when
    /// <paramref name="forceReload"/> is set. Concurrent callers share one load.
    /// </summary>
    Task<IReadOnlyList<FlmModel>> GetAsync(bool forceReload = false, CancellationToken cancellationToken = default);
}

public sealed class ModelCatalog(IFlmCli cli, ILogger<ModelCatalog> logger) : IModelCatalog
{
    /// <summary>How long a failed load suppresses further non-forced attempts.</summary>
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(10);

    private sealed record CatalogState(
        IReadOnlyList<FlmModel> Models,
        DateTimeOffset? LoadedAt,
        string? LastError,
        DateTimeOffset RetryAfter);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private CatalogState _state = new([], null, null, DateTimeOffset.MinValue);

    public IReadOnlyList<FlmModel> Models => Volatile.Read(ref _state).Models;

    public IReadOnlyList<FlmModel> Installed =>
        Volatile.Read(ref _state).Models.Where(m => m.IsInstalled).ToList();

    public DateTimeOffset? LoadedAt => Volatile.Read(ref _state).LoadedAt;

    public string? LastError => Volatile.Read(ref _state).LastError;

    public event EventHandler? Changed;

    public async Task<IReadOnlyList<FlmModel>> GetAsync(
        bool forceReload = false,
        CancellationToken cancellationToken = default)
    {
        if (!forceReload && TryGetCached(out var cached))
        {
            return cached;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another caller may have loaded (or failed) while this one waited.
            // A forced reload always runs: the user explicitly asked for a
            // fresh `flm list`, so a just-finished load must not satisfy it.
            if (!forceReload && TryGetCached(out cached))
            {
                return cached;
            }

            var stopwatch = Stopwatch.StartNew();
            try
            {
                var result = await cli.RunAsync(
                    ["list", "--json", "--filter", "all"],
                    TimeSpan.FromMinutes(2),
                    cancellationToken).ConfigureAwait(false);

                if (!result.Succeeded)
                {
                    var detail = Trim(result.StandardError);
                    var reason = detail.Length > 0
                        ? $"flm list 失败（退出码 {result.ExitCode}）：{detail}"
                        : $"flm list 失败（退出码 {result.ExitCode}）";
                    return RecordFailure(reason, result.StandardError, stopwatch);
                }

                if (!FlmModelParser.TryParseList(result.StandardOutput, out var parsed))
                {
                    return RecordFailure("flm list 返回了无法解析的输出", result.StandardOutput, stopwatch);
                }

                var state = new CatalogState(parsed, DateTimeOffset.Now, null, DateTimeOffset.MinValue);
                Volatile.Write(ref _state, state);
                logger.LogInformation("Catalogue loaded: {Count} models in {Ms} ms",
                    parsed.Count, stopwatch.ElapsedMilliseconds);

                Changed?.Invoke(this, EventArgs.Empty);
                return parsed;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The caller cancelled (navigated away, shutdown): never pretend
                // the load succeeded, so its catch (OperationCanceledException)
                // still works.
                throw;
            }
            catch (TimeoutException ex)
            {
                return RecordFailure($"flm list 超时：{ex.Message}", ex.ToString(), stopwatch);
            }
            catch (OperationCanceledException ex)
            {
                // Internal timeout (FlmCli links the timeout into its token).
                return RecordFailure($"flm list 超时：{ex.Message}", ex.ToString(), stopwatch);
            }
            catch (Exception ex)
            {
                return RecordFailure($"flm list 出错：{ex.Message}", ex.ToString(), stopwatch);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool TryGetCached(out IReadOnlyList<FlmModel> models)
    {
        var snapshot = Volatile.Read(ref _state);
        var now = DateTimeOffset.UtcNow;

        if (snapshot.LoadedAt is not null && snapshot.RetryAfter <= now)
        {
            models = snapshot.Models;
            return true;
        }

        if (snapshot.LastError is not null && snapshot.RetryAfter > now)
        {
            // Recently failed: keep returning the last good list (possibly
            // empty) instead of spawning `flm list` on every page activation.
            models = snapshot.Models;
            return true;
        }

        models = [];
        return false;
    }

    private IReadOnlyList<FlmModel> RecordFailure(string reason, string? detail, Stopwatch stopwatch)
    {
        logger.LogWarning(
            "Catalogue load failed after {Ms} ms: {Reason} {Detail}",
            stopwatch.ElapsedMilliseconds, reason, detail);

        var previous = Volatile.Read(ref _state);
        var failed = previous with
        {
            LastError = reason,
            RetryAfter = DateTimeOffset.UtcNow + FailureBackoff,
        };
        Volatile.Write(ref _state, failed);
        return failed.Models;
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
