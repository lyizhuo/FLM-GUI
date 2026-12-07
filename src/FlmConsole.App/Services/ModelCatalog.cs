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
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<FlmModel> _models = [];
    private DateTimeOffset? _loadedAt;

    public IReadOnlyList<FlmModel> Models => _models;

    public IReadOnlyList<FlmModel> Installed =>
        _models.Where(m => m.IsInstalled).ToList();

    public DateTimeOffset? LoadedAt => _loadedAt;

    public event EventHandler? Changed;

    public async Task<IReadOnlyList<FlmModel>> GetAsync(
        bool forceReload = false,
        CancellationToken cancellationToken = default)
    {
        if (!forceReload && _loadedAt is not null)
        {
            return _models;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another caller may have loaded while this one waited.
            if (_loadedAt is not null && !forceReload)
            {
                return _models;
            }

            var stopwatch = Stopwatch.StartNew();
            var result = await cli.RunAsync(
                ["list", "--json", "--filter", "all"],
                TimeSpan.FromMinutes(2),
                cancellationToken).ConfigureAwait(false);

            if (!result.Succeeded)
            {
                logger.LogWarning("flm list failed: {Error}", result.StandardError);
                return _models;
            }

            var parsed = FlmModelParser.ParseList(result.StandardOutput);
            if (parsed.Count == 0)
            {
                return _models;
            }

            _models = parsed;
            _loadedAt = DateTimeOffset.Now;
            logger.LogInformation("Catalogue loaded: {Count} models in {Ms} ms",
                parsed.Count, stopwatch.ElapsedMilliseconds);

            Changed?.Invoke(this, EventArgs.Empty);
            return _models;
        }
        catch (OperationCanceledException)
        {
            return _models;
        }
        finally
        {
            _gate.Release();
        }
    }
}
