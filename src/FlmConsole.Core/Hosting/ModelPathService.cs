using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace FlmConsole.Core.Hosting;

/// <summary>
/// Resolves and persists the FLM model directory.
/// </summary>
/// <remarks>
/// FLM reads <c>FLM_MODEL_PATH</c> first, then falls back to
/// <c>%USERPROFILE%\.flm</c> on Windows (utils.cpp:254). The GUI passes the
/// chosen value to every child process via the environment, so changing it here
/// takes effect immediately without touching the user's global environment.
/// </remarks>
public interface IModelPathService
{
    /// <summary>The directory FLM will actually use right now.</summary>
    string CurrentPath { get; }

    /// <summary>Where the value came from.</summary>
    ModelPathSource Source { get; }

    /// <summary>The path FLM uses when no override is set.</summary>
    string DefaultPath { get; }

    /// <summary>
    /// Sets a per-user <c>FLM_MODEL_PATH</c>. Returns the effective path.
    /// </summary>
    Task<string> SetPathAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>Removes the per-user override, restoring the default.</summary>
    Task ClearPathAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The environment block to hand to child processes, including any override.
    /// </summary>
    IReadOnlyDictionary<string, string> BuildChildEnvironment();
}

public enum ModelPathSource
{
    /// <summary>An explicit per-user environment variable.</summary>
    UserEnvironment,

    /// <summary>FLM's built-in default for this platform.</summary>
    Default,
}

public sealed class ModelPathService(ILogger<ModelPathService> logger) : IModelPathService
{
    private const string VariableName = "FLM_MODEL_PATH";

    /// <summary>
    /// The base directory FLM uses when no override is set.
    /// </summary>
    /// <remarks>
    /// FLM appends <c>models</c> itself: packages live under
    /// <c>%USERPROFILE%\.flm\models</c>, but the variable names the parent
    /// <c>%USERPROFILE%\.flm</c>. Verified against the real binary — pointing
    /// FLM_MODEL_PATH at the <c>models</c> folder makes <c>flm list</c> report
    /// nothing installed.
    /// </remarks>
    public string DefaultPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".flm");

    /// <summary>
    /// The folder that actually holds the model packages.
    /// </summary>
    public string PackagesDirectory => Path.Combine(CurrentPath, "models");

    public string CurrentPath
    {
        get
        {
            var fromEnv = Environment.GetEnvironmentVariable(VariableName);
            return string.IsNullOrWhiteSpace(fromEnv) ? DefaultPath : fromEnv;
        }
    }

    public ModelPathSource Source =>
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(VariableName))
            ? ModelPathSource.Default
            : ModelPathSource.UserEnvironment;

    public Task<string> SetPathAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var full = Path.GetFullPath(path);
        if (!System.IO.Directory.Exists(full))
        {
            throw new DirectoryNotFoundException($"目录不存在：{full}");
        }

        PersistForCurrentUser(full);

        // Make it visible to this process too, so BuildChildEnvironment agrees.
        Environment.SetEnvironmentVariable(VariableName, full);
        logger.LogInformation("FLM_MODEL_PATH set to {Path}", full);

        return Task.FromResult(full);
    }

    public Task ClearPathAsync(CancellationToken cancellationToken = default)
    {
        PersistForCurrentUser(null);
        Environment.SetEnvironmentVariable(VariableName, null);
        logger.LogInformation("FLM_MODEL_PATH override cleared");
        return Task.CompletedTask;
    }

    public IReadOnlyDictionary<string, string> BuildChildEnvironment()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var current = CurrentPath;

        if (Source == ModelPathSource.UserEnvironment)
        {
            env[VariableName] = current;
        }

        return env;
    }

    private static void PersistForCurrentUser(string? value)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            throw new PlatformNotSupportedException("当前版本仅支持 Windows。");
        }

        PersistWindows(value);
    }

    [SupportedOSPlatform("windows")]
    private static void PersistWindows(string? value)
    {
        // HKCU\Environment is the per-user block that Explorer broadcasts a
        // change notification for, so already-open shells can pick it up.
        using var key = Registry.CurrentUser.OpenSubKey("Environment", writable: true)
                        ?? throw new InvalidOperationException("无法打开用户环境变量注册表项。");

        if (value is null)
        {
            key.DeleteValue(VariableName, throwOnMissingValue: false);
        }
        else
        {
            key.SetValue(VariableName, value, RegistryValueKind.String);
        }

        BroadcastEnvironmentChange();
    }

    [SupportedOSPlatform("windows")]
    private static void BroadcastEnvironmentChange()
    {
        // Best effort: tells Explorer to refresh other processes' environment.
        _ = NativeMethods.SendMessageTimeout(
            NativeMethods.HwndBroadcast,
            NativeMethods.WmSettingChange,
            IntPtr.Zero,
            "Environment",
            NativeMethods.SmtoAbortIfHung,
            NativeMethods.ChangeTimeoutMs,
            out _);
    }

    private static class NativeMethods
    {
        public static readonly IntPtr HwndBroadcast = new(0xffff);
        public const uint WmSettingChange = 0x001A;
        public const uint SmtoAbortIfHung = 0x0002;
        public const uint ChangeTimeoutMs = 1000;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint msg,
            IntPtr wParam,
            string lParam,
            uint flags,
            uint timeout,
            out IntPtr result);
    }
}
