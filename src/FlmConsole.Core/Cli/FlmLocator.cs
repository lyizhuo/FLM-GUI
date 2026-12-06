using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace FlmConsole.Core.Cli;

/// <summary>
/// Locates the <c>flm</c> executable.
/// </summary>
public interface IFlmLocator
{
    /// <summary>Full path to the executable when found.</summary>
    string? ExecutablePath { get; }

    /// <summary>True when an executable was located and exists on disk.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Re-runs discovery. Call after installing or updating FLM.
    /// </summary>
    string? Refresh();
}

/// <summary>
/// Finds <c>flm.exe</c> the way the installer and a manual install lay it out:
/// the per-user install, the machine-wide install, then <c>PATH</c>.
/// </summary>
/// <remarks>
/// Discovery is lazy: the first access performs the search, so a caller that
/// forgets to call <see cref="Refresh"/> still gets a working locator.
/// </remarks>
public sealed class FlmLocator(ILogger<FlmLocator> logger) : IFlmLocator
{
    private const string ExecutableName = "flm.exe";

    private string? _path;
    private bool _discovered;

    public string? ExecutablePath
    {
        get
        {
            EnsureDiscovered();
            return _path;
        }
    }

    public bool IsAvailable => ExecutablePath is not null;

    public string? Refresh()
    {
        _discovered = false;
        _path = null;
        EnsureDiscovered();
        return _path;
    }

    private void EnsureDiscovered()
    {
        if (_discovered)
        {
            return;
        }

        _discovered = true;
        _path = Discover();

        if (_path is null)
        {
            logger.LogWarning("flm.exe not found; CLI features are unavailable");
        }
        else
        {
            logger.LogInformation("Using flm at {Path}", _path);
        }
    }

    private string? Discover()
    {
        foreach (var candidate in EnumerateCandidates())
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateCandidates()
    {
        // Fast path: an explicit override for testing or a portable install.
        var overridePath = Environment.GetEnvironmentVariable("FLM_EXE_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            yield return overridePath;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            yield return Path.Combine(localAppData, "Programs", "flm", ExecutableName);
            yield return Path.Combine(localAppData, "flm", ExecutableName);
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(programFiles))
        {
            yield return Path.Combine(programFiles, "flm", ExecutableName);
        }

        foreach (var onPath in EnumeratePathCandidates())
        {
            yield return onPath;
        }
    }

    private static IEnumerable<string> EnumeratePathCandidates()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            yield break;
        }

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate;
            try
            {
                candidate = Path.Combine(dir, ExecutableName);
            }
            catch (ArgumentException)
            {
                // Malformed PATH entry (invalid characters); skip it.
                continue;
            }

            yield return candidate;
        }
    }
}
