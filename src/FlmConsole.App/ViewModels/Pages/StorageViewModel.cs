using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlmConsole.App.Services;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Hosting;
using Microsoft.Extensions.Logging;

namespace FlmConsole.App.ViewModels.Pages;

public sealed record DiskUsageRow(string Tag, long Bytes, double Ratio)
{
    public string Display => Bytes switch
    {
        <= 0 => "—",
        < 1_000_000_000 => $"{Bytes / 1_000_000d:0} MB",
        _ => $"{Bytes / 1_000_000_000d:0.0} GB",
    };
}

/// <summary>
/// Model directory, disk usage and the FLM installation.
/// </summary>
public sealed partial class StorageViewModel : PageViewModel
{
    private readonly IModelPathService _modelPath;
    private readonly IFlmCli _cli;
    private readonly INotificationService _notifications;
    private readonly ILogger<StorageViewModel> _logger;

    public StorageViewModel(
        IModelPathService modelPath,
        IFlmCli cli,
        INotificationService notifications,
        ILogger<StorageViewModel> logger)
    {
        _modelPath = modelPath;
        _cli = cli;
        _notifications = notifications;
        _logger = logger;
    }

    public ObservableCollection<DiskUsageRow> DiskUsage { get; } = [];

    [ObservableProperty]
    private string _currentPath = string.Empty;

    [ObservableProperty]
    private string _pathSourceText = string.Empty;

    [ObservableProperty]
    private bool _isCustomPath;

    [ObservableProperty]
    private string _totalUsageText = "—";

    [ObservableProperty]
    private int _installedCount;

    [ObservableProperty]
    private string _executablePath = "—";

    [ObservableProperty]
    private string _flmVersion = "—";

    [ObservableProperty]
    private string _platformText = "—";

    [ObservableProperty]
    private bool _isVerifying;

    /// <summary>A warning about the configured path, empty when it looks right.</summary>
    [ObservableProperty]
    private string _pathWarning = string.Empty;

    /// <summary>The folder FLM reads packages from, one level below the base.</summary>
    [ObservableProperty]
    private string _packagesPath = string.Empty;

    /// <summary>
    /// Describes the configured directory in FLM's own terms.
    /// </summary>
    /// <remarks>
    /// FLM treats FLM_MODEL_PATH as the base directory and reads packages from
    /// its <c>models</c> subfolder, so that is what this reports on.
    /// </remarks>
    private static string DescribePathState(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                return "该目录不存在。FLM 会在首次下载时创建它。";
            }

            var packages = Path.Combine(path, "models");
            if (!Directory.Exists(packages))
            {
                return "尚未下载任何模型。首次下载后会创建 models 子目录。";
            }

            var count = Directory.EnumerateDirectories(packages).Count();
            return count == 0 ? "models 子目录为空。" : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"无法读取该目录：{ex.Message}";
        }
    }

    // ---------------------------------------------------------------- lifecycle

    protected override async Task OnFirstActivateAsync(CancellationToken cancellationToken)
    {
        await RefreshAsync(cancellationToken).ConfigureAwait(true);
    }

    protected override async Task OnReactivateAsync(CancellationToken cancellationToken)
    {
        await RefreshAsync(cancellationToken).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        CurrentPath = _modelPath.CurrentPath;
        PackagesPath = Path.Combine(CurrentPath, "models");
        IsCustomPath = _modelPath.Source == ModelPathSource.UserEnvironment;
        PathSourceText = IsCustomPath
            ? "来源：用户环境变量 FLM_MODEL_PATH"
            : "来源：默认值（未设置 FLM_MODEL_PATH）";

        // FLM appends "models" to whatever FLM_MODEL_PATH names, so the
        // packages live one level below the configured directory.
        PathWarning = DescribePathState(CurrentPath);

        var locator = new FlmLocator(Microsoft.Extensions.Logging.Abstractions.NullLogger<FlmLocator>.Instance);
        ExecutablePath = locator.ExecutablePath ?? "未找到 flm.exe";

        await LoadVersionAndModelsAsync(cancellationToken).ConfigureAwait(true);
    }

    private async Task LoadVersionAndModelsAsync(CancellationToken cancellationToken)
    {
        var versionResult = await _cli.RunAsync(["version", "--json"], TimeSpan.FromSeconds(30), cancellationToken)
            .ConfigureAwait(true);

        if (versionResult.Succeeded)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(versionResult.StandardOutput);
                if (doc.RootElement.TryGetProperty("version", out var version))
                {
                    FlmVersion = version.GetString() ?? "—";
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // Leave the version unset; the page still works.
            }
        }

        var validate = await _cli.RunAsync(["validate", "--json"], TimeSpan.FromSeconds(60), cancellationToken)
            .ConfigureAwait(true);

        if (validate.Succeeded)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(validate.StandardOutput);
                var platform = doc.RootElement.TryGetProperty("npu_platform", out var p) ? p.GetString() : null;
                PlatformText = platform ?? "—";
            }
            catch (System.Text.Json.JsonException)
            {
                // Ignore malformed validation output.
            }
        }

        var listResult = await _cli.RunAsync(["list", "--json", "--filter", "installed"], TimeSpan.FromMinutes(2), cancellationToken)
            .ConfigureAwait(true);

        if (!listResult.Succeeded)
        {
            return;
        }

        var installed = FlmModelParser.ParseList(listResult.StandardOutput)
            .Where(m => m.IsInstalled)
            .OrderByDescending(m => m.SizeBytes)
            .ToList();

        InstalledCount = installed.Count;

        DiskUsage.Clear();
        var total = installed.Sum(m => m.SizeBytes);
        var max = installed.Count > 0 ? installed[0].SizeBytes : 1;

        foreach (var model in installed)
        {
            DiskUsage.Add(new DiskUsageRow(
                model.Tag,
                model.SizeBytes,
                max > 0 ? (double)model.SizeBytes / max : 0));
        }

        TotalUsageText = total switch
        {
            <= 0 => "—",
            < 1_000_000_000 => $"{total / 1_000_000d:0} MB",
            _ => $"{total / 1_000_000_000d:0.0} GB",
        };
    }

    // ---------------------------------------------------------------- commands

    [RelayCommand]
    private async Task BrowseAsync()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择模型存储目录",
            InitialDirectory = Directory.Exists(CurrentPath) ? CurrentPath : null,
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            CurrentPath = await _modelPath.SetPathAsync(dialog.FolderName).ConfigureAwait(true);
            IsCustomPath = true;
            PathSourceText = "来源：用户环境变量 FLM_MODEL_PATH";
            _notifications.Success("模型路径已更新", $"{CurrentPath}（子进程立即生效）");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            _notifications.Error("无法设置路径", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ResetPathAsync()
    {
        try
        {
            await _modelPath.ClearPathAsync().ConfigureAwait(true);
            CurrentPath = _modelPath.CurrentPath;
            IsCustomPath = false;
            PathSourceText = "来源：默认值（未设置 FLM_MODEL_PATH）";
            _notifications.Success("已恢复默认路径", CurrentPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notifications.Error("无法清除路径", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenInExplorer()
    {
        try
        {
            if (!Directory.Exists(CurrentPath))
            {
                Directory.CreateDirectory(CurrentPath);
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = CurrentPath,
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _notifications.Error("无法打开目录", ex.Message);
        }
    }

    [RelayCommand]
    private async Task VerifyAllAsync()
    {
        IsVerifying = true;
        try
        {
            var failures = 0;
            foreach (var row in DiskUsage.ToList())
            {
                var result = await _cli.RunAsync(["check", row.Tag], TimeSpan.FromMinutes(10)).ConfigureAwait(true);
                if (!result.Succeeded)
                {
                    failures++;
                    _logger.LogWarning("{Tag} failed verification", row.Tag);
                }
            }

            if (failures == 0)
            {
                _notifications.Success($"{DiskUsage.Count} 个模型全部通过校验");
            }
            else
            {
                _notifications.Warning($"{failures} 个模型校验未通过", "可尝试强制重新下载");
            }
        }
        finally
        {
            IsVerifying = false;
        }
    }
}
