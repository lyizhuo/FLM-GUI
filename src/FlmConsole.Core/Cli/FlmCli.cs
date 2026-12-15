using System.ComponentModel;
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
    /// Throws <see cref="TimeoutException"/> when <c>timeout</c> elapses and
    /// <see cref="OperationCanceledException"/> when the caller cancels.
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

    /// <summary>
    /// Raised once when the process exits, after all <see cref="Output"/>
    /// callbacks have completed.
    /// </summary>
    event EventHandler<int>? Exited;

    /// <summary>
    /// Completes once the process has exited and its buffered output has been
    /// delivered.
    /// </summary>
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
        cancellationToken.ThrowIfCancellationRequested();

        var exe = locator.ExecutablePath
            ?? throw new InvalidOperationException("找不到 flm.exe，请先安装 FastFlowLM。");

        // 短命令不应保持 stdin 重定向打开：任何等待输入的子命令都会挂到超时。
        var psi = BuildStartInfo(exe, arguments, redirectInput: false);

        using var process = new Process { StartInfo = psi };
        logger.LogDebug("Running: {Exe} {Args}", exe, string.Join(' ', arguments));

        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("无法启动 flm 进程。");
            }
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"无法启动 flm 进程：{ex.Message}", ex);
        }

        // 两条管道必须并发读取，否则子进程写满另一条管道时会互相死锁。
        // 不传取消 token：进程被杀后管道自然到达 EOF，读取任务才能可靠收尾。
        var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var timeoutCts = timeout is { } t
            ? new CancellationTokenSource(t < TimeSpan.Zero ? TimeSpan.Zero : t)
            : null;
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
            await DrainReadsAsync(stdoutTask, stderrTask).ConfigureAwait(false);

            // 调用方取消优先于内部超时：两者同时发生时仍按取消上报。
            if (cancellationToken.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (timeoutCts is { IsCancellationRequested: true })
            {
                throw new TimeoutException($"flm 命令超过 {timeout} 未结束，已终止进程。");
            }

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

        var psi = BuildStartInfo(exe, arguments, redirectInput: true);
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

    private static ProcessStartInfo BuildStartInfo(string exe, IReadOnlyList<string> arguments, bool redirectInput)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = redirectInput,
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
        catch (Win32Exception)
        {
            // Cannot kill (permissions); nothing more to do.
        }
    }

    /// <summary>
    /// Waits (bounded) for the stdout/stderr readers after the child was killed,
    /// both to observe any fault and so a grandchild that inherited the pipe
    /// handle cannot keep the caller waiting forever.
    /// </summary>
    private static async Task DrainReadsAsync(Task<string> stdoutTask, Task<string> stderrTask)
    {
        var reads = Task.WhenAll(stdoutTask, stderrTask);
        try
        {
            await reads.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 管道可能仍被孙进程持有；挂一个观察器，避免它将来 fault 时无人观察。
            _ = reads.ContinueWith(static task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
        catch (Exception)
        {
            // 进程被杀后读取任务可能因管道关闭/对象释放而失败，在这里已被观察。
        }
    }
}

internal sealed class FlmProcess : IFlmProcess
{
    /// <summary>After exit, how long to wait for buffered pipe output to drain.</summary>
    private static readonly TimeSpan OutputDrainTimeout = TimeSpan.FromSeconds(1);

    private readonly Process _process;
    private readonly ILogger _logger;
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _outputClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _errorClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;

    public FlmProcess(ProcessStartInfo psi, ILogger logger)
    {
        _logger = logger;
        _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _process.OutputDataReceived += OnOutputData;
        _process.ErrorDataReceived += OnErrorData;
        _process.Exited += OnExited;

        bool started;
        try
        {
            started = _process.Start();
        }
        catch (Win32Exception ex)
        {
            _process.Dispose();
            throw new InvalidOperationException($"无法启动 flm 进程：{ex.Message}", ex);
        }

        if (!started)
        {
            _process.Dispose();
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

    public int ExitCode => HasExited ? GetExitCode() : -1;

    public event EventHandler<FlmOutputLine>? Output;

    public event EventHandler<int>? Exited;

    public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default) =>
        _exited.Task.WaitAsync(cancellationToken);

    private void OnOutputData(object sender, DataReceivedEventArgs e)
    {
        // e.Data == null 是 Process 的约定：stdout 已到 EOF。
        if (e.Data is null)
        {
            _outputClosed.TrySetResult();
            return;
        }

        foreach (var line in AnsiLineSplitter.Split(e.Data))
        {
            RaiseOutput(line);
        }
    }

    private void OnErrorData(object sender, DataReceivedEventArgs e)
    {
        if (e.Data is null)
        {
            _errorClosed.TrySetResult();
            return;
        }

        foreach (var line in AnsiLineSplitter.Split(e.Data))
        {
            RaiseOutput(line);
        }
    }

    private void RaiseOutput(FlmOutputLine line)
    {
        try
        {
            Output?.Invoke(this, line);
        }
        catch (Exception ex)
        {
            // 订阅者在后台读取线程上抛异常会直接终止进程；记录后继续。
            _logger.LogError(ex, "flm output handler failed for process {Id}", Id);
        }
    }

    private void OnExited(object? sender, EventArgs e)
    {
        // Process 的 Exited 可能早于管道里的最后几行输出：异步读取线程还在投递。
        // 有界等待两个流都到 EOF，保证所有 Output 回调先于 Exited 完成；上限 1s，
        // 因为继承了管道句柄的子进程可能永远不关管道。
        if (!Task.WhenAll(_outputClosed.Task, _errorClosed.Task).Wait(OutputDrainTimeout))
        {
            _logger.LogDebug("flm process {Id} exited with output still buffered", Id);
        }

        var code = GetExitCode();
        _logger.LogInformation("flm process {Id} exited with {Code}", Id, code);
        _exited.TrySetResult(code);

        try
        {
            Exited?.Invoke(this, code);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "flm exit handler failed for process {Id}", Id);
        }
    }

    private int GetExitCode()
    {
        try
        {
            return _process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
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
            // flm serve 的交互循环认 "/bye"；关闭 stdin（EOF）也能让只读 stdin
            // 的进程退出。两者都试，优先温和方式。关掉 stdin 后不能再写。
            await _process.StandardInput.WriteLineAsync("/bye").ConfigureAwait(false);
            await _process.StandardInput.FlushAsync().ConfigureAwait(false);
            _process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            // stdin 已关闭或进程已退出，继续走等待/强杀。
        }

        try
        {
            await _exited.Task.WaitAsync(grace).ConfigureAwait(false);
            return;
        }
        catch (TimeoutException)
        {
            // 进程不响应 "/bye"/EOF，强杀。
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
        catch (TimeoutException)
        {
            // OnExited 迟迟没跑：不再阻塞调用方（DisposeAsync 也不能在这里卡住）。
            _logger.LogWarning("flm process {Id} did not report exit after being killed", Id);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or Win32Exception)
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

        try
        {
            // 必须先 StopAsync 再退订：OnExited 是完成 _exited 的唯一路径，
            // 先退订会让 StopAsync 永远等不到退出并拖到超时。
            await StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error while stopping flm process {Id}", Id);
        }
        finally
        {
            try
            {
                _process.OutputDataReceived -= OnOutputData;
                _process.ErrorDataReceived -= OnErrorData;
                _process.Exited -= OnExited;
                _process.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error while disposing flm process");
            }
        }
    }
}
