using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace FlmConsole.Core.Cli;

public sealed record FlmProcessResult(int ExitCode, string StandardOutput, string StandardError)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// A single line of output from a long-running FLM command.
/// </summary>
/// <param name="Text">The line with ANSI escapes removed and whitespace trimmed.</param>
/// <param name="IsProgress">
/// True when the line came from a carriage-return progress update, meaning it
/// replaces the previous progress line rather than appending a new one.
/// </param>
public sealed record FlmOutputLine(string Text, bool IsProgress);

/// <summary>
/// Runs the <c>flm</c> executable and streams its output.
/// </summary>
public interface IFlmCli
{
    /// <summary>
    /// Runs a command to completion and captures its output.
    /// </summary>
    Task<FlmProcessResult> RunAsync(
        IReadOnlyList<string> arguments,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a long-running command (serve, pull) and streams its output lines.
    /// The returned handle owns the process.
    /// </summary>
    IFlmProcess Start(
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment = null);
}

/// <summary>
/// A running FLM process whose stdout/stderr are surfaced line by line.
/// </summary>
public interface IFlmProcess : IAsyncDisposable
{
    int Id { get; }

    bool HasExited { get; }

    int ExitCode { get; }

    /// <summary>Raised for every parsed output line, on a background thread.</summary>
    event EventHandler<FlmOutputLine>? Output;

    /// <summary>Raised once when the process exits.</summary>
    event EventHandler<int>? Exited;

    Task<int> WaitForExitAsync(CancellationToken cancellationToken = default);

    /// <summary>Requests a graceful stop, then kills the tree after a grace period.</summary>
    Task StopAsync(TimeSpan? gracePeriod = null);
}

public sealed class FlmCli(IFlmLocator locator, ILogger<FlmCli> logger) : IFlmCli
{
    public async Task<FlmProcessResult> RunAsync(
        IReadOnlyList<string> arguments,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var exe = locator.ExecutablePath
            ?? throw new InvalidOperationException("找不到 flm.exe，请先安装 FastFlowLM。");

        var psi = BuildStartInfo(exe, arguments);

        using var process = new Process { StartInfo = psi };
        logger.LogDebug("Running: {Exe} {Args}", exe, string.Join(' ', arguments));

        if (!process.Start())
        {
            throw new InvalidOperationException("无法启动 flm 进程。");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        using var timeoutCts = timeout is { } t ? new CancellationTokenSource(t) : null;
        using var linked = timeoutCts is null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        logger.LogDebug("flm exited with {Code}", process.ExitCode);
        return new FlmProcessResult(process.ExitCode, stdout, stderr);
    }

    public IFlmProcess Start(
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var exe = locator.ExecutablePath
            ?? throw new InvalidOperationException("找不到 flm.exe，请先安装 FastFlowLM。");

        var psi = BuildStartInfo(exe, arguments);
        if (environment is not null)
        {
            foreach (var (key, value) in environment)
            {
                psi.Environment[key] = value;
            }
        }

        logger.LogInformation("Starting: {Exe} {Args}", exe, string.Join(' ', arguments));
        return new FlmProcess(psi, logger);
    }

    private static ProcessStartInfo BuildStartInfo(string exe, IReadOnlyList<string> arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            // flm writes UTF-8 to a pipe; without this Windows decodes as the OEM code page.
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        return psi;
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Cannot kill (permissions); nothing more to do.
        }
    }
}

internal sealed class FlmProcess : IFlmProcess
{
    private readonly Process _process;
    private readonly ILogger _logger;
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;

    public FlmProcess(ProcessStartInfo psi, ILogger logger)
    {
        _logger = logger;
        _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _process.OutputDataReceived += OnOutputData;
        _process.ErrorDataReceived += OnOutputData;
        _process.Exited += OnExited;

        if (!_process.Start())
        {
            throw new InvalidOperationException("无法启动 flm 进程。");
        }

        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public int Id => _process.Id;

    public bool HasExited
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    public int ExitCode => HasExited ? _process.ExitCode : -1;

    public event EventHandler<FlmOutputLine>? Output;

    public event EventHandler<int>? Exited;

    public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default) =>
        _exited.Task.WaitAsync(cancellationToken);

    private void OnOutputData(object sender, DataReceivedEventArgs e)
    {
        if (e.Data is null)
        {
            return;
        }

        foreach (var line in AnsiLineSplitter.Split(e.Data))
        {
            Output?.Invoke(this, line);
        }
    }

    private void OnExited(object? sender, EventArgs e)
    {
        // Bounded wait so trailing buffered output is delivered before we report exit.
        _process.WaitForExit(500);
        var code = _process.ExitCode;
        _logger.LogInformation("flm process {Id} exited with {Code}", Id, code);
        _exited.TrySetResult(code);
        Exited?.Invoke(this, code);
    }

    public async Task StopAsync(TimeSpan? gracePeriod = null)
    {
        if (HasExited)
        {
            return;
        }

        var grace = gracePeriod ?? TimeSpan.FromSeconds(5);

        try
        {
            // Ctrl+C is the documented way to stop the CLI; a closed stdin also
            // makes the interactive loop exit. Try stdin first, it is gentler.
            await _process.StandardInput.WriteLineAsync("/bye").ConfigureAwait(false);
            await _process.StandardInput.FlushAsync().ConfigureAwait(false);

            using var cts = new CancellationTokenSource(grace);
            await _exited.Task.WaitAsync(cts.Token).ConfigureAwait(false);
            return;
        }
        catch (OperationCanceledException)
        {
            // Fell through to kill.
        }
        catch (IOException)
        {
            // stdin was already closed.
        }
        catch (InvalidOperationException)
        {
            return;
        }

        try
        {
            if (!_process.HasExited)
            {
                _logger.LogWarning("flm process {Id} did not stop gracefully; killing", Id);
                _process.Kill(entireProcessTree: true);
            }

            await _exited.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            _logger.LogError(ex, "Failed to stop flm process {Id}", Id);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _process.OutputDataReceived -= OnOutputData;
        _process.ErrorDataReceived -= OnOutputData;
        _process.Exited -= OnExited;

        await StopAsync().ConfigureAwait(false);
        _process.Dispose();
    }
}
