using System.IO;

namespace FlmConsole.App.Services;

/// <summary>
/// Locates, measures and clears the files written while converting audio.
/// </summary>
/// <remarks>
/// The converter writes one 16 kHz WAV per request and deletes it when the
/// request ends. Files left behind by a crash are swept on the next conversion;
/// a user who turns on "keep" gets seven days and a manual clear button in the
/// storage page.
/// </remarks>
public static class AudioConversionFiles
{
    public const string DefaultFolderName = "FlmConsole";
    public const string DefaultSubfolderName = "audio";

    /// <summary>Retention for files kept on purpose.</summary>
    public static readonly TimeSpan KeepRetention = TimeSpan.FromDays(7);

    /// <summary>Retention for leftovers from a crash.</summary>
    public static readonly TimeSpan SweepRetention = TimeSpan.FromDays(1);

    public static string DefaultDirectory =>
        Path.Combine(Path.GetTempPath(), DefaultFolderName, DefaultSubfolderName);

    /// <summary>The configured directory, or the default when none is set.</summary>
    public static string Resolve(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? DefaultDirectory : configured.Trim();

    /// <summary>Counts conversion files and their total size.</summary>
    public static (int Count, long Bytes) Measure(string? configured)
    {
        var directory = Resolve(configured);
        if (!Directory.Exists(directory))
        {
            return (0, 0);
        }

        try
        {
            var count = 0;
            long bytes = 0;
            foreach (var file in EnumerateConversionFiles(directory))
            {
                count++;
                try
                {
                    bytes += new FileInfo(file).Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            return (count, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (0, 0);
        }
    }

    /// <summary>Deletes every conversion file in the directory; returns how many.</summary>
    public static int Clear(string? configured)
    {
        var directory = Resolve(configured);
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        var removed = 0;
        try
        {
            foreach (var file in EnumerateConversionFiles(directory))
            {
                try
                {
                    File.Delete(file);
                    removed++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return removed;
    }

    /// <summary>Best-effort deletion; a locked file is left alone.</summary>
    public static bool TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A player or another instance may still hold it.
        }

        return false;
    }

    /// <summary>Removes leftovers from a crash; conversions are far newer.</summary>
    public static void TryDeleteStale(string directory, TimeSpan age)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        try
        {
            var cutoff = DateTime.UtcNow - age;
            foreach (var file in EnumerateConversionFiles(directory))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff)
                    {
                        TryDelete(file);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cleanup is opportunistic.
        }
    }

    private static IEnumerable<string> EnumerateConversionFiles(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*.wav"))
        {
            yield return file;
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*.part"))
        {
            yield return file;
        }
    }
}
