using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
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
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}

public sealed record UpdateInstallResult(bool Success, string Message);

public sealed class UpdateService(
    IFlmCli cli,
    HttpClient http,
    ILogger<UpdateService> logger) : IUpdateService
{
    private const string ReleasesApi = "https://api.github.com/repos/ROCm/FastFlowLM/releases/latest";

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

            using var doc = JsonDocument.Parse(result.StandardOutput);
            return doc.RootElement.TryGetProperty("version", out var version) ? version.GetString() : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or TimeoutException)
        {
            logger.LogWarning(ex, "Could not read the installed FLM version");
            return null;
        }
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        var installed = await GetInstalledVersionAsync(cancellationToken).ConfigureAwait(false);
        if (installed is null)
        {
            return new UpdateCheckResult(null, null, false, "未检测到已安装的 FastFlowLM。");
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesApi);
            request.Headers.UserAgent.ParseAdd("FlmConsole/0.1");

            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(installed, null, false, $"GitHub 返回 {(int)response.StatusCode}");
            }

            var dto = await response.Content.ReadFromJsonAsync<ReleaseDto>(cancellationToken: cancellationToken)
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
                PublishedAt = dto.PublishedAt,
            };

            var available = CompareVersions(latestVersion, installed) > 0;
            return new UpdateCheckResult(installed, release, available, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "Update check failed");
            return new UpdateCheckResult(installed, null, false, ex.Message);
        }
    }

    public async Task<UpdateInstallResult> InstallAsync(
        FlmRelease release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(release.WindowsInstallerUrl))
        {
            return new UpdateInstallResult(false, "该版本没有 Windows 安装包。");
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "FlmConsole-update");
        Directory.CreateDirectory(tempDir);
        var msiPath = Path.Combine(tempDir, $"flm-{release.Version}.msi");

        try
        {
            logger.LogInformation("Downloading installer from {Url}", release.WindowsInstallerUrl);

            using var request = new HttpRequestMessage(HttpMethod.Get, release.WindowsInstallerUrl);
            request.Headers.UserAgent.ParseAdd("FlmConsole/0.1");

            using var response = await http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength ?? release.WindowsInstallerBytes ?? 0;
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
                        progress?.Report(copied * 100d / total);
                    }
                }
            }

            // /i with /qn is a silent per-machine install; msiexec returns 0 on
            // success and 3010 when a reboot is needed.
            var exit = await RunMsiAsync(msiPath, cancellationToken).ConfigureAwait(false);

            if (exit is 0 or 3010)
            {
                logger.LogInformation("Installer finished with code {Code}", exit);
                return new UpdateInstallResult(true, exit == 3010 ? "安装完成，需要重启系统。" : "安装完成。");
            }

            return new UpdateInstallResult(false, $"安装程序返回代码 {exit}（可能需要管理员权限）。");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            logger.LogError(ex, "Installer download or run failed");
            return new UpdateInstallResult(false, ex.Message);
        }
        finally
        {
            try
            {
                if (File.Exists(msiPath))
                {
                    File.Delete(msiPath);
                }
            }
            catch (IOException)
            {
                // A locked temp file is harmless.
            }
        }
    }

    private static async Task<int> RunMsiAsync(string msiPath, CancellationToken cancellationToken)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "msiexec.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("/i");
        psi.ArgumentList.Add(msiPath);
        psi.ArgumentList.Add("/qn");
        psi.ArgumentList.Add("/norestart");

        using var process = System.Diagnostics.Process.Start(psi);
        if (process is null)
        {
            return -1;
        }

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return process.ExitCode;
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
    }
}
