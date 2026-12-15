using System.IO;
using System.Text;
using Microsoft.Extensions.Logging;

namespace FlmConsole.App.Services;

/// <summary>
/// The file the app logs to. A bug report can point at one path instead of
/// asking for a debugger session.
/// </summary>
public static class AppLog
{
    public static string Directory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FlmConsole",
        "logs");

    public static string FilePath => Path.Combine(Directory, "flm-console.log");
}

/// <summary>
/// Appends log lines to <see cref="AppLog.FilePath"/>, rotating at 5 MB.
/// Information and above only: debug chatter from the two-second poll would
/// bury the lines that matter.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private const long MaxBytes = 5 * 1024 * 1024;

    private readonly object _gate = new();

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
    }

    internal void Write(LogLevel level, string category, string message, Exception? exception)
    {
        var line = new StringBuilder()
            .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
            .Append(" [")
            .Append(Abbreviation(level))
            .Append("] ")
            .Append(category)
            .Append(": ")
            .Append(message);

        if (exception is not null)
        {
            line.AppendLine().Append(exception);
        }

        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(AppLog.Directory);

                // Rotation is best-effort and must not stop new lines: a reader
                // holding flm-console.1.log open would make File.Move fail, and
                // the log would then stop growing forever while it stays above
                // the limit.
                try
                {
                    var file = new FileInfo(AppLog.FilePath);
                    if (file.Exists && file.Length > MaxBytes)
                    {
                        File.Move(AppLog.FilePath, Path.Combine(AppLog.Directory, "flm-console.1.log"), overwrite: true);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Keep appending to the current file until rotation can run.
                }

                File.AppendAllText(AppLog.FilePath, line.ToString() + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Logging must never take the app down.
            }
        }
    }

    private static string Abbreviation(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "???",
    };
}

internal sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
{
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        provider.Write(logLevel, category, formatter(state, exception), exception);
    }
}
