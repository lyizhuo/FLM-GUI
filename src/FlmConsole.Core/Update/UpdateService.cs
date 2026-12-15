using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using Microsoft.Extensions.Logging;

namespace FlmConsole.Core.Update;

/// <summary>
/// A published FastFlowLM release.
/// </summary>
public sealed record FlmRelease
{
    public required string Version { get; init; }

    public string? Notes { get; init; }

    public string? WindowsInstallerUrl { get; init; }

    public long? WindowsInstallerBytes { get; init; }

    /// <summary>
    /// GitHub asset digest (e.g. <c>sha256:...</c>). When present the installer
    /// is verified before being run elevated.
    /// </summary>
    public string? WindowsInstallerDigest { get; init; }

    public DateTimeOffset? PublishedAt { get; init; }
}

public sealed record UpdateCheckResult(
    string? InstalledVersion,
    FlmRelease? Latest,
    bool UpdateAvailable,
    string? Error);

/// <summary>
/// Checks GitHub for a newer FastFlowLM and installs the MSI.
/// </summary>
/// <remarks>
/// FLM only *reports* a newer version at startup
/// (<c>FLM_DISABLE_UPDATE_CHECK</c> turns that off); it has no update command,
/// so updating is the GUI's job.
/// </remarks>
public interface IUpdateService
{
    Task<string?> GetInstalledVersionAsync(CancellationToken cancellationToken = default);

    Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads the installer and runs it silently. The caller must stop the
    /// server first, because the MSI replaces the executable in place.
    /// </summary>
    Task<UpdateInstallResult> InstallAsync(
        FlmRelease release,
        IProgress<UpdateInstallProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

public sealed record UpdateInstallResult(bool Success, string Message);

/// <summary>
/// Observable progress for an update. A plain percentage cannot describe the
/// installation phase: msiexec exposes no progress, so the UI must switch to
/// an indeterminate state instead of freezing at 100%.
/// </summary>
public sealed record UpdateInstallProgress(
    UpdateInstallStage Stage,
    double Percent = 0,
    long BytesDownloaded = 0,
    long BytesTotal = 0);

public enum UpdateInstallStage
{
    Preparing,
    Downloading,
    Installing,
}

/// <summary>
/// Starts the downloaded MSI with its requested elevation and returns the
/// installer's exit code. Separated so the update flow can be tested without
/// launching a real installer.
/// </summary>
public interface IInstallerLauncher
{
    Task<int> RunAsync(string msiPath, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs the FLM per-machine MSI through the standard UAC consent flow.
/// </summary>
public sealed class MsiInstallerLauncher : IInstallerLauncher
{
    public async Task<int> RunAsync(string msiPath, CancellationToken cancellationToken = default)
    {
        var psi = CreateStartInfo(msiPath);

        using var process = System.Diagnostics.Process.Start(psi);
        if (process is null)
        {
            return -1;
        }

        // 提权后的 msiexec 不能也不该被非提权进程强杀；调用方取消时只是不再
        // 等待（OCE 向上传播），安装程序可能仍在后台完成。using 保证句柄释放。
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return process.ExitCode;
    }

    /// <summary>
    /// The FLM MSI is per-machine. Without the runas verb msiexec runs at
    /// medium integrity; because silent installs suppress their own UAC
    /// prompt, RemoveExistingProducts fails with 1603/1730.
    /// </summary>
    internal static System.Diagnostics.ProcessStartInfo CreateStartInfo(string msiPath)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            // Use the full path: a bare "msiexec.exe" with UseShellExecute resolves
            // through the current directory/PATH and could be hijacked by a planted
            // executable that would then be elevated by the runas verb.
            FileName = Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
            UseShellExecute = true,
            Verb = "runas",
        };
        psi.ArgumentList.Add("/i");
        psi.ArgumentList.Add(msiPath);
        psi.ArgumentList.Add("/qn");
        psi.ArgumentList.Add("/norestart");
        return psi;
    }
}

public sealed class UpdateService(
    IFlmCli cli,
    HttpClient http,
    ILogger<UpdateService> logger,
    IInstallerLauncher? installer = null) : IUpdateService
{
    private const string ReleasesApi = "https://api.github.com/repos/ROCm/FastFlowLM/releases/latest";
    private static readonly TimeSpan GitHubRequestTimeout = TimeSpan.FromSeconds(20);

    private readonly IInstallerLauncher _installer = installer ?? new MsiInstallerLauncher();

    public async Task<string?> GetInstalledVersionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await cli.RunAsync(["version", "--json"], TimeSpan.FromSeconds(30), cancellationToken)
                .ConfigureAwait(false);

            if (!result.Succeeded)
            {
                return null;
            }

            // flm 可能在 JSON 前后打印日志行；逐个候选对象尝试解析。
            foreach (var candidate in FlmModelParser.EnumerateJsonObjects(result.StandardOutput))
            {
                try
                {
                    using var doc = JsonDocument.Parse(candidate);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("version", out var version) &&
                        version.ValueKind == JsonValueKind.String)
                    {
                        return version.GetString();
                    }
                }
                catch (JsonException)
                {
                    // 不是版本对象，继续找下一个候选。
                }
            }

            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 用户取消不是“未安装”。
            throw;
        }
        catch (Exception ex)
        {
            // FlmCli.RunAsync 超时抛 TimeoutException；未安装/无法启动抛
            // InvalidOperationException；其他失败同样等同于“读不到已安装版本”。
            logger.LogWarning(ex, "Could not read the installed FLM version");
            return null;
        }
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        string? installed;
        try
        {
            installed = await GetInstalledVersionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read the installed FLM version");
            return new UpdateCheckResult(null, null, false, "无法读取已安装的 FastFlowLM 版本。");
        }

        if (installed is null)
        {
            return new UpdateCheckResult(null, null, false, "未检测到已安装的 FastFlowLM。");
        }

        try
        {
            // GitHub 请求单独设 20 秒超时：网络卡住不能让“检查更新”一直转圈。
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(GitHubRequestTimeout);
            var token = timeoutCts.Token;

            using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesApi);
            request.Headers.UserAgent.ParseAdd("FlmConsole/0.1");

            using var response = await http.SendAsync(request, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(installed, null, false, $"GitHub 返回 {(int)response.StatusCode}");
            }

            var dto = await response.Content.ReadFromJsonAsync<ReleaseDto>(cancellationToken: token)
                .ConfigureAwait(false);

            if (dto?.TagName is null)
            {
                return new UpdateCheckResult(installed, null, false, "无法解析发布信息。");
            }

            var latestVersion = dto.TagName.TrimStart('v', 'V');
            var installer = dto.Assets?.FirstOrDefault(a =>
                a.Name.Equals("flm-setup.msi", StringComparison.OrdinalIgnoreCase));

            var release = new FlmRelease
            {
                Version = latestVersion,
                Notes = dto.Body,
                WindowsInstallerUrl = installer?.BrowserDownloadUrl,
                WindowsInstallerBytes = installer?.Size,
                WindowsInstallerDigest = installer?.Digest,
                PublishedAt = dto.PublishedAt,
            };

            var available = CompareVersions(latestVersion, installed) > 0;
            return new UpdateCheckResult(installed, release, available, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            // linked CTS 的 20 秒超时（或 HttpClient 自身超时）不是用户取消。
            logger.LogWarning(ex, "Update check timed out");
            return new UpdateCheckResult(installed, null, false, "检查更新超时，请稍后重试。");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Update check failed");
            return new UpdateCheckResult(installed, null, false, ex.Message);
        }
    }

    public async Task<UpdateInstallResult> InstallAsync(
        FlmRelease release,
        IProgress<UpdateInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(release.WindowsInstallerUrl))
        {
            return new UpdateInstallResult(false, "该版本没有 Windows 安装包。");
        }

        // 每次更新用独立随机目录 + 固定文件名：不能用 GitHub tag 拼路径（可能
        // 含 ../ 或分隔符），可预测的路径也可能在下载与提权运行之间被替换。
        var tempDir = Path.Combine(Path.GetTempPath(), "FlmConsole-update", Guid.NewGuid().ToString("N"));
        var msiPath = Path.Combine(tempDir, "flm-setup.msi");

        try
        {
            Directory.CreateDirectory(tempDir);

            logger.LogInformation("Downloading installer from {Url}", release.WindowsInstallerUrl);
            progress?.Report(new UpdateInstallProgress(UpdateInstallStage.Preparing));

            using var request = new HttpRequestMessage(HttpMethod.Get, release.WindowsInstallerUrl);
            request.Headers.UserAgent.ParseAdd("FlmConsole/0.1");

            using var response = await http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength ?? release.WindowsInstallerBytes ?? 0;
            progress?.Report(new UpdateInstallProgress(UpdateInstallStage.Downloading, 0, 0, total));
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var target = File.Create(msiPath))
            {
                var buffer = new byte[81920];
                long copied = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    copied += read;
                    if (total > 0)
                    {
                        progress?.Report(new UpdateInstallProgress(
                            UpdateInstallStage.Downloading,
                            copied * 100d / total,
                            copied,
                            total));
                    }
                }
            }

            // 若 release 带了 asset digest（GitHub 的 "sha256:..."），提权运行
            // 之前必须校验，拒绝被替换或损坏的安装包。
            if (!string.IsNullOrWhiteSpace(release.WindowsInstallerDigest))
            {
                var expected = TryParseSha256Digest(release.WindowsInstallerDigest);
                if (expected is null)
                {
                    logger.LogError("Unsupported installer digest format: {Digest}", release.WindowsInstallerDigest);
                    return new UpdateInstallResult(false, "安装包摘要格式不受支持，已取消安装。");
                }

                string actual;
                await using (var hashStream = new FileStream(
                                 msiPath,
                                 FileMode.Open,
                                 FileAccess.Read,
                                 FileShare.Read,
                                 81920,
                                 FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    using var sha = System.Security.Cryptography.SHA256.Create();
                    actual = Convert.ToHexString(
                        await sha.ComputeHashAsync(hashStream, cancellationToken).ConfigureAwait(false));
                }

                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    logger.LogError(
                        "Installer digest mismatch: expected {Expected}, got {Actual}",
                        expected,
                        actual);
                    return new UpdateInstallResult(false, "安装包校验失败（SHA-256 不匹配），已取消安装。");
                }
            }

            // The FLM MSI is a per-machine package. Running msiexec directly
            // from a non-elevated process makes it fail with 1603/1730 during
            // RemoveExistingProducts; Windows Installer deliberately suppresses
            // the UAC prompt for silent installs. Use the runas verb so Windows
            // shows the standard elevation prompt before msiexec starts.
            progress?.Report(new UpdateInstallProgress(UpdateInstallStage.Installing));
            var exit = await _installer.RunAsync(msiPath, cancellationToken).ConfigureAwait(false);

            if (exit is 0 or 3010)
            {
                logger.LogInformation("Installer finished with code {Code}", exit);
                return new UpdateInstallResult(true, exit == 3010 ? "安装完成，需要重启系统。" : "安装完成。");
            }

            logger.LogWarning("Installer finished with code {Code}", exit);
            var message = exit switch
            {
                1602 => "已取消管理员授权，FLM Core 未更新。",
                1603 => "安装失败：需要管理员权限。请允许 Windows 弹出的管理员授权后重试。",
                1614 or 1615 => "安装失败：Windows Installer 正在准备更新，请稍后重试。",
                1638 => "安装失败：系统中已有更高版本的 FLM。",
                1642 => "安装失败：该 FLM 版本不受当前 Windows Installer 支持。",
                _ => $"安装程序返回代码 {exit}。",
            };
            return new UpdateInstallResult(false, message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 调用方取消：抛 OCE（不是失败结果），让 UI 显示“已取消”。
            throw;
        }
        catch (OperationCanceledException ex)
        {
            // 非用户取消（例如 HttpClient 自身超时）按失败处理。
            logger.LogError(ex, "Installer download timed out");
            return new UpdateInstallResult(false, "下载安装包超时，请稍后重试。");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // ERROR_CANCELLED: the user dismissed the UAC consent dialog.
            logger.LogInformation("The user cancelled the installer elevation prompt");
            return new UpdateInstallResult(false, "已取消管理员授权，FLM Core 未更新。");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
                                       or System.ComponentModel.Win32Exception or JsonException or NotSupportedException)
        {
            logger.LogError(ex, "Installer download or run failed");
            return new UpdateInstallResult(false, $"更新失败：{ex.Message}");
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    /// <summary>
    /// Parses <c>sha256:&lt;64 hex&gt;</c>. Returns null for any other shape so
    /// the caller can fail closed instead of silently skipping verification.
    /// </summary>
    private static string? TryParseSha256Digest(string digest)
    {
        const string prefix = "sha256:";
        var value = digest.Trim();
        if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var hex = value[prefix.Length..].Trim();
        return hex.Length == 64 && hex.All(char.IsAsciiHexDigit) ? hex : null;
    }

    private void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 安装程序仍在占用文件时删不掉也无妨：下次更新会使用新的随机目录。
            logger.LogDebug(ex, "Could not remove update temp directory {Directory}", directory);
        }
    }

    /// <summary>
    /// Compares dotted versions numerically, ignoring a leading 'v'.
    /// </summary>
    internal static int CompareVersions(string left, string right)
    {
        var a = Parse(left);
        var b = Parse(right);

        var length = Math.Max(a.Count, b.Count);
        for (var i = 0; i < length; i++)
        {
            var x = i < a.Count ? a[i] : 0;
            var y = i < b.Count ? b[i] : 0;
            if (x != y)
            {
                return x.CompareTo(y);
            }
        }

        return 0;

        static List<int> Parse(string version)
        {
            // Drop the tag prefix GitHub uses ("v1.0.15").
            var trimmed = version.TrimStart('v', 'V');

            var values = new List<int>();
            foreach (var part in trimmed.Split('.', '-', '+'))
            {
                // Stop at a pre-release suffix like "-rc1".
                var digits = new string(part.TakeWhile(char.IsDigit).ToArray());
                values.Add(int.TryParse(digits, out var n) ? n : 0);
            }

            return values;
        }
    }

    private sealed class ReleaseDto
    {
        [JsonPropertyName("tag_name")] public string? TagName { get; init; }
        [JsonPropertyName("body")] public string? Body { get; init; }
        [JsonPropertyName("published_at")] public DateTimeOffset? PublishedAt { get; init; }
        [JsonPropertyName("assets")] public List<AssetDto>? Assets { get; init; }
    }

    private sealed class AssetDto
    {
        [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
        [JsonPropertyName("browser_download_url")] public string? BrowserDownloadUrl { get; init; }
        [JsonPropertyName("size")] public long? Size { get; init; }
        [JsonPropertyName("digest")] public string? Digest { get; init; }
    }
}
