using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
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

/// <summary>
/// A model path that cannot be used: invalid input, the <c>models</c> folder
/// itself, or a registry failure. Derives from <see cref="InvalidOperationException"/>
/// so callers can surface the message without depending on this type.
/// </summary>
public sealed class ModelPathException : InvalidOperationException
{
    public ModelPathException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

public sealed class ModelPathService(ILogger<ModelPathService> logger) : IModelPathService
{
    private const string VariableName = "FLM_MODEL_PATH";
    private const string ModelsFolderName = "models";
    private const string DefaultFolderName = ".flm";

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
            DefaultFolderName);

    public string CurrentPath
    {
        get
        {
            var raw = Environment.GetEnvironmentVariable(VariableName);
            var value = NormalizeEnvironmentValue(raw);
            if (value is null)
            {
                if (raw is not null)
                {
                    // FLM only checks for an empty string, so a whitespace-only
                    // value would be inherited verbatim and used as a path.
                    // Drop it from this process so children fall back to the
                    // default, the same way the UI reports it.
                    Environment.SetEnvironmentVariable(VariableName, null);
                }

                return DefaultPath;
            }

            if (!string.Equals(raw, value, StringComparison.Ordinal))
            {
                // Surrounding whitespace is not part of the path; keep this
                // process (and its children) in line with what we display.
                Environment.SetEnvironmentVariable(VariableName, value);
            }

            return value;
        }
    }

    public ModelPathSource Source =>
        NormalizeEnvironmentValue(Environment.GetEnvironmentVariable(VariableName)) is null
            ? ModelPathSource.Default
            : ModelPathSource.UserEnvironment;

    public Task<string> SetPathAsync(string path, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<string>(cancellationToken);
        }

        var full = NormalizePath(path);
        if (!Directory.Exists(full))
        {
            throw new DirectoryNotFoundException($"目录不存在：{full}");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<string>(cancellationToken);
        }

        PersistForCurrentUser(full);

        // Make it visible to this process too, so child processes inherit it.
        Environment.SetEnvironmentVariable(VariableName, full);
        logger.LogInformation("FLM_MODEL_PATH set to {Path}", full);

        return Task.FromResult(full);
    }

    public Task ClearPathAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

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

    /// <summary>
    /// Interprets a raw <c>FLM_MODEL_PATH</c> value. Whitespace-only values
    /// count as unset and surrounding whitespace is trimmed, matching what the
    /// UI shows and what child processes should see.
    /// </summary>
    internal static string? NormalizeEnvironmentValue(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

    /// <summary>
    /// Validates a user-supplied model base directory and returns its full
    /// path. FLM appends <c>models</c> to FLM_MODEL_PATH itself, so pointing
    /// the variable at <c>...\.flm\models</c> would make FLM look in
    /// <c>...\.flm\models\models</c> and report nothing installed; that exact
    /// mistake is rejected with a suggestion instead of being persisted.
    /// </summary>
    internal static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ModelPathException("模型路径不能为空。如要恢复默认路径，请使用「恢复默认」。");
        }

        string full;
        try
        {
            full = Path.GetFullPath(path.Trim()).Trim();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or SecurityException)
        {
            throw new ModelPathException($"模型路径无效：{path.Trim()}", ex);
        }

        if (IsModelsFolderOfDefault(full))
        {
            var parent = Path.GetDirectoryName(TrimTrailingSeparators(full)) ?? DefaultFolderName;
            throw new ModelPathException(
                $"FLM_MODEL_PATH 应指向父目录（{parent}），不要包含 models。" +
                $"请选择 {parent} 或其它父目录。");
        }

        return full;
    }

    /// <summary>True for <c>...\.flm\models</c>, case-insensitive.</summary>
    internal static bool IsModelsFolderOfDefault(string fullPath)
    {
        var trimmed = TrimTrailingSeparators(fullPath);
        if (!string.Equals(Path.GetFileName(trimmed), ModelsFolderName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parent = Path.GetDirectoryName(trimmed);
        return parent is not null &&
               string.Equals(
                   Path.GetFileName(TrimTrailingSeparators(parent)),
                   DefaultFolderName,
                   StringComparison.OrdinalIgnoreCase);
    }

    private static string TrimTrailingSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static void PersistForCurrentUser(string? value)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            throw new ModelPathException("当前版本仅支持 Windows。");
        }

        PersistWindows(value);
    }

    [SupportedOSPlatform("windows")]
    private static void PersistWindows(string? value)
    {
        try
        {
            // HKCU\Environment is the per-user block that Explorer broadcasts a
            // change notification for, so already-open shells can pick it up.
            using var key = Registry.CurrentUser.OpenSubKey("Environment", writable: true)
                            ?? throw new ModelPathException("无法打开用户环境变量注册表项（HKCU\\Environment）。");

            if (value is null)
            {
                key.DeleteValue(VariableName, throwOnMissingValue: false);
            }
            else
            {
                key.SetValue(VariableName, value, RegistryValueKind.String);
            }
        }
        catch (SecurityException ex)
        {
            throw new ModelPathException("没有权限修改用户环境变量（HKCU\\Environment）。", ex);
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
